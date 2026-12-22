using System.Text.Json;
using ATAS.Indicators;
using Advanced_Time_And_Sales.Indicators.other;
using DataBridge.Atas.Bridge;
using DataBridge.Atas.Reader;
using OFT.Platform.ViewModels.Charting;

string root = Path.GetFullPath(args[0]);
string evidence = Environment.GetEnvironmentVariable("DATABRIDGE_TEST_EVIDENCE") ?? Path.Combine(root, "evidence");
Directory.CreateDirectory(evidence);
Environment.SetEnvironmentVariable("DATABRIDGE_ATAS_BRIDGE_REGISTRY", Path.Combine(evidence, "fixture-registry", Guid.NewGuid().ToString("N")));
var results = new List<object>();
void Check(bool condition, string name)
{
    if (!condition) throw new Exception("FAIL: " + name);
    results.Add(new { name, passed = true });
    Console.WriteLine("PASS " + name);
}
async Task Reject(Func<Task> action, string contains, string name)
{
    try { await action(); throw new Exception("No rejection: " + name); }
    catch (BridgeException e) { Check(e.Message.Contains(contains, StringComparison.OrdinalIgnoreCase), name); }
}
JsonElement Json(object value) => JsonSerializer.SerializeToElement(value, Wire.Json);
var sameTime = new DateTime(2026, 11, 25, 12, 0, 0, DateTimeKind.Unspecified);
var core = new ChartCore();
var panel = new FixturePanel();
core.Data.Panels.Add(panel);
var provider = new IndicatorDataProvider
{
    ChartInfo = new FixtureChart(core),
    Candles = [new(sameTime, 10, 12, 9, 11), new(sameTime, 11, 13, 10, 12),
        new(sameTime.AddSeconds(1), 12, 14, 11, 13), new(sameTime.AddSeconds(2), 13, 15, 12, 14)]
};
var series = new ValueDataSeries("RSI", 0m, 71.444858105774628672998112857m, 42m, 999m);
var first = new Indicator { DataProvider = provider, Panel = "1" };
first.DataSeries.Clear(); first.DataSeries.Add(series); first.DataSeries.Add(new ValueDataSeries("Empty")); first.DataSeries.Add(new UnsupportedSeries());
var second = new Indicator { DataProvider = provider, Panel = "2" };
second.DataSeries.Clear(); second.DataSeries.Add(new ValueDataSeries("RSI", 25m, 35m, 45m, 999m));
var reader = new DataBridgeReader { DataProvider = provider, ChartLabel = "Fixture A" };
panel.Items.AddRange([first, second, reader]);
reader.Attach();
async Task<JsonElement> Read(BridgeRequest req) => Json(await reader.ExecuteAsync(req, default));
var list = await Read(new("list_indicators"));
var items = list.GetProperty("indicators").EnumerateArray().ToArray();
Check(items.Length == 2, "Existing instances across panels; reader excluded");
Check(list.GetProperty("chart").GetProperty("readerVersion").GetString() == "1.1.0", "DataBridgeReader reports version 1.1.0");
string[] ids = items.Select(x => x.GetProperty("instanceId").GetString()!).ToArray();
Check(ids[0] != ids[1], "Same-name indicators have distinct identity");
string revision = list.GetProperty("chart").GetProperty("revision").GetString()!;
BridgeRequest request = new("read_completed_bars", reader.ChartId, revision, 0, 3, ids);
var data = await Read(request);
var bars = data.GetProperty("bars").EnumerateArray().ToArray();
Check(bars.Length == 3 && bars[0].GetProperty("time").GetString() == bars[1].GetProperty("time").GetString() && bars[0].GetProperty("index").GetInt32() != bars[1].GetProperty("index").GetInt32(), "Same-time cascade bars retained by index");
var values = data.GetProperty("indicators")[0].GetProperty("series");
Check(values[0].GetProperty("values")[0].GetProperty("value").GetString() == "0", "Stored zero retained");
Check(values[0].GetProperty("values")[1].GetProperty("value").GetString() == "71.444858105774628672998112857", "Full decimal precision retained");
Check(values[1].GetProperty("values")[0].GetProperty("status").GetString() == "out-of-range" && values[1].GetProperty("values")[0].GetProperty("value").ValueKind == JsonValueKind.Null, "Missing value distinct from zero");
Check(values[2].GetProperty("values")[0].GetProperty("status").GetString() == "unsupported-series-type", "Unsupported type reported explicitly");
var timeRequest = request with { Operation = "read_completed_bars_by_time", FromTime = "2026-11-25T12:00:00", ToTime = "2026-11-25T12:00:00", Count = 1 };
var timeFirst = await Read(timeRequest);
Check(timeFirst.GetProperty("bars")[0].GetProperty("index").GetInt32() == 0 && timeFirst.GetProperty("nextIndex").GetInt32() == 1, "Exact timestamp first duplicate with continuation");
var timeSecond = await Read(timeRequest with { StartIndex = 1 });
Check(timeSecond.GetProperty("bars")[0].GetProperty("index").GetInt32() == 1, "Timestamp pagination retains second cascade bar");
var timeEnd = await Read(timeRequest with { StartIndex = 2 });
Check(timeEnd.GetProperty("count").GetInt32() == 0 && timeEnd.GetProperty("nextIndex").ValueKind == JsonValueKind.Null, "No-match final time page is explicit and empty");
var timeRange = await Read(timeRequest with { ToTime = "2026-11-25T12:00:01", Count = 3 });
Check(timeRange.GetProperty("bars").GetArrayLength() == 3 &&
    timeRange.GetProperty("indicators").GetRawText() == data.GetProperty("indicators").GetRawText(), "Inclusive time boundaries yield identical values to index request");
