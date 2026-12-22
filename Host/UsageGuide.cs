namespace DataBridge.Atas.Host;

/// <summary>
/// Purely in-memory usage guide served by DataBridge.Host. No ATAS IPC and no disk I/O;
/// works even when ATAS Classic or ATAS X is closed.
/// </summary>
public static class UsageGuide
{
    public static readonly string[] Topics = ["overview", "tools", "workflows", "troubleshooting"];

    private sealed record ToolDoc(
        string Name,
        string Access,
        string[] Required,
        string[] Optional,
        string Summary,
        string Notes,
        object Example);

    private static readonly ToolDoc[] ToolDocs =
    [
        new(
            "get_usage_guide",
            "read-only (in-memory)",
            [],
            ["topic"],
            "Return compact DataBridge usage guidance. Works with ATAS closed; accepts overview, tools, workflows, troubleshooting, or any exact tool name.",
            "Pure in-memory lookup with zero ATAS IPC and zero disk I/O.",
            new { tool = "get_usage_guide", arguments = new { topic = "read_completed_bars" } }),
        new(
            "list_charts",
            "read-only (live IPC)",
            [],
            [],
            "Discover live ATAS Classic/X charts with DataBridge Reader attached, metadata, raw history endpoints, and reader capabilities.",
            "Do not use list_charts revision for reads; call list_indicators or resolve_indicator for chart.revision.",
            new { tool = "list_charts", arguments = new { } }),
        new(
            "list_panels",
            "read-only (live IPC)",
            ["chart_id"],
            ["include_members"],
            "Compact panel layout discovery (panelId, panelIndex, label, isPricePanel, indicatorCount, totalSeriesCount, numericSeriesCount, optional short members with eye-icon visible).",
            "Skips settings, sources, and full series listings. Issues NO read-authorising revision. panelIndex is 0-based internal ChartData.Panels collection order (Chart at 0; OwnScale* overlays carry isPricePanel=true at their creation index; on observed Classic 8.0.17.240 and ATAS X 8.0.16.689 charts, non-price subpanels run bottom-to-top so visual top-to-bottom rank runs high-to-low, though ATAS does not formally guarantee layout order). isPricePanel uses three-valued OR of IPanel.IsChart | IPanel.OverlayOnPrice (either true -> true; both false -> false; partial/unavailable -> null). OwnScale* overlays remain distinct panel groups with isPricePanel=true.",
            new { tool = "list_panels", arguments = new { chart_id = "<chartId>", include_members = true } }),
        new(
            "list_indicators",
            "read-only (live IPC)",
            ["chart_id"],
            ["panel", "panel_id", "panel_index", "is_price_panel", "visible"],
            "Reconcile indicators with live scalar settings, eye-icon visible flag (ChartObject.Visible at discovery), source identity (resolved cross-panel), series metadata (including showZeroValue for ValueDataSeries), and full-inventory chart.revision/mappingRevision.",
            "Preferred tool for panel/group selection. Filters combine by intersection; unknown (null) isPricePanel/visible values are excluded from true/false filters. Use is_price_panel=true to include separate OwnScale* overlays (a single panel_id misses them). Eye-on includes hidden series and does not promise an on-screen plot. Toggling visible does not invalidate mappingRevision; re-list at the end if visibility must still match at delivery (never silently splice two different selections).",
            new { tool = "list_indicators", arguments = new { chart_id = "<chartId>", is_price_panel = true, visible = true } }),
        new(
            "resolve_indicator",
            "read-only (live IPC)",
            ["chart_id"],
            ["type_name", "name", "settings", "panel", "panel_id", "panel_index", "is_price_panel", "visible", "series_id"],
            "Find specific indicators using live settings and optional panel/visibility filters. Returns unique/ambiguous/not-found, accurate match scope, and full-inventory chart.revision.",
            "Requires type_name or name (chart_id alone is not sufficient; use list_indicators for panel/group selection). Never pick the first ambiguous match. 'visible' reflects ChartObject.Visible eye state at discovery time.",
            new { tool = "resolve_indicator", arguments = new { chart_id = "<chartId>", type_name = "RSI", settings = new Dictionary<string, string> { ["Period"] = "14" }, is_price_panel = false } }),
        new(
            "read_completed_bars",
            "read-only (live IPC)",
            ["chart_id", "expected_revision", "start_index", "count", "indicator_ids"],
            [],
            "Read stored numeric values at completed bar indices (forming bar excluded). Max 500 bars, 64 indicator IDs, 20000 total series cells per page.",
            "Requires expected_revision from list_indicators or resolve_indicator. Freeze end = chart.lastCompletedIndex and start = end - N + 1; never silently shorten if start < 0.",
            new { tool = "read_completed_bars", arguments = new { chart_id = "<chartId>", expected_revision = "<chart.revision>", start_index = 900, count = 100, indicator_ids = new[] { "<instanceId1>" } } }),
        new(
            "read_completed_bars_by_time",
            "read-only (live IPC)",
            ["chart_id", "expected_revision", "from_time", "to_time", "indicator_ids"],
            ["page_size", "start_index"],
            "Read completed bars matching inclusive raw recorded candle timestamps (ISO without Z/offset). Preserve same-time bars.",
            "Keep passing returned nextIndex as start_index with unchanged bounds and expected_revision until nextIndex is null, even after an empty page. Completed bars only; forming bar excluded.",
            new { tool = "read_completed_bars_by_time", arguments = new { chart_id = "<chartId>", expected_revision = "<chart.revision>", from_time = "2026-11-25T12:00:00", to_time = "2026-11-25T12:00:00", indicator_ids = new[] { "<instanceId>" }, page_size = 100, start_index = 0 } }),
        new(
            "read_current_values",
            "read-only (live IPC)",
            ["chart_id", "expected_revision", "indicator_ids"],
            ["include_last_completed"],
            "Read provisional currently stored values on the currently forming bar (loadedBars-1). Single-attempt, fast-fail within 250 ms, no hidden retries.",
            "Returns barState='forming', currentBar.isForming=true, observationStartUtc/observationEndUtc. Zero is stored decimal string (never proof of init); missing/out-of-range values are never backfilled from lastCompleted. include_last_completed=true charges 2x total series against the 20000 cell cap, two-pass-verifies bar loadedBars-2, fails the whole call on disagreement, and returns lastCompleted=null with reason on a 1-bar chart. Requires DataBridge Reader 1.1.0+.",
            new { tool = "read_current_values", arguments = new { chart_id = "<chartId>", expected_revision = "<chart.revision>", indicator_ids = new[] { "<instanceId>" }, include_last_completed = true } }),
        new(
            "collect_completed_history",
            "local-write (background job)",
            ["chart_id", "expected_revision", "indicator_ids"],
            ["start_index", "count", "page_size"],
            "Start a background two-pass local capture of completed bars (max 200000 bars, 10000000 total cells, 1 GB). Returns datasetId immediately.",
            "Pass explicit start_index and count (count = end_index - start_index + 1). Does not modify ATAS. Poll get_history_collection until terminal state.",
            new { tool = "collect_completed_history", arguments = new { chart_id = "<chartId>", expected_revision = "<chart.revision>", indicator_ids = new[] { "<instanceId>" }, start_index = 0, count = 500, page_size = 25 } }),
        new(
            "get_history_collection",
            "read-only (local disk)",
            ["dataset_id"],
            ["include_manifest"],
            "Check status/progress/errors of a saved capture job. Works with ATAS closed.",
            "Only complete datasets may be read for research. Set include_manifest=true after completion for frozen source metadata and page hashes.",
            new { tool = "get_history_collection", arguments = new { dataset_id = "<datasetId>", include_manifest = true } }),
        new(
            "list_history_collections",
            "read-only (local disk)",
            [],
            [],
            "List local capture jobs across all states (complete/failed/cancelled/interrupted). No live ATAS request.",
            "Works with ATAS closed. Listing does not verify all page hashes; read_collected_bars verifies accessed files.",
            new { tool = "list_history_collections", arguments = new { } }),
        new(
            "cancel_history_collection",
            "local-write (signal)",
            ["dataset_id"],
            [],
            "Request cancellation of a running capture at its next request boundary.",
            "Retains incomplete evidence; does not delete files or modify ATAS. Poll get_history_collection for terminal status.",
            new { tool = "cancel_history_collection", arguments = new { dataset_id = "<datasetId>" } }),
        new(
            "read_collected_bars",
            "read-only (local disk)",
            ["dataset_id", "start_index", "count", "indicator_ids"],
            [],
            "Read rows offline from a COMPLETE frozen dataset using its saved bar indices and indicator IDs. No live ATAS request.",
            "Verifies manifest and accessed page hashes. Max 500 bars, 64 IDs, 20000 cells.",
            new { tool = "read_collected_bars", arguments = new { dataset_id = "<datasetId>", start_index = 0, count = 100, indicator_ids = new[] { "<instanceId>" } } })
    ];

