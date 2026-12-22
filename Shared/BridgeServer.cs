using System.Collections.Concurrent;
using System.IO;
using System.IO.Pipes;

namespace DataBridge.Atas.Bridge;

public interface IChartReader
{
    string ReaderId { get; }
    Task<object> ExecuteAsync(BridgeRequest request, CancellationToken ct);
}

// One broker per loaded reader assembly/ATAS process. The external MCP host can
// restart independently; readers remain available without pushing market values.
public sealed class BridgeServer : IDisposable
{
    public string BridgeId { get; } = Guid.NewGuid().ToString("N");
    private readonly ConcurrentDictionary<string, IChartReader> _charts = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly string _pipeName;
    private readonly string _descriptorPath;
    public string? LastError { get; private set; }

    public BridgeServer()
    {
        _pipeName = $"{Wire.PipePrefix}{Environment.ProcessId}.{BridgeId}";
        _descriptorPath = Path.Combine(Wire.RegistryDirectory, BridgeId + ".json");
        // Four listeners bound the number of simultaneous GUI-dispatched requests.
        for (int i = 0; i < 4; i++) _ = Task.Run(ListenAsync);
        _ = Task.Run(AdvertiseAsync);
    }
    public string Register(IChartReader chart)
    {
        string id = BridgeId + ":" + chart.ReaderId;
        _charts[id] = chart;
        return id;
    }
    public void Remove(string chartId) => _charts.TryRemove(chartId, out _);

    private async Task AdvertiseAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                Directory.CreateDirectory(Wire.RegistryDirectory);
                var d = new BridgeDescriptor(Wire.Version, BridgeId, _pipeName, Environment.ProcessId, DateTime.UtcNow);
                string temp = _descriptorPath + ".tmp";
                await File.WriteAllTextAsync(temp, System.Text.Json.JsonSerializer.Serialize(d, Wire.Json), _stop.Token);
                File.Move(temp, _descriptorPath, true);
            }
            catch (Exception e) { LastError = e.Message; }
            try { await Task.Delay(5000, _stop.Token); } catch (OperationCanceledException) { break; }
        }
    }

    private async Task ListenAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                await using var pipe = new NamedPipeServerStream(_pipeName, PipeDirection.InOut, 4,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(_stop.Token);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                timeout.CancelAfter(TimeSpan.FromSeconds(10));
                BridgeReply reply;
                try
                {
                    var request = await Wire.ReadAsync<BridgeRequest>(pipe, timeout.Token, 64 * 1024);
                    object data;
                    if (request.Operation == "list_charts")
                    {
                        var listings = new List<object>();
                        var unavailable = new List<object>();
                        foreach (var entry in _charts)
                        {
                            using var chartTimeout = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
                            chartTimeout.CancelAfter(TimeSpan.FromMilliseconds(750));
                            try { listings.Add(await entry.Value.ExecuteAsync(request, chartTimeout.Token)); }
                            catch (Exception e) { unavailable.Add(new { chartId = entry.Key, error = e.GetBaseException().Message }); }
                            if (timeout.IsCancellationRequested) break;
                        }
                        data = new { charts = listings, unavailable };
                    }
                    else if (request.Operation is "list_panels" or "list_indicators" or "resolve_indicator" or "read_completed_bars" or "read_completed_bars_by_time" or "read_current_values")
                    {
                        if (request.ChartId is null || !_charts.TryGetValue(request.ChartId, out var chart))
                            throw new BridgeException("Reader no longer attached; call list_charts again.");
                        data = await chart.ExecuteAsync(request, timeout.Token);
                    }
                    else throw new BridgeException("Unknown read-only operation.");
                    reply = new(true, data);
                }
                catch (Exception e) { reply = new(false, Error: e.GetBaseException().Message); }
                await Wire.WriteAsync(pipe, reply, timeout.Token);
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested) { break; }
            catch (Exception e)
            {
                LastError = e.Message;
                try { await Task.Delay(100, _stop.Token); } catch (OperationCanceledException) { break; }
            }
        }
    }
    public void Dispose()
    {
        _stop.Cancel();
        _charts.Clear();
        try { File.Delete(_descriptorPath); } catch (IOException) { }
    }
}