var formingTime = await Read(timeRequest with { FromTime = "2026-11-25T12:00:02", ToTime = "2026-11-25T12:00:02" });
Check(formingTime.GetProperty("count").GetInt32() == 0, "Time request excludes matching forming bar");
await Reject(async () => await Read(timeRequest with { FromTime = "2026-11-25T12:00:00Z" }), "without Z", "UTC suffix refused instead of guessed conversion");
await Reject(async () => await Read(timeRequest with { ToTime = "2026-11-25T12:00:00+01:00" }), "without Z", "Offset timestamp refused instead of guessed conversion");
await Reject(async () => await Read(timeRequest with { FromTime = "2026-11-25T12:00:01" }), "from_time", "Reversed time interval refused");
await Reject(async () => await Read(timeRequest with { Count = 501 }), "page_size", "Oversized time page refused");
await Reject(async () => await Read(timeRequest with { StartIndex = int.MaxValue }), "cursor", "Invalid time cursor refused");
Check(TimeSelection.Parse("2026-11-25T12:00:00.1234567").Ticks % TimeSpan.TicksPerSecond == 1234567, "Timestamp precision preserved to 100 ns");
DateTime[] unordered = [sameTime, sameTime.AddSeconds(5), sameTime, sameTime.AddSeconds(-2)];
var unorderedPage = TimeSelection.Select(i => unordered[i], 4, 0, 10, sameTime, sameTime, () => { });
Check(unorderedPage.Indices.SequenceEqual(new[] { 0, 2 }), "Nonmonotonic timestamps do not hide later matches");
await Reject(() => { TimeSelection.CheckMatches(i => i == 1 ? sameTime : unordered[i], 0, unorderedPage, sameTime, sameTime, () => { }); return Task.CompletedTask; }, "changed", "New matching candle detected during selection verification");
int scanCursor = 0; var sparseMatches = new List<int>(); bool sawEmptyContinuation = false;
while (scanCursor < 10002)
{
    var page = TimeSelection.Select(i => i == 10001 ? sameTime : sameTime.AddDays(-1), 10002, scanCursor, 10, sameTime, sameTime, () => { });
    if (page.Indices.Length == 0 && page.ScanEndExclusive < 10002) sawEmptyContinuation = true;
    sparseMatches.AddRange(page.Indices); scanCursor = page.ScanEndExclusive;
}
Check(sawEmptyContinuation && sparseMatches.SequenceEqual(new[] { 10001 }), "Bounded scan resumes after empty pages without dropping distant match");
await Reject(async () => await Read(request with { StartIndex = 3, Count = 1 }), "forming", "Forming bar refused");
await Reject(async () => await Read(request with { StartIndex = -1 }), "start_index", "Negative index refused");
await Reject(async () => await Read(request with { Count = 501 }), "count", "Oversized range refused");
await Reject(async () => await Read(request with { StartIndex = int.MaxValue }), "outside", "Index overflow cannot bypass bounds");
await Reject(async () => await Read(request with { ExpectedRevision = "old" }), "revision", "Stale revision refused");
await Reject(async () => await Read(request with { IndicatorIds = [ids[0], ids[0]] }), "Duplicate", "Duplicate selection refused");
first.IsLoading = true;
await Reject(async () => await Read(request), "loading", "Loading indicator refused");
first.IsLoading = false;
int reads = 0;
series.OnRead = (_, value) => ++reads > 3 ? value + 1m : value;
await Reject(async () => await Read(request), "changed between", "Concurrent value change detected");
series.OnRead = null;
reader.Recalculate();
await Reject(async () => await Read(request), "revision", "Reader recalculation invalidates revision");
list = await Read(new("list_indicators"));
request = request with { ExpectedRevision = list.GetProperty("chart").GetProperty("revision").GetString() };
panel.Items.Remove(second);
await Reject(async () => await Read(request), "removed or replaced", "Removed instance refused");
panel.Items.Add(second);
list = await Read(new("list_indicators"));
request = request with { ExpectedRevision = list.GetProperty("chart").GetProperty("revision").GetString() };
await Reject(async () => { using var s = new MemoryStream(new byte[] { 255, 255, 255, 127 }); await Wire.ReadAsync<BridgeRequest>(s, default); }, "length", "Oversized IPC frame refused before allocation");