    private static readonly object[] WorkflowExamples =
    [
        new
        {
            name = "discover_panel_and_read_completed_bars",
            description = "1) List charts, 2) inspect compact panel layout, 3) list filtered indicators to obtain chart.revision and full-width series counts, 4) freeze end = chart.lastCompletedIndex and compute start = end - N + 1 (if start < 0, do not silently shorten; report available count), 5) read completed bars.",
            steps = new object[]
            {
                new { tool = "list_charts", arguments = new { } },
                new { tool = "list_panels", arguments = new { chart_id = "<chartId>", include_members = true } },
                new { tool = "list_indicators", arguments = new { chart_id = "<chartId>", panel_id = "<panelId>" } },
                new { tool = "read_completed_bars", arguments = new { chart_id = "<chartId>", expected_revision = "<chart.revision>", start_index = 900, count = 100, indicator_ids = new[] { "<instanceId1>", "<instanceId2>" } } }
            }
        },
        new
        {
            name = "read_visible_price_panel_indicators",
            description = "Read the last N completed bars of all indicators whose eye icon (ChartObject.Visible) is on at discovery time in the price panel, using is_price_panel=true, visible=true across logical groups (a single panel_id misses separate OwnScale* overlays). Freeze selected IDs and end = chart.lastCompletedIndex, start = end - N + 1 together (if start < 0, do not silently shorten). Eye-on still includes hidden ValueDataSeries and does not promise an on-screen plot. Re-list at the end if visibility must still be current at delivery — never silently splice two different selections.",
            steps = new object[]
            {
                new { tool = "list_charts", arguments = new { } },
                new { tool = "list_indicators", arguments = new { chart_id = "<chartId>", is_price_panel = true, visible = true } },
                new { tool = "read_completed_bars", arguments = new { chart_id = "<chartId>", expected_revision = "<chart.revision>", start_index = 900, count = 100, indicator_ids = new[] { "<visiblePriceId1>", "<visibleOwnScaleId1>" } } }
            }
        },
        new
        {
            name = "batch_wide_panel_over_frozen_range",
            description = "Every selected series counts against the 20000 cell per-page cap (including unsupported series). If a selection exceeds 64 indicator IDs, split IDs into groups of <= 64 first. For each group compute page_size = min(500, floor(20000 / totalSeriesCount)). Freeze end = chart.lastCompletedIndex and start = end - N + 1 from the same inventory revision. Read every page and group using the exact same expected_revision and frozen range, and verify matching bar indices, timestamps, and OHLC across groups. Example: 233 total series over 100 bars ending at E=999 -> page_size = floor(20000/233) = 85: read (start=900, count=85) then (start=985, count=15).",
            steps = new object[]
            {
                new { tool = "read_completed_bars", arguments = new { chart_id = "<chartId>", expected_revision = "<chart.revision>", start_index = 900, count = 85, indicator_ids = new[] { "<group1_id1>" } } },
                new { tool = "read_completed_bars", arguments = new { chart_id = "<chartId>", expected_revision = "<chart.revision>", start_index = 985, count = 15, indicator_ids = new[] { "<group1_id1>" } } }
            }
        },
        new
        {
            name = "resolve_named_indicator",
            description = "Resolve by type_name or name (required; use list_indicators for panel/group selection) plus optional settings and panel/visibility filters. Always inspect status: if ambiguous, refine filters or ask the user; never pick the first match.",
            steps = new object[]
            {
                new { tool = "resolve_indicator", arguments = new { chart_id = "<chartId>", type_name = "RSI", settings = new Dictionary<string, string> { ["Period"] = "14" }, is_price_panel = false } }
            }
        },
        new
        {
            name = "read_by_raw_candle_time",
            description = "Use ISO yyyy-MM-ddTHH:mm:ss[.fffffff] without Z or timezone offset (raw recorded candle clock). Repeat with start_index = nextIndex and unchanged bounds/revision until nextIndex is null, even after an empty page.",
            steps = new object[]
            {
                new { tool = "read_completed_bars_by_time", arguments = new { chart_id = "<chartId>", expected_revision = "<chart.revision>", from_time = "2026-11-25T12:00:00", to_time = "2026-11-25T12:00:00", indicator_ids = new[] { "<instanceId>" }, page_size = 100, start_index = 0 } }
            }
        },
        new
        {
            name = "read_forming_bar_with_optional_comparison",
            description = "Use read_current_values ONLY when you explicitly want the currently forming bar (provisional, may be stale or close-only). Keep include_last_completed=false unless you need the verified previous completed bar (2x cell budget; fails whole call on disagreement). Never backfill missing/zero current values from lastCompleted. Completed-bar tools always exclude the forming bar.",
            steps = new object[]
            {
                new { tool = "list_indicators", arguments = new { chart_id = "<chartId>", is_price_panel = true, visible = true } },
                new { tool = "read_current_values", arguments = new { chart_id = "<chartId>", expected_revision = "<chart.revision>", indicator_ids = new[] { "<instanceId>" }, include_last_completed = true } }
            }
        },
        new
        {
            name = "collect_and_read_frozen_history",
            description = "Always pass explicit start_index and count (count = end_index - start_index + 1 from frozen chart.lastCompletedIndex). Poll get_history_collection until state is terminal, then read offline with read_collected_bars using saved IDs (no live chart required).",
            steps = new object[]
            {
                new { tool = "collect_completed_history", arguments = new { chart_id = "<chartId>", expected_revision = "<chart.revision>", indicator_ids = new[] { "<instanceId>" }, start_index = 0, count = 500, page_size = 25 } },
                new { tool = "get_history_collection", arguments = new { dataset_id = "<datasetId>", include_manifest = true } },
                new { tool = "read_collected_bars", arguments = new { dataset_id = "<datasetId>", start_index = 0, count = 100, indicator_ids = new[] { "<instanceId>" } } }
            }
        }
    ];

