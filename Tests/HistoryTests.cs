using System.Text.Json;
using DataBridge.Atas.Bridge;
using DataBridge.Atas.History;

internal static class HistoryTests
{
    private sealed class Fixture
    {
        public string Revision = "r1", Instrument = "ES", TimeFrame = "12";
        public int Loaded = 6, Reads;
        public decimal Offset;
        public int IndicatorCount = 2;
        public string MetadataHash = "config1";
        public bool MetadataMissing;
        public string? Fault;
        public Action<Fixture, BridgeRequest>? Before;
        public TaskCompletionSource? Gate;
        public ChartListing Chart => new("fixture:chart", "Fixture", Instrument, TimeFrame, Revision, Loaded, Loaded - 2, false, "1.0.1",
            MetadataMissing ? null : new(1, MetadataHash, true, "fixture-module", "Fixture", "Renko", "12", "ticks", "0.25", "12.5", "2.75", new(), new(), "fixture"));
        public string[] Ids => Enumerable.Range(0, IndicatorCount).Select(i => "indicator" + i).ToArray();
        public IndicatorListing[] Inventory => Ids.Select(id => new IndicatorListing(id, id, "", "Fixture", "1", false, false,
            [new(0, "Main", "Main", "ATAS.Indicators.ValueDataSeries", true, false, true, Loaded),
             new(1, "Empty", "Empty", "ATAS.Indicators.ValueDataSeries", true, false, false, 0),
             new(2, "Drawing", "Drawing", "Unsupported", false, false, true, 0)],
            new(new() { ["Period"] = "14" }, new(), "fixture"), new("source", "Candle", []))).ToArray();
        public async Task<JsonElement> Send(BridgeRequest request, CancellationToken ct)
        {
            Before?.Invoke(this, request);
            if (request.Operation == "list_indicators") return JsonSerializer.SerializeToElement(new { chart = Chart, mappingRevision = Revision, indicators = Inventory }, Wire.Json);
            Reads++;
            if (Gate != null) await Gate.Task.WaitAsync(ct);
            if (Fault == "disconnect" && Reads == 2) throw new IOException("Simulated chart disconnect");
            if (request.ExpectedRevision != Revision) throw new BridgeException("Chart or mapping revision changed");
            var bars = Enumerable.Range(request.StartIndex, request.Count).Select(i => new CandleRow(i,
                i < 2 ? "2026-11-25T18:30:13.7232867" : $"2026-11-25T18:30:{14 + i:D2}.0000000", "Unspecified", "10", "12", "9", "11")).ToArray();
            var indicators = request.IndicatorIds!.Select(id => new IndicatorValues(id, id, "1",
                Inventory.Single(i => i.InstanceId == id).Series.Select(s => new SeriesValues(s.Index, s.Id, s.Name, s.Type,
                    bars.Select(b => new Reading(b.Index, s.Index == 0 ? "stored" : s.Index == 1 ? "out-of-range" : "unsupported-series-type",
                        s.Index == 0 ? (b.Index == 0 ? Offset : 2.3734168439032370856068028862m + Offset).ToString(System.Globalization.CultureInfo.InvariantCulture) : null)).ToArray())).ToArray())).ToArray();
            if (Fault == "missing-row") bars = bars.Skip(1).ToArray();
            if (Fault == "batch-candle" && request.IndicatorIds![0] == "indicator64") bars[0] = bars[0] with { Close = "10" };
            return JsonSerializer.SerializeToElement(new { chart = Chart, startIndex = request.StartIndex, count = request.Count,
                capturedUtc = DateTime.UtcNow, nextIndex = request.StartIndex + request.Count, bars, indicators }, Wire.Json);
        }
    }
    private static async Task<CollectionState> Wait(HistoryCollector collector, string id)
    {
        for (int n = 0; n < 500; n++)
        { var state = await collector.StatusAsync(id, default); if (state.State != "collecting") return state; await Task.Delay(10); }
        throw new Exception("Collector fixture timed out");
    }
    public static async Task Run(Action<bool, string> check, Func<Func<Task>, string, string, Task> reject, string evidence)
    {
        string root = Path.Combine(evidence, "history-fixtures", Guid.NewGuid().ToString("N"));
        HistoryCollector Collector(Fixture f, string name, CancellationToken ct = default) => new(f.Send, Path.Combine(root, name), ct, 0);
        async Task<CollectionState> Capture(HistoryCollector c, Fixture f, int page = 3)
        { var started = await c.StartAsync(f.Chart.ChartId, f.Revision, f.Ids, 0, null, page, default); return await Wait(c, started.DatasetId); }
        var normal = new Fixture(); var collector = Collector(normal, "normal");
        check(collector.CollectionTimeoutMinutes == 60, "Bulk deadline defaults to 60 minutes rather than 15");
        check(new HistoryCollector(normal.Send, root, collectionTimeoutMinutes: 120).CollectionTimeoutMinutes == 120,
            "Bulk deadline can be configured to 120 minutes");
        foreach (int invalid in new[] { 0, 241 })
        {
            bool refused = false;
            try { _ = new HistoryCollector(normal.Send, root, collectionTimeoutMinutes: invalid); }
            catch (ArgumentOutOfRangeException) { refused = true; }
            check(refused, "Bulk deadline rejects out-of-bounds minutes " + invalid);
        }
        foreach (string transient in new[] { "budget", "eof", "busy", "timeout", "bridge-expired" })
        {
            int failures = 0;
            var f = new Fixture
            {
                Before = (x, r) =>
                {
                    if (r.Operation != "read_completed_bars" || failures >= 2) return;
                    failures++;
                    if (transient == "timeout") throw new BridgeRequestTimeoutException("ATAS bridge request exceeded its 12-second timeout; the collection was not cancelled.", new OperationCanceledException());
                    if (transient == "bridge-expired") throw new BridgeException("Chart bridge unavailable or expired. Call list_charts again.");
                    if (transient == "eof") throw new EndOfStreamException("Interrupted stream fixture");
                    throw new BridgeException(transient == "budget" ? "Read exceeded the 250 ms chart work budget; request fewer bars or indicators." : "Chart reader busy. Retry.");
                }
            };
            var c = Collector(f, "retry-" + transient); var s = await Capture(c, f);
            check(s.State == "complete" && s.TransientRetries == 2 && s.CompletedRequests == 4,
                "Bulk retries transient " + transient + " without skipping or counting failed pages");
            check(File.ReadAllLines(Path.Combine(s.Directory, "retries.jsonl")).Length == 2,
                "Bulk records each transient " + transient + " retry");
            var m = await c.ManifestAsync(s.DatasetId, default);
            check(m.Pages.Zip(m.VerificationPages).All(p => p.First.PayloadHash == p.Second.PayloadHash),
                "Retried " + transient + " pages retain full-pass equality checks");
        }
        int permanentAttempts = 0;
        var exhausted = new Fixture
        {
            Before = (x, r) =>
            {
                if (r.Operation != "read_completed_bars") return;
                permanentAttempts++;
                throw new BridgeException("Read exceeded the 250 ms chart work budget; request fewer bars or indicators.");
            }
        };
        var exhaustedState = await Capture(Collector(exhausted, "exhausted"), exhausted);
        check(exhaustedState.State == "failed" && permanentAttempts == 5 && exhaustedState.TransientRetries == 4 &&
            !File.Exists(Path.Combine(exhaustedState.Directory, "manifest.json")),
            "Persistent budget failures stop after five attempts without publishing a dataset");
        int identityAttempts = 0;
        var identityFailure = new Fixture
        {
            Before = (x, r) =>
            {
                if (r.Operation != "read_completed_bars") return;
                identityAttempts++; throw new BridgeException("Indicator mapping changed during request.");
            }
        };
        check((await Capture(Collector(identityFailure, "no-retry-identity"), identityFailure)).State == "failed" && identityAttempts == 1,
            "Identity failures are not retried as transient errors");
        int timeoutAttempts = 0;
        var persistentTimeout = new Fixture
        {
            Before = (x, r) =>
            {
                if (r.Operation != "read_completed_bars") return;
                timeoutAttempts++;
                throw new BridgeRequestTimeoutException("ATAS bridge request exceeded its 12-second timeout; the collection was not cancelled.", new OperationCanceledException());
            }
        };
        var timedOutState = await Capture(Collector(persistentTimeout, "timeout-exhausted"), persistentTimeout);
        check(timedOutState.State == "failed" && timedOutState.TransientRetries == 4 && timeoutAttempts == 5 && timedOutState.Error!.Contains("12-second"),
            "Exhausted request timeouts are failed with an explicit cause, not reported as externally cancelled");
        var unknownCancellation = new Fixture
        {
            Before = (x, r) =>
            {
                if (r.Operation == "read_completed_bars") throw new OperationCanceledException("Unclassified child operation");
            }
        };
        var unknownState = await Capture(Collector(unknownCancellation, "unknown-cancellation"), unknownCancellation);
        check(unknownState.State == "failed" && unknownState.Error!.Contains("without a collection cancellation"),
            "Unknown child cancellation cannot masquerade as a user cancellation");
        using (var cancelRetry = new CancellationTokenSource())
        {
            var f = new Fixture
            {
                Before = (x, r) =>
                {
                    if (r.Operation != "read_completed_bars") return;
                    cancelRetry.Cancel(); throw new EndOfStreamException("Stream ended during shutdown");
                }
            };
            var s = await Capture(Collector(f, "cancel-retry", cancelRetry.Token), f);
            check(s.State == "cancelled" && s.TransientRetries == 0, "Cancelled token prevents stream retries");
        }
        int changedRetry = 0;
        var changing = new Fixture
        {
            Before = (x, r) =>
            {
                if (r.Operation != "read_completed_bars") return;
                if (changedRetry++ == 0) throw new EndOfStreamException("Transient stream loss");
                x.Revision = "new-revision";
            }
        };
        var changedState = await Capture(Collector(changing, "change-after-retry"), changing);
        check(changedState.State == "failed" && changedState.TransientRetries == 1,
            "Retry preserves expected revision and rejects a chart changed during backoff");
        var deadlineFixture = new Fixture { Gate = new() };
        var deadlineCollector = new HistoryCollector(deadlineFixture.Send, Path.Combine(root, "deadline"), pauseMs: 0, collectionTimeoutMinutes: 1);
        var deadlineStarted = await deadlineCollector.StartAsync(deadlineFixture.Chart.ChartId, deadlineFixture.Revision, deadlineFixture.Ids, 0, null, 3, default);
        CollectionState deadlineState = deadlineStarted;
        for (int i = 0; i < 800 && deadlineState.State == "collecting"; i++)
        { await Task.Delay(100); deadlineState = await deadlineCollector.StatusAsync(deadlineStarted.DatasetId, default); }
        check(deadlineState.State == "cancelled" && deadlineState.Error!.Contains("1-minute timeout") &&
            !File.Exists(Path.Combine(deadlineState.Directory, "manifest.json")),
            "Configured deadline cancels a blocked capture with an explicit timeout and no published dataset");
        var state = await Capture(collector, normal);
        var policy = JsonDocument.Parse(File.ReadAllText(Path.Combine(state.Directory, "collection-policy.json"))).RootElement;
        check(policy.GetProperty("collectionTimeoutMinutes").GetInt32() == 60 && policy.GetProperty("retryDelaysMs").GetArrayLength() == 4,
            "Capture retains its timeout and retry policy");
        check(state.State == "complete" && state.Count == 5 && state.CompletedRequests == 4, "Bulk capture completes two full passes and excludes forming bar");
        var manifest = await collector.ManifestAsync(state.DatasetId, default);
        check(manifest.Pages.Length == 2 && manifest.VerificationPages.Length == 2 && manifest.Pages.Zip(manifest.VerificationPages).All(p => p.First.PayloadHash == p.Second.PayloadHash), "Every saved page has matching full-pass verification evidence");
        var saved = JsonSerializer.SerializeToElement(await collector.ReadAsync(state.DatasetId, 0, 5, normal.Ids, default), Wire.Json);
        check(saved.GetProperty("bars").GetArrayLength() == 5 && saved.GetProperty("bars")[0].GetProperty("time").GetString() == saved.GetProperty("bars")[1].GetProperty("time").GetString(), "Bulk saved read preserves duplicate-time bars across pages");
        var series = saved.GetProperty("indicators")[0].GetProperty("series");
        check(series[0].GetProperty("values")[0].GetProperty("value").GetString() == "0" && series[0].GetProperty("values")[1].GetProperty("value").GetString() == "2.3734168439032370856068028862", "Bulk decimal precision and stored zero survive disk roundtrip");
        check(series[1].GetProperty("values")[0].GetProperty("value").ValueKind == JsonValueKind.Null && series[2].GetProperty("values")[0].GetProperty("status").GetString() == "unsupported-series-type", "Bulk missing/unsupported statuses remain explicit");
        int reads = normal.Reads; normal.Instrument = "NQ"; normal.Revision = "r2";
        await collector.ReadAsync(state.DatasetId, 2, 3, [normal.Ids[1]], default);
        check(normal.Reads == reads, "Saved dataset remains readable offline after live instrument changes");
        await reject(async () => await collector.ReadAsync(state.DatasetId, 4, 2, normal.Ids, default), "outside", "Saved reads reject out-of-range indices");
        await reject(async () => await collector.StatusAsync("../escape", default), "dataset_id", "Dataset paths cannot escape storage root");
        await reject(async () => await collector.StartAsync(normal.Chart.ChartId, "r1", normal.Ids, 0, null, 3, default), "revision", "Capture start refuses stale selection token");
        var growing = new Fixture { Before = (f, r) => { if (f.Reads >= 2) f.Loaded = 8; } };
        var growth = await Capture(Collector(growing, "growth"), growing);
        check(growth.State == "complete" && growth.Count == 5, "New completed bars do not extend the frozen collection cutoff");

        foreach (string change in new[] { "reload", "instrument", "timeframe", "addition", "removal", "settings", "history-base", "values", "metadata" })
        {
            var f = new Fixture
            {
                Before = (x, r) =>
                {
                    if (x.Reads < 2) return;
                    if (change == "values") x.Offset = 1;
                    else if (change == "metadata") x.MetadataHash = "changed";
                    else if (change == "instrument") x.Instrument = "NQ";
                    else if (change == "timeframe") x.TimeFrame = "40";
                    else x.Revision = "changed-" + change;
                }
            };
            var c = Collector(f, change); var failed = await Capture(c, f);
            check(failed.State == "failed" && !File.Exists(Path.Combine(failed.Directory, "manifest.json")), "Bulk refuses mixed dataset after " + change);
            await reject(async () => await c.ReadAsync(failed.DatasetId, 0, 1, f.Ids, default), "not complete", "Incomplete " + change + " capture is unreadable");
        }
        var legacy = new Fixture { MetadataMissing = true }; var lc = Collector(legacy, "legacy");
        await reject(async () => await lc.StartAsync(legacy.Chart.ChartId, legacy.Revision, legacy.Ids, 0, null, 3, default), "metadata unavailable", "New collection refuses legacy reader without chart metadata");
        foreach (string fault in new[] { "disconnect", "missing-row" })
        {
            var f = new Fixture { Fault = fault }; var s = await Capture(Collector(f, fault), f);
            check(s.State == "failed", "Bulk rejects " + fault + " rather than completing partial history");
        }
        var wide = new Fixture { IndicatorCount = 65 }; var wc = Collector(wide, "wide"); var ws = await Capture(wc, wide);
        var wm = await wc.ManifestAsync(ws.DatasetId, default);
        check(ws.State == "complete" && wm.Pages.Length == 4 && wm.Pages.All(p => p.IndicatorIds.Length <= 64), "More than 64 indicators are collected in reconciled batches");
        var crossBatch = new Fixture { IndicatorCount = 65, Fault = "batch-candle" };
        check((await Capture(Collector(crossBatch, "batch"), crossBatch)).State == "failed", "Candle disagreement between indicator batches rejects capture");
        var blocked = new Fixture { Gate = new() }; var bc = Collector(blocked, "cancel");
        var bs = await bc.StartAsync(blocked.Chart.ChartId, blocked.Revision, blocked.Ids, 0, null, 3, default);
        var runningList = JsonSerializer.SerializeToElement(await bc.ListAsync(default), Wire.Json);
        check(runningList.GetProperty("datasets").EnumerateArray().Any(s => s.GetProperty("datasetId").GetString() == bs.DatasetId && s.GetProperty("state").GetString() == "collecting"),
            "Collection list includes active captures");
        await reject(async () => await bc.StartAsync(blocked.Chart.ChartId, blocked.Revision, blocked.Ids, 0, null, 3, default), "already running", "Only one collector per chart owns the cross-process lock");
        await bc.CancelAsync(bs.DatasetId, default); blocked.Gate.SetResult();
        check((await Wait(bc, bs.DatasetId)).State == "cancelled", "Cancellation retains incomplete evidence and never publishes a dataset");
        using var shutdown = new CancellationTokenSource();
        var stopping = new Fixture { Gate = new() }; var sc = Collector(stopping, "shutdown", shutdown.Token);
        var ss = await sc.StartAsync(stopping.Chart.ChartId, stopping.Revision, stopping.Ids, 0, null, 3, default);
        shutdown.Cancel();
        check((await Wait(sc, ss.DatasetId)).State == "cancelled", "Host shutdown cancels active capture");
        var dead = bs with { State = "collecting", OwnerPid = int.MaxValue };
        await File.WriteAllTextAsync(Path.Combine(bs.Directory, "status.json"), JsonSerializer.Serialize(dead, Wire.Json));
        check((await bc.StatusAsync(bs.DatasetId, default)).State == "interrupted", "Abrupt host exit is reported as interrupted, never complete");
        var listedComplete = JsonSerializer.SerializeToElement(await collector.ListAsync(default), Wire.Json).GetProperty("datasets");
        var listedFailed = JsonSerializer.SerializeToElement(await Collector(identityFailure, "no-retry-identity").ListAsync(default), Wire.Json).GetProperty("datasets");
        var listedCancelled = JsonSerializer.SerializeToElement(await deadlineCollector.ListAsync(default), Wire.Json).GetProperty("datasets");
        var listedInterrupted = JsonSerializer.SerializeToElement(await bc.ListAsync(default), Wire.Json).GetProperty("datasets");
        check(listedComplete.EnumerateArray().Any(s => s.GetProperty("state").GetString() == "complete") &&
              listedFailed.EnumerateArray().Any(s => s.GetProperty("state").GetString() == "failed") &&
              listedCancelled.EnumerateArray().Any(s => s.GetProperty("state").GetString() == "cancelled") &&
              listedInterrupted.EnumerateArray().Any(s => s.GetProperty("state").GetString() == "interrupted"),
              "Collection listing includes complete, failed, cancelled and interrupted states without filtering");
        string pagePath = Path.Combine(state.Directory, manifest.Pages[0].File);
        await File.AppendAllTextAsync(pagePath, " ");
        await reject(async () => await collector.ReadAsync(state.DatasetId, 0, 1, normal.Ids, default), "hash mismatch", "Saved page corruption detected before reuse");
        await File.AppendAllTextAsync(Path.Combine(state.Directory, "manifest.json"), " ");
        await reject(async () => await collector.ManifestAsync(state.DatasetId, default), "hash mismatch", "Saved manifest corruption detected before reuse");
    }
}