await MappingTests.Run(Check, Reject);
await Phase1Tests.Run(Check, Reject, evidence);
await Phase2Tests.Run(Check, Reject);
await ChartMetadataTests.Run(Check, Reject);
await BridgeTimeoutTests.Run(Check);
await HistoryTests.Run(Check, Reject, evidence);
await CutoffTests.Run(Check, evidence);

var client = new BridgeClient();
for (int i = 0; i < 50 && client.Discover().Length == 0; i++) await Task.Delay(100);
Check(client.Discover().Length == 1, "Bridge advertisement discovered");

var coreB = new ChartCore();
var panelB = new FixturePanel();
coreB.Data.Panels.Add(panelB);
var providerB = new IndicatorDataProvider { ChartInfo = new FixtureChart(coreB), Candles = provider.Candles };
var readerB = new DataBridgeReader { DataProvider = providerB, ChartLabel = "Fixture B" };
panelB.Items.Add(readerB);
readerB.Attach();
var multiRaw = await client.ListChartsAsync(default);
var multiple = Json(multiRaw);
Check(multiple.GetProperty("charts").GetArrayLength() == 2 && readerB.ChartId != reader.ChartId, "Two charts share one broker and retain separate IDs");
var listB = Json(await readerB.ExecuteAsync(new("list_indicators", readerB.ChartId), default));
await Reject(async () => await readerB.ExecuteAsync(request with { ChartId = readerB.ChartId,
    ExpectedRevision = listB.GetProperty("chart").GetProperty("revision").GetString() }, default), "removed or replaced", "Indicator IDs cannot cross charts");
readerB.Detach();

await SharedHostTests.Run(root, evidence, reader.ChartId, request.ExpectedRevision!, ids, Check);
await ProxyAndInitTests.Run(root, evidence, reader.ChartId, request.ExpectedRevision!, ids, Check);

reader.Detach();
var closed = Json(await client.ListChartsAsync(default));
Check(closed.GetProperty("charts").GetArrayLength() == 0, "Reader removal unregisters chart");

await File.WriteAllTextAsync(Path.Combine(evidence, "tests.json"), JsonSerializer.Serialize(new
{
    utc = DateTime.UtcNow,
    scope = "Simulated ATAS contracts using production DataBridgeReader source plus compiled DataBridge.Host.exe, DataBridge.McpProxy.exe and named pipes. Not a live ATAS/UI test.",
    results
}, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine($"{results.Count} checks passed.");