    private static readonly object[] TroubleshootingItems =
    [
        new { issue = "Revision changed / stale expected_revision", fix = "For live reads, call list_indicators or resolve_indicator again to obtain a fresh chart.revision and mappingRevision before retrying. Never reuse a revision from list_charts. Offline dataset reads use saved IDs with no live chart." },
        new { issue = "Forming bar refused / range outside loaded history", fix = "Compute end = chart.lastCompletedIndex (loadedBars - 2) from the same inventory as expected_revision and start = end - N + 1. If start < 0, do not silently shorten; report available completed bars." },
        new { issue = "Single-page 20000 series-cell limit vs 10000000 capture limit", fix = "Per-page cap (20000) charges ALL selected series (including unsupported types) x count; reduce page_size to floor(20000 / totalSeries) or split into batches <= 64 IDs. Capture total cap (10000000) cannot be bypassed with smaller page_size; select fewer bars or indicators." },
        new { issue = "resolve_indicator requires type_name or name", fix = "chart_id alone (or panel filters alone) is rejected by resolve_indicator. Use list_indicators for panel/group selection." },
        new { issue = "Panel membership changed during read; retry.", fix = "An indicator moved or appeared under two panels during capture. Retry the call (HistoryCollector retries this automatically as transient)." },
        new { issue = "Reader does not support list_panels, read_current_values, or panel/visibility filters (v1.0.1)", fix = "Mixed-version safety refuses to return an unfiltered chart or silently fall back when list_panels, read_current_values, panel_id, panel_index, is_price_panel, or visible is requested against an older reader. Update DataBridge Reader to 1.1.0+ and restart ATAS." },
        new { issue = "read_current_values bar rollover / no loaded bars", fix = "On a 0-bar chart there is no bar to read. If a new bar forms or bar count/generation/bar identity changes mid-call, read_current_values fails fast with no hidden retry; retry the call (re-list first if the revision changed, such as 1-bar -> 2-bar first close)." },
        new { issue = "isPricePanel is null", fix = "Three-valued OR of IPanel.IsChart | IPanel.OverlayOnPrice yields null when both are unavailable or one is unavailable and the other is false. It is never inferred from index 0. Items with isPricePanel=null are excluded from both is_price_panel=true and is_price_panel=false filters. OwnScale* overlays with OverlayOnPrice=true report isPricePanel=true while retaining their own panelId and label." },
        new { issue = "Stale or unknown panel_id returns empty scope", fix = "Filtering by an unmatched panel_id never falls back to all panels. Call list_panels again to refresh current panel IDs." },
        new { issue = "Zero values and showZeroValue", fix = "Zero is returned as the exact decimal string \"0\" and is not proof of initialization. showZeroValue on SeriesListing is display metadata only (null for non-numeric series)." },
        new { issue = "No charts found / ATAS closed", fix = "get_usage_guide and local history tools (list_history_collections, get_history_collection, read_collected_bars) work with ATAS closed. For live reads, open ATAS and add Diagnostics -> DataBridge Reader once per chart." }
    ];

