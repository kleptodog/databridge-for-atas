using System.IO;
using System.IO.Pipes;
using System.Text.Json;

namespace DataBridge.Atas.Bridge;

public sealed class BridgeClient
{
    public BridgeDescriptor[] Discover()
    {
        if (!Directory.Exists(Wire.RegistryDirectory)) return [];
        var result = new List<BridgeDescriptor>();
        foreach (string file in Directory.EnumerateFiles(Wire.RegistryDirectory, "*.json").Take(64))
        {
            try
            {
                if (new FileInfo(file).Length > 4096) continue;
                var d = JsonSerializer.Deserialize<BridgeDescriptor>(File.ReadAllText(file), Wire.Json);
                if (d is null || d.Version != Wire.Version || !Guid.TryParseExact(d.BridgeId, "N", out _)) continue;
                if (d.PipeName != $"{Wire.PipePrefix}{d.ProcessId}.{d.BridgeId}") continue;
                var age = DateTime.UtcNow - d.HeartbeatUtc;
                if (age < TimeSpan.FromSeconds(-5) || age > TimeSpan.FromSeconds(20)) continue;
                result.Add(d);
            }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { }
        }
        return result.ToArray();
    }

    public async Task<JsonElement> SendAsync(BridgeDescriptor d, BridgeRequest request, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        await using var pipe = new NamedPipeClientStream(".", d.PipeName, PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try
        {
            await pipe.ConnectAsync(1500, timeout.Token);
            await Wire.WriteAsync(pipe, request, timeout.Token);
            var result = await Wire.ReadAsync<JsonElement>(pipe, timeout.Token);
            if (!result.GetProperty("ok").GetBoolean())
                throw new BridgeException(result.GetProperty("error").GetString() ?? "Reader failed.");
            return result.GetProperty("data").Clone();
        }
        catch (OperationCanceledException e) when (!ct.IsCancellationRequested)
        {
            throw new BridgeRequestTimeoutException("ATAS bridge request exceeded its 12-second timeout; the collection was not cancelled.", e);
        }
        catch (TimeoutException e) when (!ct.IsCancellationRequested)
        {
            throw new BridgeRequestTimeoutException("ATAS bridge connection timed out; the collection was not cancelled.", e);
        }
    }

    public async Task<object> ListChartsAsync(CancellationToken ct)
    {
        var charts = new List<JsonElement>();
        var unavailable = new List<object>();
        foreach (var d in Discover())
        {
            try
            {
                var result = await SendAsync(d, new("list_charts"), ct);
                charts.AddRange(result.GetProperty("charts").EnumerateArray().Select(x => x.Clone()));
                unavailable.AddRange(result.GetProperty("unavailable").EnumerateArray().Select(x => (object)x.Clone()));
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            { unavailable.Add(new { bridgeId = d.BridgeId, error = e.Message }); }
        }
        return new { charts, unavailable, instructions = charts.Count == 0 ? "Open a chart in ATAS Classic or ATAS X, open the Indicators window, and add the indicator Diagnostics -> DataBridge Reader (once per chart). This indicator registers the chart with DataBridge; without it, the chart will not be registered. Allow a few seconds for registration." : null };
    }

    public Task<JsonElement> ForChartAsync(BridgeRequest request, CancellationToken ct)
    {
        string bridgeId = (request.ChartId ?? "").Split(':')[0];
        var bridge = Discover().SingleOrDefault(x => x.BridgeId == bridgeId)
            ?? throw new BridgeException("Chart bridge unavailable or expired. Call list_charts again.");
        return SendAsync(bridge, request, ct);
    }
}
