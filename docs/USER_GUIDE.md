# DataBridge for ATAS — User Guide (v1.1.0)

**[Install DataBridge](https://github.com/kleptodog/databridge-for-atas#quick-install)** · [Connect your AI app](CONNECTION_GUIDE.md) · [Read your first values](#read-your-first-values) · [Troubleshooting](CONNECTION_GUIDE.md#if-something-goes-wrong)

Bookmark the [online guide](https://github.com/kleptodog/databridge-for-atas/blob/main/docs/USER_GUIDE.md) for the latest instructions. Updates appear here between releases. The guides in your Start menu and the built-in AI help describe the version you installed.

[Compatibility](COMPATIBILITY.md) · [Release notes](RELEASE_NOTES_v1.1.0.md) · [Test checklist](PILOT_CHECKLIST.md)

**Completed-bar tools (`read_completed_bars`, `read_completed_bars_by_time`, `collect_completed_history`) strictly exclude the forming bar. A separate `read_current_values` tool returns an explicitly provisional snapshot of the forming bar's latest stored numeric values.**

Use completed-bar tools for backtesting, bar-close checks, and loaded chart history. Use `read_current_values` when you want to ask what your chart indicators currently store right now (with optional side-by-side comparison to the last completed bar).

## What DataBridge for ATAS does

DataBridge for ATAS lets a connected AI application request candle data, panel layout, and stored numeric indicator values from your ATAS charts on this PC. One **DataBridge Reader** indicator on a chart covers all panels on that chart. The reader has no visible plot, and it reads existing indicators rather than recreating their calculations.

The supported operating arrangement is **ATAS Classic or ATAS X**, one platform at a time, with the matching reader DLL installed. Both readers connect automatically to the same background host (`DataBridge.Host.exe`).

## Privacy & data scope

> DataBridge runs locally and passes the chart data you request to your connected AI application. DataBridge itself has no cloud relay or telemetry. Your AI application may send tool results to a cloud provider for processing. Check its privacy settings and your data provider's terms before sharing chart data.

- **Local transport:** Communication between ATAS and `DataBridge.Host.exe` uses same-user Windows named pipes, and the local MCP endpoint uses an authenticated loopback HTTP port (`127.0.0.1`). There is no order-execution capability.
- **What an attached reader can access:** Adding **DataBridge Reader** to a chart covers **all panels** on that chart, including **hidden numeric series** (`ValueDataSeries`) and **exposed public scalar indicator settings**.
- **Saved captures persist:** Local history captures under `%LOCALAPPDATA%\DataBridge\ATAS\history\` remain available on disk after ATAS closes (and are preserved by default when uninstalling).
- **Do not share sensitive files:** Never share `%LOCALAPPDATA%\DataBridge\ATAS\config.json`, access tokens, credentials, account numbers, or full chart exports.

## Getting a chart connected

1. Open ATAS Classic or ATAS X and let your chart finish loading.
2. Open the chart's **Indicators** window and add the **DataBridge Reader** indicator (**Indicators → Diagnostics → DataBridge Reader**) once to that chart. This indicator is what registers the chart with the DataBridge service — without it attached, a chart will not be registered or visible to DataBridge.
3. Repeat for any other charts you want accessible. Installing the DLL makes it available; it does not attach it automatically.
4. Connect your AI application once using [CONNECTION_GUIDE.md](CONNECTION_GUIDE.md) (copy-paste setup prompt). **DataBridge for ATAS starts automatically with Windows**, so you do not need to repeat setup on future sessions — simply say **"Use DataBridge for ATAS to ..."** whenever you want to refer to it explicitly.
5. Your AI can call `get_usage_guide` anytime (even when ATAS is closed) for tool details, multi-step workflow recipes, and call examples.

The host runs independently of your AI application. A running service does not mean an AI is continuously watching your chart. Normal reads happen on demand when requested. A background history capture is a finite data-collection job, not a live signal watcher.

## Read your first values

After [connecting your AI app](CONNECTION_GUIDE.md), try this prompt on a chart with RSI. If you have several charts or RSI indicators, choose the one you want when prompted.

```text
Use DataBridge for ATAS to list my registered charts. Let me pick one.
Find RSI on that chart and show me its period. If there are several, let me choose.
Show the last five completed bars in a table with bar index, time, closing price and RSI.
```

To compare the completed reading with the bar still forming, follow up with this request.

```text
Use read_current_values with include_last_completed set to true for the same RSI.
Show the price and RSI for each bar side by side. Label the forming bar as provisional.
```

The forming bar can change with each tick. Some indicators update only when a bar closes. Use the bar index to match readings to candles, as more than one bar can have the same timestamp.

## Capabilities & main service methods

DataBridge reads only the numeric values an indicator stores for each bar in an ATAS `ValueDataSeries`. Depending on the indicator's design, these may represent calculated values, signal locations, price levels or other information used to display the indicator on the chart.

DataBridge v1.1.0 exposes **13 MCP tools** (**11 read-only**, 2 local-write) covering built-in help, chart/panel/indicator discovery, completed-bar reads, provisional current-value reads, and full loaded-history downloads:

| Capability | Method(s) | What it does |
| --- | --- | --- |
| **Built-in usage guide** | `get_usage_guide` | Returns in-memory `overview`, any exact tool-name topic with call examples, multi-step `workflows`, and `troubleshooting`. Works even when ATAS is closed. |
| **Chart, panel & indicator discovery** | `list_charts`, `list_panels`, `list_indicators`, `resolve_indicator` | Lists registered charts, compact panel summaries (`panelId`, 0-based collection `panelIndex`, `isPricePanel`, `totalSeriesCount`, `numericSeriesCount`, optional short member list — no settings/revision), and attached indicators across all panels. `list_indicators` and `resolve_indicator` accept optional intersection filters (`panel_id`, `panel_index`, `is_price_panel`, `visible`). `resolve_indicator` still requires `type_name` or `name`. |
| **Single bar or bar range (completed only)** | `read_completed_bars` | Retrieves **completed** bars (`count = 1..500`, up to **64 indicators** and **20,000 series cells** per call). Strictly excludes the forming bar (`loadedBars - 1`). Returns exact bar index, recorded timestamp, OHLC, and exact decimal values, preserving same-time Renko cascade bars. |
| **Time-range reads (completed only)** | `read_completed_bars_by_time` | Retrieves completed bars whose recorded candle timestamp falls within an inclusive start/end range (or exact timestamp matches, preserving all equal-time bars). Uses raw candle-clock ISO timestamps with no assumed UTC or display-timezone conversion. Bounded scans return `nextIndex` to continue paging. |
| **Current forming-bar values (provisional)** | `read_current_values` | Returns a single-attempt, fast-fail observational snapshot of the forming bar (`loadedBars - 1`) with `observationStartUtc`/`observationEndUtc`, `barState: "forming"`, and `isForming: true`. Optional `include_last_completed: true` adds a two-pass verified `lastCompleted` comparison (charging both rows to the 20,000-cell cap; `null` with reason on 1-bar charts). |
| **Download loaded history & read offline** | `collect_completed_history`, `get_history_collection`, `list_history_collections`, `cancel_history_collection`, `read_collected_bars` | Captures a frozen snapshot of up to **200,000 loaded completed bars** (up to **512 indicators**, **10,000,000 series cells**, and **1 GB** of raw evidence) in the background inside `DataBridge.Host.exe`. Captures survive AI client disconnects and must pass **two full SHA-256-verified read passes** before becoming readable offline via `read_collected_bars`. |

**What history can be brought back?** Only the history **currently loaded on your ATAS chart**. DataBridge does not fetch extra historical bars from your broker or data feed beyond what ATAS has loaded.

## Panels, Price-Panel Overlays & Visibility (`v1.1.0`)

- **Grouped price panel & `OwnScale` overlays:** Normal `"Chart"` indicators share one logical price panel (`isPricePanel: true`). On ATAS Classic, indicators overlaid on the price area with their own Y-axis scale (`OverlayOnPrice == true`, e.g. `OwnScale1`) stay in their own distinct panel group while also reporting `isPricePanel: true` so `is_price_panel: true` returns everything on the price area. If platform properties are partially or fully unavailable, `isPricePanel` is `null` and excluded from both `true` and `false` filters.
- **Collection order (`panelIndex`):** `panelIndex` tracks internal `ChartData.Panels` collection order (0-based, with `"Chart"` grouped at index `0` and Classic `OwnScale*` overlays carrying `isPricePanel: true` at their creation index). On observed ATAS Classic `8.0.17.240` and ATAS X `8.0.16.689` charts, non-price subpanels (`isPricePanel: false`) ran bottom-to-top—so visual top-to-bottom subpanel rank ran high-to-low—though ATAS does not formally guarantee layout order as an API contract. `panelId` is a stable runtime identifier assigned for the life of the reader instance.
- **Eye visibility (`visible`):** Reports `ChartObject.Visible` at discovery time. Unfiltered calls still return **all** attached indicators (including hidden ones). Passing `visible: true` filters by the eye toggle at discovery — note that an eye-ON indicator can still contain hidden numeric `ValueDataSeries` (e.g. custom `OnRender` indicators). Toggling the eye icon, collapsing a panel, or hiding a panel never invalidates `mappingRevision`.
- **Revision authority:** `list_indicators` (filtered or unfiltered) and `resolve_indicator` compute `chart.revision` / `mappingRevision` over the full chart inventory. `list_panels` is a lightweight discovery call and issues no read-authorising revision.

## Current Limitations (What It Cannot Do)

- **Per-bar numeric `ValueDataSeries` only — no orderbook / DOM / footprint tables:** DataBridge can **only** read indicators that attach numeric values to individual candles/bricks using ATAS's `ValueDataSeries` (including hidden series). It is **not** usable for:
  - **Live orderbook / DOM / Level 2 market depth**
  - **Per-price-level footprint / cluster tables** (unless an indicator separately publishes a per-bar numeric summary series)
  - **Chart drawings, custom graphics, and range fills**
  - **Standalone ATAS widgets** (such as standalone Market Pressure or DOM Pressure windows)
  - Unsupported non-numeric series are reported explicitly as `unsupported-series-type`.
- **Zero vs uninitialized:** ATAS `ValueDataSeries` stores non-nullable `decimal` values, so an unwritten slot holds `0` rather than `null`. `showZeroValue` is display metadata only (not an initialization flag). Missing indices beyond `series.Count` return `status: "out-of-range", value: null`.
- **Completed vs current snapshots:** Completed-bar reads verify two equal observational passes; `read_current_values` is a single provisional snapshot with structural/rollover checks (bar-close-only indicators may hold stale/`0` values while the bar forms, and live values are non-atomic across indicators during rapid ticks).
- **No alerts, triggers, or trading:** There is no intrabar trigger stream and no order-execution capability.
- **Loaded history & snapshot-only cache:** Saved history captures are immutable snapshots of what was loaded at capture time — they do not automatically update as new bars form, and reloading/restarting ATAS can shift bar indices.
- **One running ATAS platform at a time:** Supported for either ATAS Classic or ATAS X running individually (not both simultaneously).

## Switching Between ATAS Classic and ATAS X

Finish any active history capture before closing the current platform. Open the other platform and a chart with **DataBridge Reader** attached. Ask your AI application to refresh the chart list and indicator list before reading.

The same host discovers the new connection without restarting. Previous chart, panel, and indicator IDs must not be reused. An old bridge registration expires after about 20 seconds without its heartbeat. A capture cannot continue on a different platform's chart.

## Checking Status & Troubleshooting

Run **Start Menu → DataBridge for ATAS → DataBridge for ATAS - Status & Setup Check** to see:
- Whether `DataBridge.Host.exe` is running (version, PID, port, timeout)
- Which indicator DLLs are installed for Classic and X
- Which charts are currently registered
- The exact MCP configuration snippet to copy into your AI client (no token required)

Local logs are stored under `%LOCALAPPDATA%\DataBridge\ATAS\logs\`. Captured history datasets are stored under `%LOCALAPPDATA%\DataBridge\ATAS\history\`.

## Uninstalling

Uninstall from **Windows Settings → Apps → Installed apps → DataBridge for ATAS**. Uninstall stops `DataBridge.Host.exe`, removes the startup entry, removes only `DataBridge.AtasReader.dll` / `DataBridge.AtasReaderX.dll`, and deletes `config.json`, `host.lock`, `bridges\`, and `logs\`. Your saved captures under `%LOCALAPPDATA%\DataBridge\ATAS\history\` are preserved by default.
