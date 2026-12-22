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
    [McpServerTool(Name = "get_usage_guide", ReadOnly = true, Destructive = false, OpenWorld = false)]
    [Description("Return built-in in-memory DataBridge usage guidance (no ATAS IPC, no disk I/O; works when ATAS is closed). Default topic is 'overview'. Available topics: overview, tools, workflows, troubleshooting.")]
    public Task<string> GetUsageGuide(string? topic = null)
        => Task.FromResult(JsonSerializer.Serialize(UsageGuide.Get(topic), Wire.Json));

    [McpServerTool(Name = "list_charts", ReadOnly = true, Destructive = false, OpenWorld = false)]
    [Description("List live ATAS Classic or ATAS X charts with DataBridge Reader attached. Returns chart metadata, raw history endpoints, and reader capabilities. Do not use the basic revision from list_charts for value reads; call list_indicators or resolve_indicator. Chart ID and optional platform module ID are separate identities.")]
    public async Task<string> ListCharts(CancellationToken cancellationToken)
        => JsonSerializer.Serialize(await bridge.ListChartsAsync(cancellationToken), Wire.Json);

    [McpServerTool(Name = "list_panels", ReadOnly = true, Destructive = false, OpenWorld = false)]
    [Description("Compact panel layout discovery on a live ATAS Classic or ATAS X chart (panelId, panelIndex in 0-based collection order with IsChart==true wrappers grouped, label, isPricePanel from three-valued OR of IPanel.IsChart | IPanel.OverlayOnPrice where either true -> true, both false -> false, and partial/unavailable cases -> null, indicatorCount, totalSeriesCount, numericSeriesCount). OwnScale* overlays have isPricePanel=true with distinct panelId/label. Set include_members=true for short member summaries including eye-icon visible flag (ChartObject.Visible). Skips scalar settings, source traversal, and full series listings. Issues NO read-authorising revision; call list_indicators or resolve_indicator for chart.revision before reading values. Requires DataBridge Reader 1.1.0+.")]
    public Task<string> ListPanels(string chart_id, CancellationToken cancellationToken, bool include_members = false)
        => Execute(new("list_panels", chart_id, IncludeMembers: include_members), cancellationToken);

    [McpServerTool(Name = "list_indicators", ReadOnly = true, Destructive = false, OpenWorld = false)]
    [Description("Reconcile current chart indicators on an ATAS Classic or ATAS X chart with live scalar UI/period settings, indicator-level eye visibility (visible = ChartObject.Visible at discovery time; eye-on still includes hidden series and does not promise an on-screen plot), source identity (always resolved cross-panel), series metadata (including display-only showZeroValue), mappingRevision, appliedFilters, scope, and unique instance IDs. Optional filters panel (legacy string), panel_id, panel_index, is_price_panel (use is_price_panel=true to include separate OwnScale* overlays; a single panel_id misses them), and visible combine by intersection; unknown (null) isPricePanel/visible values are excluded from true/false filters, and stale/unknown panel_id returns an empty scope (never falls back to all panels). New filters require Reader 1.1.0+ acknowledgement or are rejected. Toggling visible does not invalidate mappingRevision; re-list at the end if visibility must still match at delivery (never silently splice different selections). Returned chart.revision and mappingRevision cover the full inventory and are authoritative for reads. Does not create indicators.")]
    public Task<string> ListIndicators(string chart_id, CancellationToken cancellationToken,
        string? panel = null, string? panel_id = null, int? panel_index = null, bool? is_price_panel = null, bool? visible = null)
        => Execute(new("list_indicators", chart_id, Panel: panel, PanelId: panel_id,
            PanelIndex: panel_index, IsPricePanel: is_price_panel, Visible: visible), cancellationToken);

    [McpServerTool(Name = "resolve_indicator", ReadOnly = true, Destructive = false, OpenWorld = false)]
    [Description("Resolve existing chart indicators from LIVE settings, refreshed on every request. Requires type_name or name (chart_id alone is not sufficient; use list_indicators for panel/group selection). Optionally refine by settings (property names to invariant string values), legacy panel string, panel_id, panel_index, is_price_panel, visible (ChartObject.Visible eye state at discovery), and series_id. Filters combine by intersection; unknown (null) isPricePanel/visible values are excluded from true/false filters; stale panel_id never falls back to all panels. New filters require Reader 1.1.0+ acknowledgement. Returns unique/ambiguous/not-found, candidate instance IDs, appliedFilters, accurate match scope, and full-inventory chart.revision for reads. Never choose the first ambiguous match. Does not create indicators.")]
    public Task<string> ResolveIndicator(string chart_id, CancellationToken cancellationToken,
        string? type_name = null, string? name = null, Dictionary<string, string>? settings = null,
        string? panel = null, string? series_id = null,
        string? panel_id = null, int? panel_index = null, bool? is_price_panel = null, bool? visible = null)
        => Execute(new("resolve_indicator", chart_id, TypeName: type_name, Name: name, Settings: settings,
            Panel: panel, SeriesId: series_id, PanelId: panel_id, PanelIndex: panel_index,
            IsPricePanel: is_price_panel, Visible: visible), cancellationToken);

    [McpServerTool(Name = "read_completed_bars", ReadOnly = true, Destructive = false, OpenWorld = false)]
    [Description("Read currently stored numeric indicator values at exact completed bar indices (completed bars only; forming bar is excluded). Includes candle identifiers/OHLC for alignment and retains same-time bars. Decimal values are exact strings; zero is not proof of initialization. Historical values may have been recalculated/repainted. Two equal reads are observational, not an atomic calculation snapshot. Max 500 bars, 64 indicator IDs, and 20000 total series cells per page; paginate using explicit start_index/count over a frozen range, never timestamp. Get expected_revision and indicator_ids from list_indicators or resolve_indicator.")]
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

    [McpServerTool(Name = "read_current_values", ReadOnly = true, Destructive = false, OpenWorld = false)]
    [Description("Read provisional currently stored numeric values on the currently forming bar (bar index loadedBars-1; single-attempt, fast-fail within 250 ms, no hidden retries). Returns explicit barState='forming', currentBar (isForming=true, raw time/timeKind/OHLC), observationStartUtc/observationEndUtc, and indicator values (may be stale or close-only). Zero is a stored decimal string, not proof of initialization; missing/out-of-range values are never backfilled from lastCompleted. Set include_last_completed=true to also include and two-pass-verify bar loadedBars-2 (charges 2x total series against the 20000 cell limit; returns lastCompleted=null with explicit reason on a 1-bar chart; fails the whole call if completed comparison disagrees). Requires DataBridge Reader 1.1.0+ and expected_revision from list_indicators or resolve_indicator. Multiple calls are separate observations.")]
    public Task<string> ReadCurrentValues(string chart_id, string expected_revision, string[] indicator_ids,
        CancellationToken cancellationToken, bool include_last_completed = false)
        => Execute(new("read_current_values", chart_id, expected_revision, IndicatorIds: indicator_ids,
            IncludeLastCompleted: include_last_completed), cancellationToken);

    [McpServerTool(Name = "collect_completed_history", ReadOnly = false, Destructive = false, OpenWorld = false)]
    [Description("Start a local background history capture from existing indicator IDs and current chart.revision. Requires DataBridge Reader essential chart metadata. Does not change ATAS. Saves candles, stored series and chart configuration. Prefer explicit start_index and count (count = end_index - start_index + 1); count omitted selects all loaded completed bars from start_index at a fixed cutoff. Two FULL passes must match; configuration/revision changes fail capture. Appended bars beyond the frozen cutoff are excluded and tolerated; in-page append/panel-membership races retry the original request/revision. Returns datasetId immediately; poll get_history_collection and keep host running. No automatic resume or atomic/non-repainting guarantee. Writes local files; max 200000 bars / 10000000 total capture cells / 1 GB; default 60 min deadline. Start with page_size 25 on busy live charts.")]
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
