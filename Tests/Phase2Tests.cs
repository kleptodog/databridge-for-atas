using System.IO.Pipes;
using System.Text.Json;
using ATAS.Indicators;
using Advanced_Time_And_Sales.Indicators.other;
using DataBridge.Atas.Bridge;
using DataBridge.Atas.Reader;
using OFT.Platform.ViewModels.Charting;

internal static class Phase2Tests
{
    public static async Task Run(Action<bool, string> check, Func<Func<Task>, string, string, Task> reject)
    {
        var t0 = new DateTime(2026, 12, 22, 14, 0, 0, DateTimeKind.Unspecified);

        // 1. 0-bar chart rejected cleanly
        var emptyCore = new ChartCore();
        var emptyPanel = new FixturePanel { Id = "Chart" };
        emptyCore.Data.Panels.Add(emptyPanel);
        var emptyProv = new IndicatorDataProvider { ChartInfo = new FixtureChart(emptyCore), Candles = [] };
        var emptyInd = new Indicator { DataProvider = emptyProv, Panel = "Chart", Name = "EMA" };
        emptyInd.DataSeries.Clear();
        emptyInd.DataSeries.Add(new ValueDataSeries("Main"));
        var emptyReader = new DataBridgeReader { DataProvider = emptyProv, ChartLabel = "Empty" };
        emptyPanel.Items.AddRange([emptyInd, emptyReader]);
        emptyReader.Attach();
        try
        {
            var inv0 = JsonSerializer.SerializeToElement(await emptyReader.ExecuteAsync(new("list_indicators", emptyReader.ChartId), default), Wire.Json);
            string rev0 = inv0.GetProperty("chart").GetProperty("revision").GetString()!;
            string id0 = inv0.GetProperty("indicators")[0].GetProperty("instanceId").GetString()!;
            check(inv0.GetProperty("chart").GetProperty("capabilities").EnumerateArray().Select(x => x.GetString()).Contains(Wire.CapReadCurrentValues),
                "ChartListing advertises read_current_values capability");
            await reject(async () => await emptyReader.ExecuteAsync(new("read_current_values", emptyReader.ChartId, rev0, IndicatorIds: [id0]), default),
                "no loaded bars", "read_current_values rejects 0-bar chart with clear no-data error");
        }
        finally { emptyReader.Detach(); }

        // 2. 1-bar chart: live tick keeps revision stable, include_last_completed=true returns null + reason, 1->2 close invalidates revision
        var oneCore = new ChartCore();
        var onePanel = new FixturePanel { Id = "Chart" };
        oneCore.Data.Panels.Add(onePanel);
        var oneCandles = new List<Candle> { new(t0, 100, 101, 99, 100.5m) };
        var oneProv = new IndicatorDataProvider { ChartInfo = new FixtureChart(oneCore), Candles = oneCandles };
        var oneSeries = new ValueDataSeries("Main", 10.25m);
        var oneInd = new Indicator { DataProvider = oneProv, Panel = "Chart", Name = "EMA" };
        oneInd.DataSeries.Clear();
        oneInd.DataSeries.Add(oneSeries);
        var oneReader = new DataBridgeReader { DataProvider = oneProv, ChartLabel = "OneBar" };
        onePanel.Items.AddRange([oneInd, oneReader]);
        oneReader.Attach();
        try
        {
            var inv1 = JsonSerializer.SerializeToElement(await oneReader.ExecuteAsync(new("list_indicators", oneReader.ChartId), default), Wire.Json);
            string rev1 = inv1.GetProperty("chart").GetProperty("revision").GetString()!;
            string id1 = inv1.GetProperty("indicators")[0].GetProperty("instanceId").GetString()!;

            // Mutate bar 0 OHLC while keeping Time/TimeKind constant (forming tick)
            oneCandles[0] = new Candle(t0, 100, 105, 98, 104.25m);
            var cur1 = JsonSerializer.SerializeToElement(await oneReader.ExecuteAsync(
                new("read_current_values", oneReader.ChartId, rev1, IndicatorIds: [id1], IncludeLastCompleted: true), default), Wire.Json);
            check(cur1.GetProperty("barState").GetString() == "forming"
                && cur1.GetProperty("currentBar").GetProperty("isForming").GetBoolean() == true
                && cur1.GetProperty("currentBar").GetProperty("index").GetInt32() == 0
                && cur1.GetProperty("currentBar").GetProperty("close").GetString() == "104.25"
                && cur1.GetProperty("lastCompleted").ValueKind == JsonValueKind.Null
                && !string.IsNullOrEmpty(cur1.GetProperty("lastCompletedUnavailableReason").GetString())
                && cur1.GetProperty("observationStartUtc").GetString()!.Length > 10
                && cur1.GetProperty("observationEndUtc").GetString()!.Length > 10,
                "1-bar live OHLC tick keeps revision stable and returns provisional forming bar with lastCompleted=null and reason");

            // 1-bar -> 2-bar first close must invalidate revision!
            oneCandles.Add(new Candle(t0.AddMinutes(1), 104.25m, 106, 103, 105));
            await reject(async () => await oneReader.ExecuteAsync(
                new("read_current_values", oneReader.ChartId, rev1, IndicatorIds: [id1]), default),
                "revision", "1-bar to 2-bar first close invalidates expected_revision");
        }
        finally { oneReader.Detach(); }

        // 3. 2+ bar chart: full semantics, zero/null/unsupported, no backfill, rollover, jump, reload, detach, series replacement, completed exclusion
        var core = new ChartCore();
        var panel = new FixturePanel { Id = "Chart" };
        core.Data.Panels.Add(panel);
        var candles = new List<Candle>
        {
            new(t0, 10, 12, 9, 11),
            new(t0.AddMinutes(1), 11, 13, 10, 12),
            new(t0.AddMinutes(2), 12, 14, 11, 13)
        };
        var prov = new IndicatorDataProvider { ChartInfo = new FixtureChart(core), Candles = candles };
        var zeroSeries = new ValueDataSeries("ZeroMain", 5m, 42m, 0m) { ShowZeroValue = false };
        var shortSeries = new ValueDataSeries("Short", 5m, 99m); // out-of-range on forming bar index 2
        var unsupSeries = new UnsupportedSeries();
        var ind = new Indicator { DataProvider = prov, Panel = "Chart", Name = "Probe" };
        ind.DataSeries.Clear();
        ind.DataSeries.AddRange([zeroSeries, shortSeries, unsupSeries]);
        var reader = new DataBridgeReader { DataProvider = prov, ChartLabel = "Phase2 Fixture" };
        panel.Items.AddRange([ind, reader]);
        reader.Attach();
        async Task<JsonElement> Call(BridgeRequest r) => JsonSerializer.SerializeToElement(await reader.ExecuteAsync(r, default), Wire.Json);
        try
        {
            var inv = await Call(new("list_indicators", reader.ChartId));
            string rev = inv.GetProperty("chart").GetProperty("revision").GetString()!;
            string indId = inv.GetProperty("indicators")[0].GetProperty("instanceId").GetString()!;
            check(inv.GetProperty("indicators")[0].GetProperty("series")[0].GetProperty("showZeroValue").GetBoolean() == false,
                "SeriesListing exposes display-only showZeroValue metadata alongside current reads");

            // Mutate live forming bar (index 2)
            candles[2] = new Candle(t0.AddMinutes(2), 12, 18, 11, 17.5m);
            var combined = await Call(new("read_current_values", reader.ChartId, rev, IndicatorIds: [indId], IncludeLastCompleted: true));
            var curSeries = combined.GetProperty("indicators")[0].GetProperty("series");
            var lcSeries = combined.GetProperty("lastCompleted").GetProperty("indicators")[0].GetProperty("series");
            check(combined.GetProperty("barState").GetString() == "forming"
                && combined.GetProperty("currentBar").GetProperty("index").GetInt32() == 2
                && combined.GetProperty("currentBar").GetProperty("close").GetString() == "17.5"
                && combined.GetProperty("lastCompleted").GetProperty("index").GetInt32() == 1
                && curSeries[0].GetProperty("values")[0].GetProperty("value").GetString() == "0"
                && lcSeries[0].GetProperty("values")[0].GetProperty("value").GetString() == "42"
                && curSeries[1].GetProperty("values")[0].GetProperty("status").GetString() == "out-of-range"
                && curSeries[1].GetProperty("values")[0].GetProperty("value").ValueKind == JsonValueKind.Null
                && lcSeries[1].GetProperty("values")[0].GetProperty("value").GetString() == "99"
                && curSeries[2].GetProperty("values")[0].GetProperty("status").GetString() == "unsupported-series-type",
                "read_current_values preserves genuine 0, out-of-range/null, unsupported-series-type, and never backfills from lastCompleted");

            // Completed-bar tools MUST still strictly exclude forming bar index 2
            await reject(async () => await Call(new("read_completed_bars", reader.ChartId, rev, 2, 1, [indId])),
                "forming", "read_completed_bars still strictly excludes forming bar");
            var byTimeForming = await Call(new("read_completed_bars_by_time", reader.ChartId, rev,
                FromTime: "2026-12-22T14:02:00", ToTime: "2026-12-22T14:02:00", IndicatorIds: [indId]));
            check(byTimeForming.GetProperty("count").GetInt32() == 0,
                "read_completed_bars_by_time still strictly excludes forming bar");

            // Stale revision rejected
            await reject(async () => await Call(new("read_current_values", reader.ChartId, "stale-rev", IndicatorIds: [indId])),
                "revision", "read_current_values rejects stale expected_revision");

            // Failed completed comparison fails entire combined request
            int readCount = 0;
            zeroSeries.OnRead = (idx, val) => { readCount++; return idx == 1 && readCount > 2 ? val + 1m : val; };
            await reject(async () => await Call(new("read_current_values", reader.ChartId, rev, IndicatorIds: [indId], IncludeLastCompleted: true)),
                "changed between", "Failed lastCompleted comparison fails entire combined read_current_values call");
            zeroSeries.OnRead = null;

            // Single-bar rollover during current read (before completed comparison)
            bool rolled = false;
            zeroSeries.OnRead = (idx, val) =>
            {
                if (idx == 2 && !rolled) { rolled = true; candles.Add(new Candle(t0.AddMinutes(3), 17.5m, 18, 17, 17.5m)); }
                return val;
            };
            await reject(async () => await Call(new("read_current_values", reader.ChartId, rev, IndicatorIds: [indId])),
                "new bar formed", "Single-bar rollover during read_current_values fails fast with retryable error");
            zeroSeries.OnRead = null;
            candles.RemoveAt(3);

            // Rollover during final check AFTER completed comparison (triggered during second completed read!)
            int cmpHits = 0;
            bool rolledLate = false;
            zeroSeries.OnRead = (idx, val) =>
            {
                if (idx == 1 && ++cmpHits == 2 && !rolledLate) { rolledLate = true; candles.Add(new Candle(t0.AddMinutes(3), 17.5m, 18, 17, 17.5m)); }
                return val;
            };
            await reject(async () => await Call(new("read_current_values", reader.ChartId, rev, IndicatorIds: [indId], IncludeLastCompleted: true)),
                "new bar formed", "Rollover during final check after completed comparison is rejected");
            zeroSeries.OnRead = null;
            candles.RemoveAt(3);

            // Multi-bar jump during read
            bool jumped = false;
            zeroSeries.OnRead = (idx, val) =>
            {
                if (idx == 2 && !jumped)
                {
                    jumped = true;
                    candles.Add(new Candle(t0.AddMinutes(3), 17.5m, 18, 17, 17.5m));
                    candles.Add(new Candle(t0.AddMinutes(4), 17.5m, 19, 17, 18.5m));
                }
                return val;
            };
            await reject(async () => await Call(new("read_current_values", reader.ChartId, rev, IndicatorIds: [indId])),
                "new bar formed", "Multi-bar jump during read_current_values is rejected");
            zeroSeries.OnRead = null;
            candles.RemoveAt(4);
            candles.RemoveAt(3);

            // Reload at equal count (generation bump mid-read)
            bool genBumped = false;
            zeroSeries.OnRead = (idx, val) =>
            {
                if (idx == 2 && !genBumped) { genBumped = true; reader.Recalculate(); }
                return val;
            };
            await reject(async () => await Call(new("read_current_values", reader.ChartId, rev, IndicatorIds: [indId])),
                "reloaded", "Reload/recalculate at equal count during read_current_values is rejected");
            zeroSeries.OnRead = null;
            inv = await Call(new("list_indicators", reader.ChartId));
            rev = inv.GetProperty("chart").GetProperty("revision").GetString()!;

            // Reload at equal count (bar-0/current time replaced without generation bump)
            bool timeReplaced = false;
            var origCurrent = candles[2];
            zeroSeries.OnRead = (idx, val) =>
            {
                if (idx == 2 && !timeReplaced) { timeReplaced = true; candles[2] = origCurrent with { Time = t0.AddMinutes(99) }; }
                return val;
            };
            await reject(async () => await Call(new("read_current_values", reader.ChartId, rev, IndicatorIds: [indId])),
                "bar identity changed", "Equal-count current-bar timestamp replacement is rejected");
            zeroSeries.OnRead = null;
            candles[2] = origCurrent;

            // Chart detach (ChartInfo replaced mid-read)
            var origChart = prov.ChartInfo;
            bool detached = false;
            zeroSeries.OnRead = (idx, val) =>
            {
                if (idx == 2 && !detached) { detached = true; prov.ChartInfo = new FixtureChart(core); }
                return val;
            };
            await reject(async () => await Call(new("read_current_values", reader.ChartId, rev, IndicatorIds: [indId])),
                "detached", "Chart detach (ChartInfo reference swap) during read_current_values is rejected");
            zeroSeries.OnRead = null;
            prov.ChartInfo = origChart;

            // Series replacement mid-read
            var origSeries0 = ind.DataSeries[0];
            bool replaced = false;
            zeroSeries.OnRead = (idx, val) =>
            {
                if (idx == 2 && !replaced) { replaced = true; ind.DataSeries[0] = new ValueDataSeries("ZeroMain", 5m, 42m, 0m); }
                return val;
            };
            await reject(async () => await Call(new("read_current_values", reader.ChartId, rev, IndicatorIds: [indId])),
                "replaced", "Series replacement during read_current_values is rejected");
            zeroSeries.OnRead = null;
            ind.DataSeries[0] = origSeries0;
        }
        finally { reader.Detach(); }

        // 4. 2-row cell budget enforcement (10,001 series: 1x passes <= 20,000, 2x fails > 20,000)
        var wideCore = new ChartCore();
        var widePanel = new FixturePanel { Id = "Chart" };
        wideCore.Data.Panels.Add(widePanel);
        var wideProv = new IndicatorDataProvider
        {
            ChartInfo = new FixtureChart(wideCore),
            Candles = [new(t0, 1, 2, 0, 1), new(t0.AddMinutes(1), 1, 2, 0, 1)]
        };
        var wideInd = new Indicator { DataProvider = wideProv, Panel = "Chart", Name = "UltraWide" };
        wideInd.DataSeries.Clear();
        var sharedSeries = new ValueDataSeries("S", 1m, 2m);
        for (int s = 0; s < 10_001; s++) wideInd.DataSeries.Add(sharedSeries);
        var wideReader = new DataBridgeReader { DataProvider = wideProv };
        widePanel.Items.AddRange([wideInd, wideReader]);
        wideReader.Attach();
        try
        {
            var wInv = JsonSerializer.SerializeToElement(await wideReader.ExecuteAsync(new("list_indicators", wideReader.ChartId), default), Wire.Json);
            string wRev = wInv.GetProperty("chart").GetProperty("revision").GetString()!;
            string wId = wInv.GetProperty("indicators")[0].GetProperty("instanceId").GetString()!;
            var singleOk = JsonSerializer.SerializeToElement(await wideReader.ExecuteAsync(
                new("read_current_values", wideReader.ChartId, wRev, IndicatorIds: [wId], IncludeLastCompleted: false), default), Wire.Json);
            check(singleOk.GetProperty("indicators")[0].GetProperty("series").GetArrayLength() == 10_001,
                "10,001-series read_current_values(include_last_completed=false) fits within 20,000 cell budget");
            await reject(async () => await wideReader.ExecuteAsync(
                new("read_current_values", wideReader.ChartId, wRev, IndicatorIds: [wId], IncludeLastCompleted: true), default),
                "20002", "10,001-series read_current_values(include_last_completed=true) charges 2x rows and fails cleanly");
        }
        finally { wideReader.Detach(); }

        // 5. Late observation-window mutation & loading-during-comparison regression tests (Codex Phase 2 review)
        var lateCore = new ChartCore();
        var latePanel = new FixturePanel();
        lateCore.Data.Panels.Add(latePanel);
        var lateOrigChart = new FixtureChart(lateCore);
        var lateDp = new IndicatorDataProvider
        {
            ChartInfo = lateOrigChart,
            Candles = Enumerable.Range(0, 6).Select(n => new Candle(n < 2 ? t0 : t0.AddMinutes(n), 10, 12, 9, 11)).ToList()
        };
        var lateInd = new Indicator { DataProvider = lateDp, Panel = "1", Name = "LateProbe" };
        var lateMain = new ValueDataSeries("X", 10m, 11m, 12m, 13m, 14m, 15m, 16m);
        lateInd.DataSeries.Clear();
        lateInd.DataSeries.Add(lateMain);
        var lateReader = new DataBridgeReader { DataProvider = lateDp, ChartLabel = "Late Fixture" };
        latePanel.Items.AddRange([lateInd, lateReader]);
        lateReader.Attach();
        try
        {
            async Task<BridgeRequest> GetLateReq(bool compare)
            {
                var inv = JsonSerializer.SerializeToElement(await lateReader.ExecuteAsync(new("list_indicators", lateReader.ChartId), default), Wire.Json);
                string lRev = inv.GetProperty("chart").GetProperty("revision").GetString()!;
                string lId = inv.GetProperty("indicators")[0].GetProperty("instanceId").GetString()!;
                return new("read_current_values", lateReader.ChartId, lRev, IndicatorIds: [lId], IncludeLastCompleted: compare);
            }

            // 5a. Loading flips true during the 2nd completed comparison read
            var cmpReq = await GetLateReq(true);
            int lateHits = 0;
            lateMain.OnRead = (idx, v) => { if (idx == 4 && ++lateHits == 2) lateInd.IsLoading = true; return v; };
            try
            {
                await reject(async () => await lateReader.ExecuteAsync(cmpReq, default),
                    "Indicator changed during read", "Late loading change during second completed comparison read rejected");
                check(lateHits == 2, "Second completed comparison read reached before late loading rejection");
            }
            finally { lateMain.OnRead = null; lateInd.IsLoading = false; }

            // 5b. All 6 late mutations + ordinary same-bar OHLC tick control on final GetCandle(currentIdx)
            // Tested on BOTH include_last_completed=false (current-only) and true (combined).
            foreach (bool compare in new[] { false, true })
            {
                string mode = compare ? "combined" : "current-only";
                foreach (var (action, expectedMsg) in new (string, string?)[]
                {
                    ("append", "bar count"),
                    ("recalculate", "reloaded or recalculated"),
                    ("detach", "detached"),
                    ("loading", "Indicator changed during read"),
                    ("replaceSeries", "series were replaced"),
                    ("same-count new time", "Observable bar identity"),
                    ("tick OHLC", null)
                })
                {
                    var reqNow = await GetLateReq(compare);
                    var before = lateDp.Candles[5];
                    int hits = 0;
                    Indicator.OnGetCandle = idx =>
                    {
                        if (idx != 5 || ++hits != 2) return;
                        switch (action)
                        {
                            case "append": lateDp.Candles.Add(new Candle(t0.AddMinutes(6), 10, 12, 9, 11)); break;
                            case "recalculate": lateReader.Recalculate(); break;
                            case "detach": lateDp.ChartInfo = new FixtureChart(new ChartCore()); break;
                            case "loading": lateInd.IsLoading = true; break;
                            case "replaceSeries": lateInd.DataSeries[0] = new ValueDataSeries("X", 10m, 11m, 12m, 13m, 14m, 111m); break;
                            case "same-count new time": lateDp.Candles[5] = before with { Time = t0.AddMinutes(27) }; break;
                            case "tick OHLC": lateDp.Candles[5] = before with { Close = before.Close + 0.1m }; break;
                        }
                    };
                    try
                    {
                        if (expectedMsg is null)
                        {
                            var ok = JsonSerializer.SerializeToElement(await lateReader.ExecuteAsync(reqNow, default), Wire.Json);
                            check(ok.GetProperty("currentBar").GetProperty("index").GetInt32() == 5
                                && ok.GetProperty("currentBar").GetProperty("isForming").GetBoolean(),
                                $"Final lookup {action} ({mode}) succeeds cleanly");
                        }
                        else
                        {
                            await reject(async () => await lateReader.ExecuteAsync(reqNow, default),
                                expectedMsg, $"Final lookup {action} ({mode}) rejected");
                        }
                        check(hits == 2, $"Reached final GetCandle lookup for {action} ({mode})");
                    }
                    finally
                    {
                        Indicator.OnGetCandle = null;
                        if (lateDp.Candles.Count == 7) lateDp.Candles.RemoveAt(6);
                        lateDp.ChartInfo = lateOrigChart;
                        lateDp.Candles[5] = before;
                        lateInd.IsLoading = false;
                        lateInd.DataSeries[0] = lateMain;
                    }
                }
            }

            // 5c. Distinct-series 20,000-cell budget checks (10,000 and 10,001 distinct ValueDataSeries)
            foreach (int n in new[] { 10_000, 10_001 })
            {
                lateInd.DataSeries.Clear();
                for (int i = 0; i < n; i++)
                    lateInd.DataSeries.Add(new ValueDataSeries("s" + i, 0m, 1m, 2m, 3m, 4m, i));
                var dInv = JsonSerializer.SerializeToElement(await lateReader.ExecuteAsync(new("list_indicators", lateReader.ChartId), default), Wire.Json);
                string dRev = dInv.GetProperty("chart").GetProperty("revision").GetString()!;
                string dId = dInv.GetProperty("indicators")[0].GetProperty("instanceId").GetString()!;
                var oneRow = JsonSerializer.SerializeToElement(await lateReader.ExecuteAsync(
                    new("read_current_values", lateReader.ChartId, dRev, IndicatorIds: [dId], IncludeLastCompleted: false), default), Wire.Json);
                var sArr = oneRow.GetProperty("indicators")[0].GetProperty("series");
                check(sArr.GetArrayLength() == n && sArr[n - 1].GetProperty("values")[0].GetProperty("value").GetString() == (n - 1).ToString(),
                    $"{n} distinct series single-row read succeeds with exact final value");
                if (n == 10_000)
                {
                    var twoRow = JsonSerializer.SerializeToElement(await lateReader.ExecuteAsync(
                        new("read_current_values", lateReader.ChartId, dRev, IndicatorIds: [dId], IncludeLastCompleted: true), default), Wire.Json);
                    check(twoRow.GetProperty("indicators")[0].GetProperty("series").GetArrayLength() == n
                        && twoRow.GetProperty("lastCompleted").GetProperty("indicators")[0].GetProperty("series")[n - 1].GetProperty("values")[0].GetProperty("value").GetString() == "4",
                        "10,000 distinct series with comparison (20,000 cells) succeeds");
                }
                else
                {
                    await reject(async () => await lateReader.ExecuteAsync(
                        new("read_current_values", lateReader.ChartId, dRev, IndicatorIds: [dId], IncludeLastCompleted: true), default),
                        "20002", "10,001 distinct series with comparison (20,002 cells) rejected cleanly");
                }
            }
        }
        finally
        {
            Indicator.OnGetCandle = null;
            lateMain.OnRead = null;
            lateReader.Detach();
        }

        // 6. Mixed v1.0.1 reader rejection for read_current_values over real named pipe
        string bridgeId = Guid.NewGuid().ToString("N");
        string pipeName = $"{Wire.PipePrefix}{Environment.ProcessId}.{bridgeId}";
        var oldDesc = new BridgeDescriptor(Wire.Version, bridgeId, pipeName, Environment.ProcessId, DateTime.UtcNow);
        using var stopOld = new CancellationTokenSource();
        var oldServer = Task.Run(async () =>
        {
            try
            {
                await using var sp = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await sp.WaitForConnectionAsync(stopOld.Token);
                _ = await Wire.ReadAsync<BridgeRequest>(sp, stopOld.Token, 64 * 1024);
                await Wire.WriteAsync(sp, new BridgeReply(false, Error: "Unknown read-only operation."), stopOld.Token);
            }
            catch { }
        });
        try
        {
            var bc = new BridgeClient();
            await reject(async () => await bc.SendAsync(oldDesc, new("read_current_values", bridgeId + ":r", "rev", IndicatorIds: ["i1"]), default),
                "1.1.0+", "v1.0.1 reader read_current_values produces clean upgrade guidance error");
        }
        finally
        {
            stopOld.Cancel();
            try { await oldServer.WaitAsync(TimeSpan.FromSeconds(1)); } catch { }
        }
    }
}
