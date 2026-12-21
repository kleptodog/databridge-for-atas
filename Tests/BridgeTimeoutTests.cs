using System.Diagnostics;
using System.IO.Pipes;
using DataBridge.Atas.Bridge;

internal static class BridgeTimeoutTests
{
    public static async Task Run(Action<bool, string> check)
    {
        async Task<Exception?> StalledRequest(bool cancelCaller)
        {
            string pipeName = "DataBridge.Atas.TimeoutFixture." + Guid.NewGuid().ToString("N");
            using var stop = new CancellationTokenSource();
            using var caller = new CancellationTokenSource();
            await using var server = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1,
                PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            var serving = Task.Run(async () =>
            {
                try
                {
                    await server.WaitForConnectionAsync(stop.Token);
                    await Wire.ReadAsync<BridgeRequest>(server, stop.Token);
                    if (cancelCaller) caller.Cancel();
                    await Task.Delay(Timeout.Infinite, stop.Token);
                }
                catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            });
            try
            {
                await new BridgeClient().SendAsync(new(Wire.Version, "fixture", pipeName, Environment.ProcessId, DateTime.UtcNow),
                    new("list_indicators", "fixture:chart"), caller.Token);
                return null;
            }
            catch (Exception e) { return e; }
            finally { stop.Cancel(); await serving; }
        }
        var watch = Stopwatch.StartNew();
        var timedOut = await StalledRequest(false);
        check(timedOut is BridgeRequestTimeoutException && timedOut.Message.Contains("12-second") && watch.Elapsed.TotalSeconds >= 11,
            "Actual 12-second pipe deadline becomes a retryable timeout rather than collection cancellation");
        var cancelled = await StalledRequest(true);
        check(cancelled is OperationCanceledException && cancelled is not BridgeRequestTimeoutException,
            "Actual caller cancellation is preserved, not converted into retryable timeout");
        var absent = new BridgeDescriptor(Wire.Version, "fixture", "Absent." + Guid.NewGuid().ToString("N"), Environment.ProcessId, DateTime.UtcNow);
        Exception? missing = null;
        try { await new BridgeClient().SendAsync(absent, new("list_indicators"), default); }
        catch (Exception e) { missing = e; }
        check(missing is BridgeRequestTimeoutException && missing.Message.Contains("connection"),
            "Pipe connection timeout is explicitly distinguished from cancellation");
    }
}
