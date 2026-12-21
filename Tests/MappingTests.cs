using System.Text.Json;
using ATAS.Indicators;
using ATAS.Indicators.Technical;
using Advanced_Time_And_Sales.Indicators.other;
using DataBridge.Atas.Bridge;
using DataBridge.Atas.Reader;
using OFT.Platform.ViewModels.Charting;

public static class MappingTests
{
    public static async Task Run(Action<bool, string> check, Func<Func<Task>, string, string, Task> reject)
    {
        var core = new ChartCore(); var panel = new FixturePanel(); core.Data.Panels.Add(panel);
        var provider = new IndicatorDataProvider
        {
            ChartInfo = new FixtureChart(core),
            Candles = [new(new DateTime(2026, 11, 25), 1, 2, 0, 1), new(new DateTime(2026, 11, 25), 1, 2, 0, 1)]
        };
        SampleOscillator Make(string location, string? customName = null)
        {
            var osc = new SampleOscillator { DataProvider = provider, Panel = location, Name = "Sample Osc", CustomName = customName };
            osc.DataSeries.Clear(); osc.DataSeries.Add(new ValueDataSeries("Main", 2.3734m, 9m));
            return osc;
        }
        var a = Make("5", "Primary Osc"); var b = Make("6");
        b.SourceDataSeries = a.DataSeries[0];
        var reader = new DataBridgeReader { DataProvider = provider };
        panel.Items.AddRange([a, b, reader]); reader.Attach();
        async Task<JsonElement> Call(BridgeRequest r) => JsonSerializer.SerializeToElement(await reader.ExecuteAsync(r, default), Wire.Json);
        string Revision(JsonElement x) => x.GetProperty("chart").GetProperty("revision").GetString()!;
        string Identity(JsonElement x) => x.GetProperty("matches")[0].GetProperty("instanceId").GetString()!;
        BridgeRequest resolve = new("resolve_indicator", reader.ChartId, Name: "Sample Osc", SeriesId: "Main");
        try
        {
            var ambiguous = await Call(resolve);
            check(ambiguous.GetProperty("status").GetString() == "ambiguous" && ambiguous.GetProperty("matches").GetArrayLength() == 2, "Duplicate name matches return ambiguity, never first match");
            var byCustom = await Call(resolve with { Name = "primary osc" });
            check(byCustom.GetProperty("status").GetString() == "unique", "Case-insensitive custom name resolves unique instance");
            var unique = await Call(resolve with { Panel = "5" });
            string originalId = Identity(unique);
            check(unique.GetProperty("status").GetString() == "unique", "Panel-qualified mapping resolves unique existing instance");
            var settings = unique.GetProperty("matches")[0].GetProperty("settings");
            check(settings.GetProperty("values").GetProperty("SlowPeriod").GetString() == "50", "Live period settings included in discovery");
            check(settings.GetProperty("unavailable").GetProperty("ApiSecret").GetString() == "redacted", "Sensitive getter is not invoked or exposed");
            check(settings.GetProperty("unavailable").GetProperty("Broken").GetString() == "getter-failed" && settings.GetProperty("unavailable").GetProperty("Nested").GetString() == "non-scalar-setting", "Unsupported and failed settings explicit");
            var typed = await Call(resolve with { Name = null, TypeName = "SampleOscillator", Settings = new() { ["SlowPeriod"] = "50" } });
            check(typed.GetProperty("matches").GetArrayLength() == 2, "Generic type/settings resolver returns all matches");
            var missingSetting = await Call(resolve with { Settings = new() { ["Broken"] = "1" } });
            check(missingSetting.GetProperty("status").GetString() == "not-found", "Unknown setting cannot satisfy mapping predicate");
            check(Revision(unique) == Revision(await Call(resolve)), "Unchanged mapping keeps revision stable");
            var source = ambiguous.GetProperty("matches").EnumerateArray().Single(i => i.GetProperty("panel").GetString() == "6").GetProperty("source");
            check(source.GetProperty("ownerSeries")[0].GetString() == originalId + ":0", "Source reference linked to chart-owned series when available");
            BridgeRequest read = new("read_completed_bars", reader.ChartId, Revision(unique), 0, 1, [originalId]);
            await Call(read);
            ((ValueDataSeries)a.DataSeries[0]).ExtraCount = 1;
            check(Revision(unique) == Revision(await Call(resolve)), "Growing series count does not invalidate mapping");
            a.SlowPeriod = 25;
            await reject(async () => await Call(read), "revision", "Silent period change invalidates cached read revision");
            var changed = await Call(resolve with { TypeName = "SampleOscillator", Settings = new() { ["SlowPeriod"] = "25" }, Panel = "5" });
            check(Identity(changed) == originalId && (await Call(resolve with { Name = null, TypeName = "SampleOscillator", Settings = new() { ["SlowPeriod"] = "50" } })).GetProperty("matches").GetArrayLength() == 1, "Same instance changes settings and retains identity");
            a.SlowPeriod = 50;
            a.Notify("SlowPeriod");
            await reject(async () => await Call(read), "revision", "Change-and-restore event still invalidates old mapping");
            unique = await Call(resolve with { Panel = "5" }); read = read with { ExpectedRevision = Revision(unique) };
            var c = Make("7"); panel.Items.Add(c);
            await reject(async () => await Call(read), "revision", "New indicator invalidates old registry revision");
            check((await Call(resolve)).GetProperty("matches").GetArrayLength() == 3, "New indicator automatically appears without restart");
            panel.Items.Remove(c);
            check((await Call(resolve)).GetProperty("matches").GetArrayLength() == 2, "Removed indicator disappears from mapping");
            panel.Items.Remove(a); a = Make("5"); panel.Items.Add(a);
            unique = await Call(resolve with { Panel = "5" });
            check(Identity(unique) != originalId, "Replacement with identical settings gets new instance identity");
            await reject(async () => await Call(read with { ExpectedRevision = Revision(unique) }), "removed or replaced", "Retired ID cannot read replacement instance");
            read = read with { ExpectedRevision = Revision(unique), IndicatorIds = [Identity(unique)] };
            panel.Items.Reverse();
            check(Revision(unique) == Revision(await Call(resolve)), "Inventory order changes do not remap stable identities");
            a.Panel = "8";
            await reject(async () => await Call(read), "revision", "Panel move invalidates stale mapping");
            unique = await Call(resolve with { Panel = "8" }); read = read with { ExpectedRevision = Revision(unique) };
            a.SourceDataSeries = new object();
            await reject(async () => await Call(read), "revision", "Source replacement invalidates stale mapping");
            unique = await Call(resolve with { Panel = "8" }); read = read with { ExpectedRevision = Revision(unique) };
            a.DataSeries[0] = new ValueDataSeries("Main", 2.3734m, 9m);
            await reject(async () => await Call(read), "revision", "Series replacement with same name invalidates mapping");
            unique = await Call(resolve with { Panel = "8" }); read = read with { ExpectedRevision = Revision(unique) };
            int reads = 0;
            ((ValueDataSeries)a.DataSeries[0]).OnRead = (_, value) => { if (++reads == 1) a.SlowPeriod = 20; return value; };
            await reject(async () => await Call(read), "mapping changed", "Setting change during numeric read detected even with equal values");
        }
        finally { reader.Detach(); }
    }
}