    public static object Get(string? topic = null)
    {
        string normalized = string.IsNullOrWhiteSpace(topic) ? "overview" : topic.Trim().ToLowerInvariant();
        var toolDoc = ToolDocs.FirstOrDefault(t => string.Equals(t.Name, normalized, StringComparison.Ordinal));
        if (toolDoc != null)
        {
            return new
            {
                topic = toolDoc.Name,
                found = true,
                name = toolDoc.Name,
                access = toolDoc.Access,
                required = toolDoc.Required,
                optional = toolDoc.Optional,
                summary = toolDoc.Summary,
                notes = toolDoc.Notes,
                example = toolDoc.Example,
                availableTopics = Topics
            };
        }

        return normalized switch
        {
            "overview" => new
            {
                topic = "overview",
                found = true,
                version = AppConfig.ServiceVersion,
                dataMode = "Completed-bar reads exclude the forming bar. Explicit read_current_values returns provisional currently stored values on the forming bar (loadedBars-1) with optional two-pass-verified lastCompleted. Stored ValueDataSeries decimals are exact strings; observational consistency, not an atomic calculation snapshot.",
                workflowSummary = "Live reads: 1) list_charts -> 2) list_panels (optional compact layout, no revision) -> 3) list_indicators or resolve_indicator (authoritative chart.revision) -> 4) read_completed_bars / read_completed_bars_by_time / read_current_values (forming bar) / collect_completed_history (explicit start_index + count). Offline datasets: list_history_collections / get_history_collection / read_collected_bars (saved IDs, no live chart).",
                panelNote = "panelIndex is 0-based ChartData.Panels collection order with IsChart==true wrappers grouped at first occurrence (visual screen order not verified live). isPricePanel uses three-valued OR of IPanel.IsChart | IPanel.OverlayOnPrice (either true -> true; both false -> false; partial/unavailable -> null). OwnScale* overlays retain distinct panelId/label with isPricePanel=true. 'Currently visible' means ChartObject.Visible (eye state) at discovery; eye-on includes hidden series and does not guarantee an on-screen plot.",
                availableTopics = Topics,
                tools = ToolDocs.Select(t => t.Name).ToArray(),
                note = "Pass any exact tool name as topic for its parameters, notes, and a working call example."
            },
            "tools" => new
            {
                topic = "tools",
                found = true,
                count = ToolDocs.Length,
                readOnlyCount = ToolDocs.Count(t => t.Access.StartsWith("read-only", StringComparison.Ordinal)),
                localWriteCount = ToolDocs.Count(t => !t.Access.StartsWith("read-only", StringComparison.Ordinal)),
                tools = ToolDocs.Select(t => new
                {
                    name = t.Name,
                    access = t.Access,
                    required = t.Required,
                    optional = t.Optional,
                    summary = t.Summary,
                    notes = t.Notes,
                    example = t.Example
                }).ToArray()
            },
            "workflows" => new
            {
                topic = "workflows",
                found = true,
                frozenRangeRule = "Freeze end = chart.lastCompletedIndex from the same inventory as expected_revision. Compute start = end - N + 1. If start < 0, do not silently shorten; report available completed bars. Never recompute end between pages.",
                batchingRule = "Split > 64 indicator IDs into groups first, charge total series count (not just numeric series) against the 20000 per-page cell cap, use the same frozen range and expected_revision across all batches, and verify matching bar indices/timestamps/OHLC.",
                examples = WorkflowExamples
            },
            "troubleshooting" => new
            {
                topic = "troubleshooting",
                found = true,
                items = TroubleshootingItems
            },
            _ => new
            {
                topic = normalized,
                found = false,
                message = $"Unknown guide topic '{topic}'. Use overview, tools, workflows, troubleshooting, or an exact tool name.",
                availableTopics = Topics,
                tools = ToolDocs.Select(t => t.Name).ToArray()
            }
        };
    }
}
