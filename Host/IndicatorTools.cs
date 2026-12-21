using System.ComponentModel;
using System.Text.Json;
using DataBridge.Atas.Bridge;
using DataBridge.Atas.History;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace DataBridge.Atas.Host;

[McpServerToolType]
public sealed class IndicatorTools(BridgeClient bridge, HistoryCollector history)
{
    [McpServerTool(Name = "list_charts", ReadOnly = true, Destructive = false, OpenWorld = false)]
    [Description("List live ATAS Classic or ATAS X charts with DataBridge Reader attached. Returns chart metadata including type, nominal size, units, instrument/contract/tick details, construction/history/session/timezone/feed identity, configuration hash, missing-field coverage and raw history endpoints. Chart ID and optional platform module ID are separate identities.")]
    public async Task<string> ListCharts(CancellationToken cancellationToken)
        => JsonSerializer.Serialize(await bridge.ListChartsAsync(cancellationToken), Wire.Json);

    [McpServerTool(Name = "list_indicators", ReadOnly = true, Destructive = false, OpenWorld = false)]
    [Description("Reconcile all current chart indicators across panels on an ATAS Classic or ATAS X chart. Returns live scalar UI/period settings, source identity, series metadata, mappingRevision and unique instance IDs. Add/remove/replace/move/settings changes are discovered before every request. Use returned chart.revision for reads (not the basic revision from list_charts). Settings coverage limits are explicit. Does not create indicators.")]
    public Task<string> ListIndicators(string chart_id, CancellationToken cancellationToken)
        => Execute(new("list_indicators", chart_id), cancellationToken);

    [McpServerTool(Name = "resolve_indicator", ReadOnly = true, Destructive = false, OpenWorld = false)]
    [Description("Resolve existing chart indicators from LIVE settings, refreshed on every request. Filter by exact full/short type_name, display/custom name, panel, series_id and settings (property names to invariant string values, e.g. type_name:'RSI' with settings:{Period:'14'}). Returns unique/ambiguous/not-found and candidate instance IDs with current settings/source identity. Never choose the first ambiguous match. Use returned chart.revision with value-read methods; adding/removing/replacing/reconfiguring indicators invalidates stale revisions. Unknown/non-scalar settings are explicit, not guessed. Does not create indicators.")]
    public Task<string> ResolveIndicator(string chart_id, CancellationToken cancellationToken,
        string? type_name = null, string? name = null, Dictionary<string, string>? settings = null,
        string? panel = null, string? series_id = null)
        => Execute(new("resolve_indicator", chart_id, TypeName: type_name, Name: name, Settings: settings,
            Panel: panel, SeriesId: series_id), cancellationToken);

    [McpServerTool(Name = "read_completed_bars", ReadOnly = true, Destructive = false, OpenWorld = false)]
    [Description("Read currently stored numeric indicator values at exact completed bar indices (completed bars only; forming bar is excluded). Includes candle identifiers/OHLC for alignment and retains same-time bars. Decimal values are exact strings; zero is not proof of initialization. Historical values may have been recalculated/repainted. Two equal reads are observational, not an atomic calculation snapshot. Max 500 bars and 20000 series cells; paginate using index, never timestamp. Get expected_revision and indicator_ids from list_indicators or resolve_indicator.")]
    public Task<string> ReadCompletedBars(string chart_id, string expected_revision, int start_index,
        int count, string[] indicator_ids, CancellationToken cancellationToken)
        => Execute(new("read_completed_bars", chart_id, expected_revision, start_index, count, indicator_ids), cancellationToken);

    [McpServerTool(Name = "read_completed_bars_by_time", ReadOnly = true, Destructive = false, OpenWorld = false)]
    [Description("Read existing numeric indicator values on completed bars whose recorded candle timestamp is within inclusive from_time/to_time. Equal endpoints select every exact-time match. Use ISO yyyy-MM-ddTHH:mm:ss[.fffffff] without timezone suffix, in the raw candle clock returned by this service; no assumed UTC or chart-display offset. Filters recorded candle time, not completion time or the bar containing an instant. Preserve all same-time bars. page_size is max matching bars (1..500); scanning is bounded. Pass returned nextIndex as start_index with unchanged time bounds and expected_revision until nextIndex is null, EVEN AFTER AN EMPTY PAGE. Does not assume sorted timestamps. Completed bars only; forming bar is excluded.")]
    public Task<string> ReadCompletedBarsByTime(string chart_id, string expected_revision,
        string from_time, string to_time, string[] indicator_ids, CancellationToken cancellationToken,
        int page_size = 100, int start_index = 0)
        => Execute(new("read_completed_bars_by_time", chart_id, expected_revision, start_index,
            page_size, indicator_ids, from_time, to_time), cancellationToken);

