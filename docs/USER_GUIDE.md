# DataBridge for ATAS — User Guide

**This release reads completed bars/bricks only. It cannot read the forming candle or identify an entry trigger while that candle is still forming.**

Use it to inspect completed-bar indicator conditions, review setups, and analyse loaded chart history. A reading of the last completed bar does not describe the current unfinished bar.

## What DataBridge for ATAS does

DataBridge for ATAS lets a connected AI application request candle data and stored numeric indicator values from your ATAS charts on this PC. One **DataBridge Reader** indicator on a chart covers all panels on that chart. The reader has no visible plot, and it reads existing indicators rather than recreating their calculations.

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
5. Ask it to list the indicators on your chosen chart before requesting values.

The host runs independently of your AI application. A running service does not mean an AI is continuously watching your chart. Normal reads happen on demand when requested. A background history capture is a finite data-collection job, not a live signal watcher.

## Capabilities & main service methods

DataBridge exposes **10 MCP tools** covering discovery, single-bar or range reads, time-range reads, and full loaded-history downloads:

| Capability | Method(s) | What it does |
| --- | --- | --- |
| **Chart & indicator discovery** | `list_charts`, `list_indicators`, `resolve_indicator` | Lists every chart registered via the **DataBridge Reader** indicator (chart type, nominal size/units, tick size, session/timezone metadata, and loaded bar count) and every attached indicator across all panels with its live scalar settings and series names. |
| **Single bar or bar range (by index)** | `read_completed_bars` | Retrieves either **a single completed bar** (`count = 1`) or **a contiguous range of completed bars** (up to **500 bars**, **64 indicators**, and **20,000 series cells** per call — page through larger ranges using `nextIndex`). Returns exact bar index, recorded timestamp, OHLC, and exact decimal indicator values, preserving same-time Renko cascade bars. |
| **Time-range reads** | `read_completed_bars_by_time` | Retrieves completed bars whose recorded candle timestamp falls within an inclusive start/end range (or exact timestamp matches, preserving all equal-time bars). Uses raw candle-clock ISO timestamps with no assumed UTC or display-timezone conversion. Bounded scans return `nextIndex` to continue paging. |
| **Download loaded history & read offline** | `collect_completed_history`, `get_history_collection`, `list_history_collections`, `cancel_history_collection`, `read_collected_bars` | Captures a frozen snapshot of up to **200,000 loaded completed bars** (up to **512 indicators**, **10,000,000 series cells**, and **1 GB** of raw evidence) in the background inside `DataBridge.Host.exe`. Captures survive AI client disconnects and must pass **two full SHA-256-verified read passes** before becoming readable offline via `read_collected_bars` (no ATAS call needed once complete). |

**What history can be brought back?** Only the history **currently loaded on your ATAS chart**. DataBridge does not fetch extra historical bars from your broker or data feed beyond what ATAS has loaded.

## Current limitations (what it cannot do)

- **Per-bar numeric `ValueDataSeries` only — no orderbook / DOM / footprint tables:** DataBridge can **only** read indicators that attach numeric values to individual candles/bricks using ATAS's `ValueDataSeries` (for example: RSI, VZO, Moving Averages, MACD, VWAP lines, Fisher transforms, and custom numeric series — including hidden series). It is **currently of no use** for indicators or data that do not attach a value series to individual candles, including:
  - **Live orderbook / DOM / Level 2 market depth**
  - **Per-price-level footprint / cluster tables** (unless an indicator separately publishes a per-bar numeric summary series)
  - **Chart drawings, custom graphics, and range fills**
  - **Standalone ATAS widgets** (such as standalone Market Pressure or DOM Pressure windows)
  - Unsupported non-numeric series are reported explicitly as `unsupported-series-type`.
- **Completed bars only:** The forming bar (`loadedBars - 1`) is always excluded. There is no intrabar alert/trigger stream and no order-execution capability.
- **Loaded history & snapshot-only cache:** Saved history captures are immutable snapshots of what was loaded at capture time — they do not automatically update as new bars form, and reloading/restarting ATAS can shift bar indices.
- **Observational values (repainting & warmup):** DataBridge returns whatever values each indicator currently stores. It cannot guarantee an indicator never repaints, and a stored `0` is not proof that an indicator has finished warming up.
- **One running ATAS platform at a time:** Supported for either ATAS Classic or ATAS X running individually (not both simultaneously).

## What counts as completed?

The reader treats the newest bar in ATAS (`loadedBars - 1`) as forming and excludes it. The preceding bar becomes eligible when ATAS advances to a new bar.

For example, while bar 101 is forming, the newest readable bar is 100. Once ATAS starts bar 102, bar 101 becomes eligible, subject to the chart and selected indicators being ready to read. Requesting the forming bar returns an error rather than substituting provisional data.

For Renko and range charts, completion depends on the chart's construction rules, not a fixed waiting time. The recorded candle timestamp is not necessarily its completion time. A timestamp query also reads completed bars only; it cannot recover what an unfinished candle looked like at that instant.

## Completed does not mean permanently unchanging

The service returns the values currently stored by the attached indicators. An indicator may recalculate or repaint older values. History reloads and settings changes can also change them.

A value read today from an old completed bar is not automatically evidence that the same value was visible at the original time. Agreement between repeated reads checks consistency at capture time; it does not prove that an indicator never repaints.

## Switching between ATAS Classic and ATAS X

Finish any active history capture before closing the current platform. Open the other platform and a chart with **DataBridge Reader** attached. Ask your AI application to refresh the chart list and indicator list before reading.

The same host discovers the new connection without restarting. Previous chart and indicator IDs must not be reused. An old bridge registration expires after about 20 seconds without its heartbeat. A capture cannot continue on a different platform's chart.

## Checking status & troubleshooting

Run **Start Menu → DataBridge for ATAS → DataBridge for ATAS - Status & Setup Check** to see:
- Whether `DataBridge.Host.exe` is running (version, PID, port, timeout)
- Which indicator DLLs are installed for Classic and X
- Which charts are currently registered
- The exact MCP configuration snippet to copy into your AI client (no token required)

If the newest value seems old:
- Check that you are reading the intended chart and that the **DataBridge Reader** indicator (**Indicators → Diagnostics → DataBridge Reader**) is added to it.
- Let chart history and indicator calculations finish loading.
- Confirm whether another bar has actually completed.
- Distinguish a fresh live read (`read_completed_bars`) from a saved history dataset (`read_collected_bars`). Saved datasets do not update automatically.
- After changing platform, chart configuration, or indicators, refresh discovery (`list_charts` → `list_indicators`) before reading again.

Local logs are stored under `%LOCALAPPDATA%\DataBridge\ATAS\logs\`. Captured history datasets are stored under `%LOCALAPPDATA%\DataBridge\ATAS\history\`.

## Planned future scope

A planned future extension is on-demand snapshots of the forming candle's currently stored numeric values, explicitly labelled provisional with a capture timestamp. Continuous entry-trigger monitoring, signal delivery, and order execution remain outside scope.

## Uninstalling

Uninstall from **Windows Settings → Apps → Installed apps → DataBridge for ATAS**. Uninstall stops `DataBridge.Host.exe`, removes the startup entry, removes only `DataBridge.AtasReader.dll` / `DataBridge.AtasReaderX.dll`, and deletes `config.json`, `host.lock`, `bridges\`, and `logs\`. Your saved captures under `%LOCALAPPDATA%\DataBridge\ATAS\history\` are preserved by default.
