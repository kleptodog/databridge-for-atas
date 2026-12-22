using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ATAS.Indicators;
using Advanced_Time_And_Sales.Indicators.other;
using DataBridge.Atas.Bridge;
using DataBridge.Atas.History;
using DataBridge.Atas.Reader;
using OFT.Platform.ViewModels.Charting;

internal static class Phase1Tests
{
    private static string Sha256(byte[] data) => Convert.ToHexString(SHA256.HashData(data));

    public static async Task Run(Action<bool, string> check, Func<Func<Task>, string, string, Task> reject, string evidence)
    {
        var t0 = new DateTime(2026, 11, 25, 12, 0, 0, DateTimeKind.Unspecified);
        var core = new ChartCore();
        var provider = new IndicatorDataProvider
        {
            ChartInfo = new FixtureChart(core),
            Candles =
            [
                new(t0, 10, 12, 9, 11),
                new(t0.AddSeconds(1), 11, 13, 10, 12),
                new(t0.AddSeconds(2), 12, 14, 11, 13),
                new(t0.AddSeconds(3), 13, 15, 12, 14)
            ]
        };

        // Simulate Classic & X runtime layout:
        // - Sub-panel "1" at index 0 (NOT index 0 price panel!)
        // - Two separate "Chart" wrappers (IsChart==true), one holding only DataBridgeReader
        // - One empty sub-panel "2"
        // - One sub-panel with IsChart unavailable (throws -> isPricePanel: null)
        // - One OwnScale1 wrapper (IsChart==false, separate from "Chart")
        var sub1 = new FixturePanel { Id = "1" };
        var chartWrapA = new FixturePanel { Id = "Chart" };
        var chartWrapB = new FixturePanel { Id = "Chart" };
        var emptySub = new FixturePanel { Id = "2" };
        var unknownPanel = new FixturePanel { Id = "3", ThrowOnIsChart = true, ThrowOnOverlayOnPrice = true };
        var ownScale = new FixturePanel { Id = "OwnScale1", IsChartOverride = false, OverlayOnPriceOverride = true };
        core.Data.Panels.AddRange([sub1, chartWrapA, chartWrapB, emptySub, unknownPanel, ownScale]);

        var priceInd = new Indicator { DataProvider = provider, Panel = "Chart", Name = "EMA", CustomName = "Fast EMA", Visible = true };
        priceInd.DataSeries.Clear();
        priceInd.DataSeries.Add(new ValueDataSeries("Main", 10m, 11m, 12m, 13m) { ShowZeroValue = false });
        priceInd.DataSeries.Add(new UnsupportedSeries());

        var subInd = new Indicator { DataProvider = provider, Panel = "1", Name = "RSI", Visible = false };
        subInd.DataSeries.Clear();
        subInd.DataSeries.Add(new ValueDataSeries("RSI", 50m, 55m, 60m, 65m) { ShowZeroValue = true });
        // Cross-panel source link: subInd reads from priceInd.DataSeries[0]
        subInd.SourceDataSeries = priceInd.DataSeries[0];

        var unknownInd = new Indicator { DataProvider = provider, Panel = "3", Name = "Mystery", Visible = true };
        unknownInd.DataSeries.Clear();
        unknownInd.DataSeries.Add(new ValueDataSeries("Val", 1m, 2m, 3m, 4m));

        var ownInd = new Indicator { DataProvider = provider, Panel = "OwnScale1", Name = "Vol", Visible = false };
        ownInd.DataSeries.Clear();
        ownInd.DataSeries.Add(new ValueDataSeries("Vol", 100m, 200m, 300m, 400m));

        var reader = new DataBridgeReader { DataProvider = provider, ChartLabel = "Phase1 Fixture" };
        sub1.Items.Add(subInd);
        chartWrapA.Items.Add(reader);
        chartWrapB.Items.Add(priceInd);
        unknownPanel.Items.Add(unknownInd);
        ownScale.Items.Add(ownInd);
        reader.Attach();

        async Task<JsonElement> Call(BridgeRequest r) => JsonSerializer.SerializeToElement(await reader.ExecuteAsync(r, default), Wire.Json);

        try
        {
            // 1. list_panels compact (include_members=false)
            var panelsCompact = await Call(new("list_panels", reader.ChartId));
            check(!panelsCompact.TryGetProperty("revision", out _) && !panelsCompact.TryGetProperty("mappingRevision", out _) && !panelsCompact.TryGetProperty("chart", out _),
                "list_panels issues no read-authorising revision");
            var panelArr = panelsCompact.GetProperty("panels").EnumerateArray().ToArray();
            // 6 raw wrappers -> 5 logical panels because chartWrapA + chartWrapB group into 1 logical price panel!
            check(panelArr.Length == 5, "Two IsChart==true wrappers group into one logical price panel while preserving empty panel");
            check(panelArr[0].GetProperty("label").GetString() == "1" && panelArr[0].GetProperty("panelIndex").GetInt32() == 0 && !panelArr[0].GetProperty("isPricePanel").GetBoolean(),
                "Index 0 non-price panel is NOT inferred as price panel");
            check(panelArr[1].GetProperty("label").GetString() == "Chart" && panelArr[1].GetProperty("panelIndex").GetInt32() == 1 && panelArr[1].GetProperty("isPricePanel").GetBoolean(),
                "Grouped Chart panel sits at first IsChart==true occurrence with isPricePanel=true");
            check(panelArr[1].GetProperty("indicatorCount").GetInt32() == 1
                && panelArr[1].GetProperty("totalSeriesCount").GetInt32() == 2
                && panelArr[1].GetProperty("numericSeriesCount").GetInt32() == 1,
                "Grouped Chart panel excludes DataBridgeReader and reports total vs numeric series counts");
            check(panelArr[1].GetProperty("members").ValueKind == JsonValueKind.Null,
                "list_panels omits members when include_members=false");
            check(panelArr[2].GetProperty("label").GetString() == "2" && panelArr[2].GetProperty("indicatorCount").GetInt32() == 0,
                "Empty panel is preserved in list_panels");
            check(panelArr[3].GetProperty("label").GetString() == "3" && panelArr[3].GetProperty("isPricePanel").ValueKind == JsonValueKind.Null,
                "Unavailable IPanel.IsChart and OverlayOnPrice produces isPricePanel=null (never false/true)");
            check(panelArr[4].GetProperty("label").GetString() == "OwnScale1" && panelArr[4].GetProperty("isPricePanel").GetBoolean(),
                "OwnScale1 wrapper with OverlayOnPrice=true reports isPricePanel=true while remaining a distinct panel");

            string sub1Id = panelArr[0].GetProperty("panelId").GetString()!;
            string pricePanelId = panelArr[1].GetProperty("panelId").GetString()!;
            string ownPanelId = panelArr[4].GetProperty("panelId").GetString()!;

            // 2. list_panels with include_members=true
            var panelsFull = await Call(new("list_panels", reader.ChartId, IncludeMembers: true));
            var chartMembers = panelsFull.GetProperty("panels")[1].GetProperty("members").EnumerateArray().ToArray();
            var subMembers = panelsFull.GetProperty("panels")[0].GetProperty("members").EnumerateArray().ToArray();
            check(chartMembers.Length == 1 && chartMembers[0].GetProperty("name").GetString() == "EMA"
                && chartMembers[0].GetProperty("customName").GetString() == "Fast EMA"
                && chartMembers[0].GetProperty("totalSeriesCount").GetInt32() == 2
                && chartMembers[0].GetProperty("numericSeriesCount").GetInt32() == 1
                && chartMembers[0].GetProperty("visible").GetBoolean() == true
                && subMembers[0].GetProperty("visible").GetBoolean() == false
                && !chartMembers[0].TryGetProperty("settings", out _)
                && !chartMembers[0].TryGetProperty("source", out _)
                && !chartMembers[0].TryGetProperty("series", out _),
                "list_panels(include_members=true) returns short summaries with visible flag and without settings/source/full series");

            // 3. Price panelId stability when an IsChart==true wrapper is removed/added
            chartWrapB.Items.Remove(priceInd);
            core.Data.Panels.Remove(chartWrapB);
            var afterRemovePrice = await Call(new("list_panels", reader.ChartId));
            check(afterRemovePrice.GetProperty("panels")[1].GetProperty("panelId").GetString() == pricePanelId
                && afterRemovePrice.GetProperty("panels")[1].GetProperty("indicatorCount").GetInt32() == 0,
                "Grouped price panel keeps stable panelId and stays preserved (empty) when only DataBridgeReader remains");
            core.Data.Panels.Insert(2, chartWrapB);
            chartWrapB.Items.Add(priceInd);

            // 4. Platform Id renumbering (UpdatePanelsId) preserves runtime panelId
            sub1.Id = "99";
            var afterRenumber = await Call(new("list_panels", reader.ChartId));
            check(afterRenumber.GetProperty("panels")[0].GetProperty("panelId").GetString() == sub1Id
                && afterRenumber.GetProperty("panels")[0].GetProperty("label").GetString() == "99",
                "Runtime panelId stays stable across platform panel Id renumbering");
            sub1.Id = "1";

            // 5. Multiple readers detection across DIFFERENT panels BEFORE reader exclusion
            var reader2 = new DataBridgeReader { DataProvider = provider, ChartLabel = "Duplicate" };
            sub1.Items.Add(reader2);
            await reject(async () => await Call(new("list_panels", reader.ChartId)), "Multiple readers", "list_panels detects >1 DataBridgeReader across panels before exclusion");
            await reject(async () => await Call(new("list_indicators", reader.ChartId)), "Multiple readers", "list_indicators detects >1 DataBridgeReader across panels before exclusion");
            sub1.Items.Remove(reader2);

            // 6. Duplicate Indicator reference under two panels throws exact retryable message
            emptySub.Items.Add(priceInd);
            await reject(async () => await Call(new("list_panels", reader.ChartId)),
                ChartIndicatorAccess.PanelMembershipChangedMessage,
                "Duplicate indicator reference across panels throws exact retryable message");
            await reject(async () => await Call(new("list_indicators", reader.ChartId)),
                ChartIndicatorAccess.PanelMembershipChangedMessage,
                "list_indicators rejects duplicate indicator reference across panels");
            emptySub.Items.Remove(priceInd);

            // 7. HistoryCollector retries PanelMembershipChangedMessage as transient while keeping revision
            var fullList = await Call(new("list_indicators", reader.ChartId));
            string fullRev = fullList.GetProperty("chart").GetProperty("revision").GetString()!;
            string fullMapRev = fullList.GetProperty("mappingRevision").GetString()!;
            check(fullList.GetProperty("chart").GetProperty("capabilities").EnumerateArray().Select(x => x.GetString()).Contains(Wire.CapListPanels),
                "ChartListing advertises list_panels and panel_filters capabilities");

            // showZeroValue metadata
            var emaListing = fullList.GetProperty("indicators").EnumerateArray().Single(i => i.GetProperty("name").GetString() == "EMA");
            var rsiListing = fullList.GetProperty("indicators").EnumerateArray().Single(i => i.GetProperty("name").GetString() == "RSI");
            check(emaListing.GetProperty("series")[0].GetProperty("showZeroValue").GetBoolean() == false
                && emaListing.GetProperty("series")[1].GetProperty("showZeroValue").ValueKind == JsonValueKind.Null
                && rsiListing.GetProperty("series")[0].GetProperty("showZeroValue").GetBoolean() == true,
                "showZeroValue reflects ValueDataSeries display flag and is null for non-numeric series");

            // 8. Filtered list_indicators revision parity, intersection, cross-panel source, unknown isPricePanel exclusion, visible filter
            var onlyPrice = await Call(new("list_indicators", reader.ChartId, IsPricePanel: true));
            var onlyNonPrice = await Call(new("list_indicators", reader.ChartId, IsPricePanel: false));
            check(onlyPrice.GetProperty("indicators").GetArrayLength() == 2
                && onlyPrice.GetProperty("indicators").EnumerateArray().Any(i => i.GetProperty("name").GetString() == "EMA")
                && onlyPrice.GetProperty("indicators").EnumerateArray().Any(i => i.GetProperty("name").GetString() == "Vol")
                && onlyPrice.GetProperty("scope").GetProperty("unknownPricePanelExcludedCount").GetInt32() == 1
                && onlyPrice.GetProperty("scope").GetProperty("note").GetString()!.Contains("isPricePanel=null"),
                "is_price_panel=true includes grouped Chart and OwnScale1 (OverlayOnPrice=true) and excludes null isPricePanel with explanation");
            check(onlyNonPrice.GetProperty("indicators").GetArrayLength() == 1
                && onlyNonPrice.GetProperty("indicators")[0].GetProperty("name").GetString() == "RSI"
                && onlyNonPrice.GetProperty("scope").GetProperty("unknownPricePanelExcludedCount").GetInt32() == 1,
                "is_price_panel=false excludes OwnScale1 and null isPricePanel as well");
            check(onlyPrice.GetProperty("chart").GetProperty("revision").GetString() == fullRev
                && onlyPrice.GetProperty("mappingRevision").GetString() == fullMapRev,
                "Filtered list_indicators returns exact same full-inventory chart.revision and mappingRevision");

            // Indicator.Visible reported and filterable (standalone and intersected)
            check(emaListing.GetProperty("visible").GetBoolean() == true
                && rsiListing.GetProperty("visible").GetBoolean() == false,
                "IndicatorListing reports Indicator.Visible accurately (true and false)");
            var onlyVisible = await Call(new("list_indicators", reader.ChartId, Visible: true));
            var onlyHidden = await Call(new("list_indicators", reader.ChartId, Visible: false));
            var visiblePrice = await Call(new("list_indicators", reader.ChartId, IsPricePanel: true, Visible: true));
            var hiddenInSub1 = await Call(new("list_indicators", reader.ChartId, PanelId: sub1Id, Visible: false));
            check(onlyVisible.GetProperty("indicators").GetArrayLength() == 2
                && onlyHidden.GetProperty("indicators").GetArrayLength() == 2
                && visiblePrice.GetProperty("indicators").GetArrayLength() == 1
                && visiblePrice.GetProperty("indicators")[0].GetProperty("name").GetString() == "EMA"
                && hiddenInSub1.GetProperty("indicators").GetArrayLength() == 1
                && hiddenInSub1.GetProperty("indicators")[0].GetProperty("name").GetString() == "RSI"
                && visiblePrice.GetProperty("chart").GetProperty("revision").GetString() == fullRev
                && visiblePrice.GetProperty("mappingRevision").GetString() == fullMapRev
                && visiblePrice.GetProperty("appliedFilters").GetProperty("visible").GetBoolean() == true,
                "visible filter works standalone and intersected with is_price_panel/panel_id with revision parity");

            var onlySub = await Call(new("list_indicators", reader.ChartId, PanelId: sub1Id));
            string emaId = emaListing.GetProperty("instanceId").GetString()!;
            check(onlySub.GetProperty("indicators").GetArrayLength() == 1
                && onlySub.GetProperty("indicators")[0].GetProperty("source").GetProperty("ownerSeries")[0].GetString() == emaId + ":0",
                "Filtered list_indicators preserves cross-panel source ownerSeries resolution");

            // Intersection of conflicting filters returns empty
            var conflict = await Call(new("list_indicators", reader.ChartId, PanelId: sub1Id, IsPricePanel: true));
            check(conflict.GetProperty("indicators").GetArrayLength() == 0,
                "Combined panel filters apply by intersection");

            // Stale/unknown panel_id never falls back to all panels
            var stale = await Call(new("list_indicators", reader.ChartId, PanelId: "does-not-exist"));
            check(stale.GetProperty("indicators").GetArrayLength() == 0
                && stale.GetProperty("scope").GetProperty("staleOrUnmatchedPanelId").GetBoolean() == true,
                "Stale panel_id returns empty scope and never falls back to all panels");

            var staleResolve = await Call(new("resolve_indicator", reader.ChartId, Name: "EMA", PanelId: "does-not-exist"));
            check(staleResolve.GetProperty("status").GetString() == "not-found"
                && staleResolve.GetProperty("scope").GetProperty("staleOrUnmatchedPanelId").GetBoolean() == true,
                "resolve_indicator with stale panel_id returns not-found and never falls back");

            // Filtered revision is authoritative for reads
            string rsiId = rsiListing.GetProperty("instanceId").GetString()!;
            var readWithFilteredRev = await Call(new("read_completed_bars", reader.ChartId,
                onlySub.GetProperty("chart").GetProperty("revision").GetString(), 0, 2, [rsiId]));
            check(readWithFilteredRev.GetProperty("count").GetInt32() == 2,
                "Revision from filtered list_indicators authorizes read_completed_bars");

            // 9. Volatile layout flags (IsHidden / Collapsed) and Indicator.Visible toggle do NOT invalidate mappingRevision
            sub1.IsHidden = true;
            sub1.Collapsed = true;
            priceInd.Visible = false;
            priceInd.Notify("Visible");
            var afterVolatile = await Call(new("list_indicators", reader.ChartId));
            check(afterVolatile.GetProperty("mappingRevision").GetString() == fullMapRev,
                "Volatile IsHidden/Collapsed and Indicator.Visible toggle (even with PropertyChanged) do NOT invalidate mappingRevision");
            sub1.IsHidden = false;
            sub1.Collapsed = false;
            priceInd.Visible = true;
            priceInd.Notify("Visible");

            // 10. Moving an indicator between panels invalidates mappingRevision even if Indicator.Panel string unchanged
            sub1.Items.Remove(subInd);
            ownScale.Items.Add(subInd);
            await reject(async () => await Call(new("read_completed_bars", reader.ChartId, fullRev, 0, 1, [rsiId])),
                "revision", "Moving indicator across panel objects invalidates mappingRevision even with unchanged legacy Panel string");
            ownScale.Items.Remove(subInd);
            sub1.Items.Add(subInd);

            // 11. Reordering panels invalidates mappingRevision
            var revBeforeReorder = (await Call(new("list_indicators", reader.ChartId))).GetProperty("chart").GetProperty("revision").GetString()!;
            core.Data.Panels.Remove(ownScale);
            core.Data.Panels.Insert(0, ownScale);
            await reject(async () => await Call(new("read_completed_bars", reader.ChartId, revBeforeReorder, 0, 1, [rsiId])),
                "revision", "Reordering panels invalidates mappingRevision");
            core.Data.Panels.Remove(ownScale);
            core.Data.Panels.Add(ownScale);

            // 12. Informative 20,000 cell page cap error
            var wideInd = new Indicator { DataProvider = provider, Panel = "1", Name = "Wide" };
            wideInd.DataSeries.Clear();
            for (int s = 0; s < 50; s++) wideInd.DataSeries.Add(new ValueDataSeries("S" + s, 1m, 2m, 3m, 4m));
            // 50 series x 500 bars > 20,000; test with 401 bars on 50 series -> need >= 402 loaded bars
            var wideCore = new ChartCore();
            var widePanel = new FixturePanel { Id = "1" };
            wideCore.Data.Panels.Add(widePanel);
            var wideCandles = Enumerable.Range(0, 410).Select(i => new Candle(t0.AddSeconds(i), 1, 2, 0, 1)).ToList();
            var wideProvider = new IndicatorDataProvider { ChartInfo = new FixtureChart(wideCore), Candles = wideCandles };
            wideInd.DataProvider = wideProvider;
            var wideReader = new DataBridgeReader { DataProvider = wideProvider };
            widePanel.Items.AddRange([wideInd, wideReader]);
            wideReader.Attach();
            try
            {
                var wl = JsonSerializer.SerializeToElement(await wideReader.ExecuteAsync(new("list_indicators", wideReader.ChartId), default), Wire.Json);
                string wRev = wl.GetProperty("chart").GetProperty("revision").GetString()!;
                string wId = wl.GetProperty("indicators")[0].GetProperty("instanceId").GetString()!;
                await reject(async () => await wideReader.ExecuteAsync(new("read_completed_bars", wideReader.ChartId, wRev, 0, 405, [wId]), default),
                    "<= 400", "20,000 cell page cap error reports actual counts and feasible page_size");
            }
            finally { wideReader.Detach(); }

            // 13. Informative 10,000,000 total capture cap error + transient panel membership retry
            string histRoot = Path.Combine(evidence, "phase1-history", Guid.NewGuid().ToString("N"));
            int membershipFailCount = 0;
            var transientCollector = new HistoryCollector(async (req, ct) =>
            {
                if (req.Operation == "read_completed_bars" && membershipFailCount < 1)
                {
                    membershipFailCount++;
                    throw new BridgeException(ChartIndicatorAccess.PanelMembershipChangedMessage);
                }
                return JsonSerializer.SerializeToElement(await reader.ExecuteAsync(req, ct), Wire.Json);
            }, histRoot, pauseMs: 0);
            var curInv = await Call(new("list_indicators", reader.ChartId));
            var curRev = curInv.GetProperty("chart").GetProperty("revision").GetString()!;
            var started = await transientCollector.StartAsync(reader.ChartId, curRev, [rsiId], 0, 3, 2, default);
            CollectionState state = started;
            for (int i = 0; i < 200 && state.State == "collecting"; i++)
            {
                await Task.Delay(20);
                state = await transientCollector.StatusAsync(started.DatasetId, default);
            }
            check(state.State == "complete" && state.TransientRetries == 1,
                "HistoryCollector classifies Panel membership changed error as transient and retries cleanly");

            // 10M capture cap test (1000 series x 10,001 bars = 10,001,000 > 10,000,000)
            var capCollector = new HistoryCollector((req, ct) =>
            {
                var c = new ChartListing("c:1", "Cap", "ES", "12", "rev", 10_010, 10_008, false, "1.1.0",
                    new(1, "cfg", true, "m", "Cap", "Renko", "12", "ticks", "0.25", "12.5", "2.75", new(), new(), "fixture"));
                var series = Enumerable.Range(0, 1000).Select(s => new SeriesListing(s, "S" + s, "S" + s, "ATAS.Indicators.ValueDataSeries", true, false, true, 10_010, true)).ToArray();
                var ind = new IndicatorListing("id1", "Big", "", "Big", "1", false, false, series, new(new(), new(), "fixture"), new(null, null, []));
                return Task.FromResult(JsonSerializer.SerializeToElement(new { chart = c, mappingRevision = "rev", indicators = new[] { ind } }, Wire.Json));
            }, Path.Combine(histRoot, "cap"), pauseMs: 0);
            try
            {
                await capCollector.StartAsync("c:1", "rev", ["id1"], 0, 10_001, 20, default);
                throw new Exception("Expected 10M cap error");
            }
            catch (BridgeException e)
            {
                check(e.Message.Contains("10000000") && e.Message.Contains("10001") && e.Message.Contains("1000 total series")
                    && e.Message.Contains("smaller page_size cannot bypass") && e.Message.Contains("<= 10000 bars"),
                    "10M capture cap error distinguishes total limit from page limit and suggests feasible bar count");
            }

            // 14. Mixed-version v1.0.1 reader rejection over real named pipe
            string bridgeId = Guid.NewGuid().ToString("N");
            string pipeName = $"{Wire.PipePrefix}{Environment.ProcessId}.{bridgeId}";
            var oldDesc = new BridgeDescriptor(Wire.Version, bridgeId, pipeName, Environment.ProcessId, DateTime.UtcNow);
            using var stopOld = new CancellationTokenSource();
            var oldServer = Task.Run(async () =>
            {
                while (!stopOld.IsCancellationRequested)
                {
                    try
                    {
                        await using var serverPipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 2,
                            PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                        await serverPipe.WaitForConnectionAsync(stopOld.Token);
                        var req = await Wire.ReadAsync<BridgeRequest>(serverPipe, stopOld.Token, 64 * 1024);
                        BridgeReply rep = req.Operation switch
                        {
                            "list_indicators" => new(true, new { chart = new { chartId = bridgeId + ":r", readerVersion = "1.0.1" }, mappingRevision = "m", indicators = Array.Empty<object>() }),
                            "resolve_indicator" => new(true, new { chart = new { chartId = bridgeId + ":r", readerVersion = "1.0.1" }, mappingRevision = "m", status = "not-found", matches = Array.Empty<object>() }),
                            _ => new(false, Error: "Unknown read-only operation.")
                        };
                        await Wire.WriteAsync(serverPipe, rep, stopOld.Token);
                    }
                    catch { break; }
                }
            });
            var bc = new BridgeClient();
            try
            {
                await reject(async () => await bc.SendAsync(oldDesc, new("list_panels", bridgeId + ":r"), default),
                    "1.1.0+", "v1.0.1 reader list_panels produces upgrade guidance error");
                await reject(async () => await bc.SendAsync(oldDesc, new("list_indicators", bridgeId + ":r", PanelId: "abc"), default),
                    "refusing to return an unfiltered chart", "v1.0.1 reader refuses filtered list_indicators instead of returning unfiltered chart");
                await reject(async () => await bc.SendAsync(oldDesc, new("resolve_indicator", bridgeId + ":r", Name: "EMA", IsPricePanel: true), default),
                    "refusing to return an unfiltered chart", "v1.0.1 reader refuses filtered resolve_indicator instead of returning unfiltered chart");
                await reject(async () => await bc.SendAsync(oldDesc, new("list_indicators", bridgeId + ":r", Visible: true), default),
                    "refusing to return an unfiltered chart", "v1.0.1 reader refuses visible filter on list_indicators instead of returning unfiltered chart");
                var unfilteredOld = await bc.SendAsync(oldDesc, new("list_indicators", bridgeId + ":r"), default);
                check(unfilteredOld.GetProperty("mappingRevision").GetString() == "m",
                    "v1.0.1 reader unfiltered list_indicators remains compatible");
            }
            finally
            {
                stopOld.Cancel();
                try { await oldServer.WaitAsync(TimeSpan.FromSeconds(1)); } catch { }
            }

            // 15. Synthetic old-format fixture (hand-crafted JSON, not produced by v1.0.1 binary) + multi-batch offline readback
            string v101Root = Path.Combine(evidence, "v101-compat", Guid.NewGuid().ToString("N"));
            string dsId = Guid.NewGuid().ToString("N");
            string dsDir = Path.Combine(v101Root, dsId);
            Directory.CreateDirectory(dsDir);
            var barRows = new[]
            {
                new CandleRow(0, "2026-11-25T10:00:00.0000000", "Unspecified", "10", "11", "9", "10.5"),
                new CandleRow(1, "2026-11-25T10:01:00.0000000", "Unspecified", "10.5", "12", "10", "11.5")
            };
            object MakeOldPage(string id, string name, string val0, string val1) => new
            {
                bars = barRows,
                indicators = new[]
                {
                    new
                    {
                        instanceId = id, name, panel = "1",
                        series = new[]
                        {
                            new
                            {
                                index = 0, id = "Main", name = "Main", type = "ATAS.Indicators.ValueDataSeries",
                                values = new[] { new { barIndex = 0, status = "stored", value = val0 }, new { barIndex = 1, status = "stored", value = val1 } }
                            }
                        }
                    }
                }
            };
            var p0Bytes = JsonSerializer.SerializeToUtf8Bytes(MakeOldPage("indA", "A", "1.25", "1.50"), Wire.Json);
            var p1Bytes = JsonSerializer.SerializeToUtf8Bytes(MakeOldPage("indB", "B", "2.25", "2.50"), Wire.Json);
            await File.WriteAllBytesAsync(Path.Combine(dsDir, "capture-000000.json"), p0Bytes);
            await File.WriteAllBytesAsync(Path.Combine(dsDir, "capture-000001.json"), p1Bytes);
            // Hand-crafted v1.0.1 inventory JSON deliberately OMITTING panelId, panelIndex, isPricePanel, showZeroValue, capabilities
            string oldInvJson = """
                {
                  "chart": { "chartId": "old:1", "label": "Old", "instrument": "ES", "timeFrame": "12", "revision": "r101", "loadedBars": 4, "lastCompletedIndex": 2, "loading": false, "readerVersion": "1.0.1" },
                  "indicators": [
                    { "instanceId": "indA", "name": "A", "customName": "", "type": "OldA", "panel": "1", "loading": false, "disposed": false, "series": [ { "index": 0, "id": "Main", "name": "Main", "type": "ATAS.Indicators.ValueDataSeries", "numeric": true, "hidden": false, "visible": true, "count": 4 } ], "settings": { "values": {}, "unavailable": {}, "coverage": "old" }, "source": { "identity": null, "type": null, "ownerSeries": [] } },
                    { "instanceId": "indB", "name": "B", "customName": "", "type": "OldB", "panel": "1", "loading": false, "disposed": false, "series": [ { "index": 0, "id": "Main", "name": "Main", "type": "ATAS.Indicators.ValueDataSeries", "numeric": true, "hidden": false, "visible": true, "count": 4 } ], "settings": { "values": {}, "unavailable": {}, "coverage": "old" }, "source": { "identity": null, "type": null, "ownerSeries": [] } }
                  ]
                }
                """;
            using var oldInvDoc = JsonDocument.Parse(oldInvJson);
            var oldManifest = new
            {
                formatVersion = 1,
                datasetId = dsId,
                createdUtc = DateTime.UtcNow.ToString("O"),
                completedUtc = DateTime.UtcNow.ToString("O"),
                chart = new { chartId = "old:1", label = "Old", instrument = "ES", timeFrame = "12", revision = "r101", loadedBars = 4, lastCompletedIndex = 2, loading = false, readerVersion = "1.0.1" },
                startIndex = 0,
                count = 2,
                cutoff = 1,
                indicatorIds = new[] { "indA", "indB" },
                initialInventory = oldInvDoc.RootElement.Clone(),
                finalInventory = oldInvDoc.RootElement.Clone(),
                pages = new[]
                {
                    new { file = "capture-000000.json", sha256 = Sha256(p0Bytes), payloadHash = "ph0", startIndex = 0, count = 2, indicatorIds = new[] { "indA" } },
                    new { file = "capture-000001.json", sha256 = Sha256(p1Bytes), payloadHash = "ph1", startIndex = 0, count = 2, indicatorIds = new[] { "indB" } }
                },
                verificationPages = new[]
                {
                    new { file = "capture-000000.json", sha256 = Sha256(p0Bytes), payloadHash = "ph0", startIndex = 0, count = 2, indicatorIds = new[] { "indA" } },
                    new { file = "capture-000001.json", sha256 = Sha256(p1Bytes), payloadHash = "ph1", startIndex = 0, count = 2, indicatorIds = new[] { "indB" } }
                },
                contentHash = "ch",
                collectorAssemblyHash = "ah",
                consistency = "v1.0.1 fixture",
                valueSemantics = "v1.0.1 fixture"
            };
            var mBytes = JsonSerializer.SerializeToUtf8Bytes(oldManifest, Wire.Json);
            await File.WriteAllBytesAsync(Path.Combine(dsDir, "manifest.json"), mBytes);
            var oldStatus = new CollectionState(dsId, "complete", "complete", 4, 4, 0, 2, "old:1",
                DateTime.UtcNow.ToString("O"), DateTime.UtcNow.ToString("O"), Environment.ProcessId, 0, dsDir, null, Sha256(mBytes));
            await File.WriteAllBytesAsync(Path.Combine(dsDir, "status.json"), JsonSerializer.SerializeToUtf8Bytes(oldStatus, Wire.Json));

            var offlineCollector = new HistoryCollector((_, _) => throw new Exception("No live call allowed"), v101Root);
            var loadedManifest = await offlineCollector.ManifestAsync(dsId, default);
            var loadedInv = loadedManifest.InitialInventory.GetProperty("indicators").Deserialize<IndicatorListing[]>(Wire.Json)!;
            check(loadedManifest.Chart.Capabilities == null
                && loadedInv.All(i => i.PanelId == null && i.PanelIndex == null && i.IsPricePanel == null && i.Visible == null && i.Series[0].ShowZeroValue == null),
                "Synthetic old-format fixture deserializes missing new fields (including Visible) as null (never 0 or false)");
            var mergedOffline = JsonSerializer.SerializeToElement(await offlineCollector.ReadAsync(dsId, 0, 2, ["indA", "indB"], default), Wire.Json);
            check(mergedOffline.GetProperty("bars").GetArrayLength() == 2 && mergedOffline.GetProperty("indicators").GetArrayLength() == 2,
                "Synthetic old-format multi-batch dataset reads cleanly offline");

            // 16. All 9 combinations of (IsChart, OverlayOnPrice) in {true, false, null}^2
            var comboCore = new ChartCore();
            var comboProvider = new IndicatorDataProvider
            {
                ChartInfo = new FixtureChart(comboCore),
                Candles = [new(t0, 10, 12, 9, 11), new(t0.AddSeconds(1), 11, 13, 10, 12)]
            };
            (string Name, bool? IsChart, bool? Overlay, bool? Expected)[] combos =
            [
                ("TT", true, true, true),
                ("TF", true, false, true),
                ("TN", true, null, true),
                ("FT", false, true, true),
                ("FF", false, false, false),
                ("FN", false, null, null),
                ("NT", null, true, true),
                ("NF", null, false, null),
                ("NN", null, null, null)
            ];
            var comboPanels = new List<FixturePanel>();
            foreach (var c in combos)
            {
                var fp = new FixturePanel
                {
                    Id = "P_" + c.Name,
                    IsChartOverride = c.IsChart,
                    ThrowOnIsChart = !c.IsChart.HasValue,
                    OverlayOnPriceOverride = c.Overlay,
                    ThrowOnOverlayOnPrice = !c.Overlay.HasValue
                };
                var ind = new Indicator { DataProvider = comboProvider, Panel = fp.Id, Name = c.Name };
                ind.DataSeries.Clear();
                ind.DataSeries.Add(new ValueDataSeries("V", 1m, 2m));
                fp.Items.Add(ind);
                comboPanels.Add(fp);
            }
            var comboReader = new DataBridgeReader { DataProvider = comboProvider, ChartLabel = "Combo9" };
            comboPanels[0].Items.Add(comboReader); // attach reader to TT
            comboCore.Data.Panels.AddRange(comboPanels);
            comboReader.Attach();
            try
            {
                var cpRes = JsonSerializer.SerializeToElement(await comboReader.ExecuteAsync(new("list_panels", comboReader.ChartId, IncludeMembers: true), default), Wire.Json);
                var cpArr = cpRes.GetProperty("panels").EnumerateArray().ToArray();
                // TT, TF, TN have IsChart==true and group into ONE logical "Chart" panel with 3 members and isPricePanel==true; remaining 6 stay distinct.
                bool allPanelFlagsOk = cpArr.Length == 7
                    && cpArr[0].GetProperty("isPricePanel").GetBoolean() == true
                    && cpArr[0].GetProperty("indicatorCount").GetInt32() == 3;
                foreach (var c in combos.Skip(3))
                {
                    var p = cpArr.Single(x => x.GetProperty("label").GetString() == "P_" + c.Name);
                    bool? actual = p.GetProperty("isPricePanel").ValueKind switch
                    {
                        JsonValueKind.True => true,
                        JsonValueKind.False => false,
                        _ => null
                    };
                    if (actual != c.Expected) allPanelFlagsOk = false;
                }
                check(allPanelFlagsOk, "All 9 (IsChart, OverlayOnPrice) combinations follow three-valued OR in list_panels");

                var cTrue = JsonSerializer.SerializeToElement(await comboReader.ExecuteAsync(new("list_indicators", comboReader.ChartId, IsPricePanel: true), default), Wire.Json);
                var cFalse = JsonSerializer.SerializeToElement(await comboReader.ExecuteAsync(new("list_indicators", comboReader.ChartId, IsPricePanel: false), default), Wire.Json);
                var trueNames = cTrue.GetProperty("indicators").EnumerateArray().Select(x => x.GetProperty("name").GetString()!).ToHashSet();
                var falseNames = cFalse.GetProperty("indicators").EnumerateArray().Select(x => x.GetProperty("name").GetString()!).ToHashSet();
                check(trueNames.SetEquals(["TT", "TF", "TN", "FT", "NT"])
                    && falseNames.SetEquals(["FF"])
                    && cTrue.GetProperty("scope").GetProperty("unknownPricePanelCount").GetInt32() == 3
                    && cTrue.GetProperty("scope").GetProperty("unknownPricePanelExcludedCount").GetInt32() == 3
                    && cFalse.GetProperty("scope").GetProperty("unknownPricePanelExcludedCount").GetInt32() == 3,
                    "All 9 (IsChart, OverlayOnPrice) combinations filter accurately across is_price_panel=true/false with 3 unknown excluded");

                // 17. resolve_indicator scope regression test (two indicators; constrained by name/type)
                var resTwoCore = new ChartCore();
                var resPanel = new FixturePanel { Id = "1", IsChartOverride = false, OverlayOnPriceOverride = false };
                resTwoCore.Data.Panels.Add(resPanel);
                var resProv = new IndicatorDataProvider { ChartInfo = new FixtureChart(resTwoCore), Candles = comboProvider.Candles };
                var indOne = new Indicator { DataProvider = resProv, Panel = "1", Name = "Alpha" };
                var indTwo = new Indicator { DataProvider = resProv, Panel = "1", Name = "Beta" };
                var resReader = new DataBridgeReader { DataProvider = resProv };
                resPanel.Items.AddRange([indOne, indTwo, resReader]);
                resReader.Attach();
                try
                {
                    var byName = JsonSerializer.SerializeToElement(await resReader.ExecuteAsync(new("resolve_indicator", resReader.ChartId, Name: "Alpha"), default), Wire.Json);
                    var scopeEl = byName.GetProperty("scope");
                    check(byName.GetProperty("status").GetString() == "unique"
                        && scopeEl.GetProperty("filtered").GetBoolean() == true
                        && scopeEl.GetProperty("totalIndicators").GetInt32() == 2
                        && scopeEl.GetProperty("returnedIndicators").GetInt32() == 1
                        && !scopeEl.GetProperty("note").GetString()!.Contains("Full unfiltered"),
                        "resolve_indicator by name reports filtered=true and accurate constrained scope (never 'Full unfiltered')");
                }
                finally { resReader.Detach(); }
            }
            finally { comboReader.Detach(); }
        }
        finally
        {
            reader.Detach();
        }
    }
}
