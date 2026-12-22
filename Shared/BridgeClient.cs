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
            {
                string error = result.GetProperty("error").GetString() ?? "Reader failed.";
                if (request.Operation == "list_panels" && error == "Unknown read-only operation.")
                    throw new BridgeException("This chart's DataBridge Reader does not support list_panels (likely v1.0.1). Update DataBridge Reader to 1.1.0+ and restart ATAS.");
                if (request.Operation == "read_current_values" && error == "Unknown read-only operation.")
                    throw new BridgeException("This chart's DataBridge Reader does not support read_current_values (likely v1.0.1). Update DataBridge Reader to 1.1.0+ and restart ATAS.");
                throw new BridgeException(error);
            }
            var data = result.GetProperty("data").Clone();
            VerifyFilterAcknowledgement(request, data);
            return data;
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

    public static void VerifyFilterAcknowledgement(BridgeRequest request, JsonElement data)
    {
        if (request.Operation is not ("list_indicators" or "resolve_indicator") || !Wire.HasNewPanelFilter(request))
            return;

        if (!data.TryGetProperty("appliedFilters", out var ack) || ack.ValueKind != JsonValueKind.Object)
            throw new BridgeException("This chart's DataBridge Reader did not acknowledge requested panel filters (likely v1.0.1); refusing to return an unfiltered chart. Update DataBridge Reader to 1.1.0+ and restart ATAS.");

        string? ackPanelId = ack.TryGetProperty("panelId", out var pidEl) && pidEl.ValueKind == JsonValueKind.String ? pidEl.GetString() : null;
        int? ackPanelIndex = ack.TryGetProperty("panelIndex", out var idxEl) && idxEl.ValueKind == JsonValueKind.Number ? idxEl.GetInt32() : null;
        bool? ackIsPrice = ack.TryGetProperty("isPricePanel", out var priceEl) && priceEl.ValueKind is JsonValueKind.True or JsonValueKind.False ? priceEl.GetBoolean() : null;
        bool? ackVisible = ack.TryGetProperty("visible", out var visEl) && visEl.ValueKind is JsonValueKind.True or JsonValueKind.False ? visEl.GetBoolean() : null;

        if (ackPanelId != request.PanelId || ackPanelIndex != request.PanelIndex || ackIsPrice != request.IsPricePanel || ackVisible != request.Visible)
            throw new BridgeException("DataBridge Reader returned mismatched panel filter acknowledgement; refusing to return an unfiltered or wrongly scoped inventory.");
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
