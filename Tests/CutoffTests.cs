using System.Text.Json;
using ATAS.Indicators;
using Advanced_Time_And_Sales.Indicators.other;
using DataBridge.Atas.Bridge;
using DataBridge.Atas.History;
using DataBridge.Atas.Reader;
using OFT.Platform.ViewModels.Charting;

internal static class CutoffTests
{
    public static async Task Run(Action<bool, string> check, string evidence)
    {
        foreach (string mode in new[] { "append", "settings", "reload", "inventory", "repaint" })
        {
            var core = new ChartCore(); var panel = new FixturePanel(); core.Data.Panels.Add(panel);
            var provider = new IndicatorDataProvider
            {
                ChartInfo = new FixtureChart(core),
                Candles = Enumerable.Range(0, 6).Select(i => new Candle(new DateTime(2026, 11, 27).AddSeconds(i), 10, 12, 9, 11)).ToList()
            };
            var indicator = new Indicator { DataProvider = provider };
            var series = new ValueDataSeries("RSI", 10, 20, 30, 40, 50, 60);
            indicator.DataSeries.Clear(); indicator.DataSeries.Add(series);
            var reader = new DataBridgeReader { DataProvider = provider };
            panel.Items.AddRange([indicator, reader]); reader.Attach();
            int successfulPages = 0; decimal offset = 0; var appended = new HashSet<int>();
            async Task<JsonElement> Send(BridgeRequest r, CancellationToken ct)
            {
                // Repaint without a generation event between full passes must fail content comparison.
                if (mode == "repaint" && successfulPages >= 3) offset = 1;
                var result = JsonSerializer.SerializeToElement(await reader.ExecuteAsync(r, ct), Wire.Json);
                if (r.Operation == "read_completed_bars") successfulPages++;
                return result;
            }
            try
            {
                var inv = await Send(new("list_indicators", reader.ChartId), default);
                var chart = inv.GetProperty("chart").Deserialize<ChartListing>(Wire.Json)!;
                string id = inv.GetProperty("indicators")[0].GetProperty("instanceId").GetString()!;
                series.OnRead = (index, value) =>
                {
                    if (mode != "repaint" && index % 2 == 0 && appended.Add(index))
                    {
                        provider.Candles.Add(new(new DateTime(2026, 11, 27).AddMinutes(provider.Candles.Count), 10, 12, 9, 11));
                        series.ExtraCount++;
                        if (mode == "settings") indicator.Period++;
                        if (mode == "reload") reader.Recalculate();
                        if (mode == "inventory") panel.Items.Add(new Indicator { DataProvider = provider });
                    }
                    return value + offset;
                };
                var root = Path.Combine(evidence, "cutoff-fixtures", mode, Guid.NewGuid().ToString("N"));
                var collector = new HistoryCollector(Send, root, pauseMs: 0);
                var start = await collector.StartAsync(reader.ChartId, chart.Revision, [id], 0, null, 2, default);
                CollectionState state = start;
                for (int i = 0; i < 1500 && state.State == "collecting"; i++)
                {
                    await Task.Delay(10); state = await collector.StatusAsync(start.DatasetId, default);
                }
                if (mode == "append")
                {
                    check(state.State == "complete" && state.Count == 5 && state.CompletedRequests == 6 && state.TransientRetries == 3,
                        "Actual reader tolerates three in-page appends via retries without extending the frozen capture");
                    var manifest = await collector.ManifestAsync(state.DatasetId, default);
                    check(manifest.Cutoff == 4 && manifest.Count == 5 && provider.Candles.Count == 9,
                        "Manifest cutoff remains original last-completed index despite chart growth");
                    check(manifest.Pages.Zip(manifest.VerificationPages).All(p => p.First.PayloadHash == p.Second.PayloadHash),
                        "Both complete passes match the same frozen range after appends");
                    var after = await Send(new("list_indicators", reader.ChartId), default);
                    check(after.GetProperty("chart").GetProperty("revision").GetString() == chart.Revision,
                        "Production reader revision stays stable across candle and series-count growth");
                }
                else
                {
                    check(state.State == "failed" && !File.Exists(Path.Combine(state.Directory, "manifest.json")),
                        "Cutoff capture still rejects " + mode + " inside/between page reads");
                    check(mode == "repaint" ? state.Error!.Contains("between full passes") : state.TransientRetries == 1 && state.Error!.Contains("revision"),
                        "Cutoff " + mode + " rejection preserves original revision and two-pass content checks");
                }
            }
            finally { reader.Detach(); }
        }
    }
}