    [McpServerTool(Name = "collect_completed_history", ReadOnly = false, Destructive = false, OpenWorld = false)]
    [Description("Start a local background history capture from existing indicator IDs and current chart.revision. Requires DataBridge Reader essential chart metadata. Does not change ATAS. Saves candles, stored series and chart configuration. count omitted selects all loaded completed bars from start_index at a fixed cutoff. Two FULL passes must match; configuration/revision changes fail capture. Appended bars beyond the frozen cutoff are excluded and tolerated; in-page append races retry the original request/revision. Manifest.cutoff records the inclusive end index; use count=end_index-start_index+1 for an explicit end. Returns datasetId immediately; poll get_history_collection and keep host running. No automatic resume or atomic/non-repainting guarantee. Writes local files; max 200000 bars / 10000000 cells / 1 GB; default 60 min collection deadline (configurable in config.json). Bounded retries for busy, chart-work-budget and interrupted-stream failures; progress includes transientRetries. Start with page_size 25 on busy live charts.")]
    public Task<string> CollectCompletedHistory(string chart_id, string expected_revision, string[] indicator_ids,
        CancellationToken cancellationToken, int start_index = 0, int? count = null, int page_size = 25)
        => HistoryCall(async () => await history.StartAsync(chart_id, expected_revision, indicator_ids, start_index, count, page_size, cancellationToken));

    [McpServerTool(Name = "get_history_collection", ReadOnly = true, Destructive = false, OpenWorld = false)]
    [Description("Get saved collection status/progress/error. Only complete datasets may be read for research. include_manifest=true returns frozen source/settings, page hashes and consistency limits after completion. Failed/cancelled/interrupted captures never become reusable datasets. No live chart request.")]
    public Task<string> GetHistoryCollection(string dataset_id, CancellationToken cancellationToken, bool include_manifest = false)
        => HistoryCall(async () => new { status = await history.StatusAsync(dataset_id, cancellationToken),
            manifest = include_manifest ? await history.ManifestAsync(dataset_id, cancellationToken) : null });

    [McpServerTool(Name = "list_history_collections", ReadOnly = true, Destructive = false, OpenWorld = false)]
    [Description("List local saved captures and jobs, including complete/failed/cancelled/interrupted state. Datasets remain separate after chart reloads/instrument changes. Listing does not check all page hashes; saved reads verify touched files. No live chart request.")]
    public Task<string> ListHistoryCollections(CancellationToken cancellationToken)
        => HistoryCall(() => history.ListAsync(cancellationToken));

    [McpServerTool(Name = "cancel_history_collection", ReadOnly = false, Destructive = false, OpenWorld = false)]
    [Description("Request cancellation of a running collection at its next request boundary. Retains incomplete evidence and does not delete any data or change ATAS. Poll get_history_collection for terminal status.")]
    public Task<string> CancelHistoryCollection(string dataset_id, CancellationToken cancellationToken)
        => HistoryCall(async () => await history.CancelAsync(dataset_id, cancellationToken));

    [McpServerTool(Name = "read_collected_bars", ReadOnly = true, Destructive = false, OpenWorld = false)]
    [Description("Read from a COMPLETE frozen local history dataset without calling ATAS. Uses ORIGINAL bar indices and runtime indicator IDs retained in that dataset; get manifest for selection. Checks manifest and accessed page hashes. Preserves exact decimal strings, same-time bars and missing/unsupported statuses. Max 500 rows / 64 IDs / 20000 cells; nextIndex pages saved range. This is historical captured data, not current chart state.")]
    public Task<string> ReadCollectedBars(string dataset_id, int start_index, int count, string[] indicator_ids, CancellationToken cancellationToken)
        => HistoryCall(() => history.ReadAsync(dataset_id, start_index, count, indicator_ids, cancellationToken));

    private static async Task<string> HistoryCall(Func<Task<object>> action)
    {
        try { return JsonSerializer.Serialize(await action(), Wire.Json); }
        catch (Exception e) when (e is BridgeException or IOException or UnauthorizedAccessException or JsonException or OperationCanceledException or TimeoutException)
        { throw new McpException(e.Message); }
    }

    private async Task<string> Execute(BridgeRequest request, CancellationToken ct)
    {
        try { return (await bridge.ForChartAsync(request, ct)).GetRawText(); }
        catch (Exception e) when (e is BridgeException or IOException or TimeoutException or OperationCanceledException)
        { throw new McpException(e.Message); }
    }
}
