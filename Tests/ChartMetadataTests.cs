using System.Text.Json;
using ATAS.Indicators;
using Advanced_Time_And_Sales.Indicators.other;
using DataBridge.Atas.Bridge;
using DataBridge.Atas.Reader;
using OFT.Platform.ViewModels.Charting;

internal static class ChartMetadataTests
{
    public static async Task Run(Action<bool, string> check, Func<Func<Task>, string, string, Task> reject)
    {
        var core = new ChartCore(); var chart = new FixtureChart(core); var info = new InstrumentInfo("ES");
        ChartMetadata Get() => ChartMetadataCapture.Capture(chart, info, () => { });
        var original = Get();
        check(original.EssentialFieldsAvailable && original.ChartType == "Renko" && original.NominalSize == "12" && original.SizeUnit == "ticks (ATAS nominal setting)", "Metadata records explicit chart type, nominal size and units");
        check(original.TickSize == "0.25" && original.TickValue == "12.5" && original.RenkoBodyPriceSpan == "2.75", "Nominal Renko setting is distinguished from derived 11-tick body span");
        check(original.PlatformModuleId == core.ParentViewModel.Id.ToString() && original.Title == "ES 12REN", "Platform module identity and title captured for chart correlation");
        check(original.Configuration["Instrument.Expiration"] == "202612" && original.Configuration["Instrument.Continuous"] == "true", "Contract expiry and continuous identity recorded");
        check(original.Unavailable.ContainsKey("PeriodParameters.SecretToken") && !original.Configuration.Keys.Any(k => k.Contains("ConnectorSettings")), "Sensitive config getters and connection credentials are not read");
        core.ParentViewModel.DisplayTitle = "Renamed";
        core.Parameters.TimeFrame.PeriodParameters.IsFavorite = true;
        check(Get().ConfigurationHash == original.ConfigurationHash, "Title/favorite changes do not invalidate calculation configuration");
        var mutations = new (string, Action)[]
        {
            ("chart type", () => core.Parameters.TimeFrame.Period = "Range"),
            ("period", () => core.Parameters.TimeFrame.PeriodParameters.Period = 20),
            ("history request", () => core.Parameters.TimeFrame.CustomDaysCount++),
            ("tick size", () => info.TickSize = 0.5m),
            ("tick cost", () => core.Data.Instrument.TickCost = 25),
            ("continuous flag", () => core.Data.IsContinuous = false),
            ("contract expiry", () => core.Data.Instrument.Expiration = "202703"),
            ("timezone", () => info.TimeZoneOffset = TimeSpan.FromHours(1)),
            ("session hours", () => core.Data.TradingSession.WorkingTimes[0].Start = TimeSpan.FromHours(18)),
            ("feed identity", () => core.Data.Instrument.MarketDataSource.Connector.Id = Guid.NewGuid()),
            ("replay state", () => core.Parameters.IsReplayActive = true)
        };
        foreach (var (name, mutate) in mutations)
        { string before = Get().ConfigurationHash; mutate(); check(Get().ConfigurationHash != before, "Configuration fingerprint changes with " + name); }
        var absent = ChartMetadataCapture.Capture(new object(), null, () => { });
        check(!absent.EssentialFieldsAvailable && absent.Unavailable.Count > 0, "Unavailable metadata is explicit, not invented");
        var panel = new FixturePanel(); core.Data.Panels.Add(panel);
        var provider = new IndicatorDataProvider { ChartInfo = chart, Candles = [new(new(2026, 11, 25), 1, 2, 0, 1), new(new(2026, 11, 25), 1, 2, 0, 1)] };
        var target = new Indicator { DataProvider = provider }; target.DataSeries.Clear(); target.DataSeries.Add(new ValueDataSeries("Main", 1, 2));
        var reader = new DataBridgeReader { DataProvider = provider, InstrumentInfo = info };
        panel.Items.AddRange([target, reader]); reader.Attach();
        async Task<JsonElement> Read(BridgeRequest r) => JsonSerializer.SerializeToElement(await reader.ExecuteAsync(r, default), Wire.Json);
        var list = await Read(new("list_indicators", reader.ChartId));
        string revision = list.GetProperty("chart").GetProperty("revision").GetString()!;
        string id = list.GetProperty("indicators")[0].GetProperty("instanceId").GetString()!;
        core.Parameters.TimeFrame.PeriodParameters.Period++;
        await reject(async () => await Read(new("read_completed_bars", reader.ChartId, revision, 0, 1, [id])), "revision", "Construction setting edit rejects stale read without relying on recalculation notification");
        reader.Detach();
    }
}
