# DataBridge for ATAS v1.1.0 — Release Notes (Beta)

**Status:** Unofficial community project — **beta prerelease** (not affiliated with, endorsed by, or supported by ATAS).  
**Code signing:** The Windows installer is **currently unsigned**. Windows SmartScreen may display an unrecognized-app warning. Always verify the SHA-256 checksum below before running.

## Data Modes & Key Limitations

- **Completed-bar tools (`read_completed_bars`, `read_completed_bars_by_time`, `collect_completed_history`) strictly exclude the forming bar (`loadedBars - 1`).**
- **New separate `read_current_values` tool** returns an explicitly provisional, single-attempt observational snapshot of the forming bar's latest stored `ValueDataSeries` values (with optional two-pass verified `lastCompleted` comparison).
- Per-bar numeric `ValueDataSeries` only — cannot read orderbook/DOM depth, per-price footprint/cluster tables, chart drawings, custom graphics, or standalone ATAS widgets.
- One running ATAS platform at a time (ATAS Classic or ATAS X).
- Read-only observational access only — no alerts, no intrabar trigger monitoring, and no order execution.
- Returned values reflect whatever attached indicators currently store; `ValueDataSeries` stores non-nullable `decimal`, so `0` may be genuine or uninitialized (`showZeroValue` is display metadata only).

## What Changed in v1.1.0

- **Separate provisional current-value reads (`read_current_values`):**
  - Single-attempt, fast-fail snapshot at `loadedBars - 1` under one 250 ms GUI work budget with `observationStartUtc`/`observationEndUtc`, `barState: "forming"`, `isForming: true`, and explicit provisional/close-only semantics.
  - Optional `include_last_completed` (default `false`) charges both rows (`2 × totalSeries`) to the 20,000-cell cap, returns `lastCompleted: null` with reason on 1-bar charts, verifies two-pass equality on `loadedBars - 2` when available, and fails the combined request on disagreement (never backfilling missing/`0` current values).
  - Stable 1-bar revision identity (`{ index: 0, time, timeKind }`) while `CurrentBar == 1`, switching to full `Candle(0)` serialization at `CurrentBar >= 2` (forcing rediscovery on first close).
  - Final observation fence after the last candle/metadata reads catches late bar appends, recalculations, chart detaches, indicator loading changes, series replacements, and equal-count timestamp changes while allowing ordinary same-bar OHLC tick updates.
- **First-class panel awareness & visibility filtering (`list_panels`, `list_indicators`, `resolve_indicator`):**
  - Captures ordered `IPanel` layout before flattening (preserving empty panels, checking multiple `DataBridgeReader` instances before excluding readers, and throwing a retryable error classified as transient by `HistoryCollector` if an indicator appears in two panels mid-move).
  - Groups Classic/X `IsChart == true` wrappers into one logical `"Chart"` price panel; keeps `OwnScale*` price-area overlays (`OverlayOnPrice == true`) separate while reporting `isPricePanel: true` using true three-valued OR (`IsChart | OverlayOnPrice`) so partial unavailability stays `null`.
  - Adds compact `list_panels(chart_id, include_members=false)` returning `panelId`, `panelIndex` (0-based collection order), `label`, `isPricePanel`, `indicatorCount`, `totalSeriesCount`, `numericSeriesCount`, and optional short member summaries without settings/source traversal or a read-authorising revision.
  - Exposes indicator-level eye state (`ChartObject.Visible`) as nullable `visible` (without hashing display-only `Visible`, `IsHidden`, or `Collapsed` into `mappingRevision`) and adds optional intersection filters (`panel_id`, `panel_index`, `is_price_panel`, `visible`) on `list_indicators` and `resolve_indicator`.
  - Accurate `scope` reporting on both `list_indicators` and `resolve_indicator` (including type/name/settings/series constraints), full-inventory `chart.revision` parity, and explicit mixed-version filter rejection against `v1.0.1` readers.
  - Eliminated O(N²) owner/target scans in `Describe()` and `MappingHash()` (no scalar settings cache).
- **Built-in AI usage guide (`get_usage_guide`):**
  - Pure in-memory read-only tool served by `DataBridge.Host` (works even when ATAS is closed) covering `overview`, all 13 exact tool names with schema-checked call examples, multi-step `workflows` (including frozen-cutoff last-N pagination and visible-price-panel reads), and `troubleshooting`.
  - Added terse `ServerInstructions` scoping live rediscovery to live reads only.
- **Diagnostics & ergonomics:**
  - Informative cap errors on both the 20,000-cell page limit and 10,000,000-cell capture limit (showing actual bars, IDs, total series, requested cells, limit, and feasible `page_size` / max bars).
  - Added nullable `showZeroValue` display metadata on `SeriesListing` (`null` for non-numeric series).
  - Updated `DataBridge.McpProxy.exe --check` status wording to reflect completed bars + optional provisional current values.
  - Single version source updated to `1.1.0`; wire protocol (`1`), chart metadata schema (`1`), and history manifest format (`1`) unchanged.

## Compatibility & Verification Status

See [COMPATIBILITY.md](COMPATIBILITY.md) for the full compatibility table.

- Built against **ATAS Classic `8.0.17.240`** and **ATAS X `8.0.16.689`** reference assemblies (0 warnings, 0 errors across all 5 Release projects).
- Automated suite (`DataBridge.Tests`, simulated ATAS contracts + compiled Release host/proxy integration + late-mutation timing probes + distinct-series budget checks): **302 passed, 0 failed**.
- **Isolated live acceptance (`v1.0.1 -> v1.1.0` upgrade + ATAS Classic `8.0.17.240` + ATAS X `8.0.16.689`, 1,521 logged calls): Conditional pass — zero code bugs or data-integrity failures.**
  - Passed: per-user upgrade (`config.json` port preserved, all 6 binaries matched checksums, all 26 pre-existing `v1.0.1` history files byte-identical and deserialized nullable fields as `null`), offline 13-tool contract & all 13 `get_usage_guide` topics, `list_panels` (~1/10th full inventory size, `OwnScale1` kept separate with `isPricePanel: true`, empty/collapsed panels retained, duplicate-reader rejection), eye toggle (`ChartObject.Visible`) with constant `mappingRevision`, 200-bar visible-price-panel workflow, `resolve_indicator` scope, completed-bar forming-row rejection, Wilder `RSI(14)` math match (10/10 completed + current on both editions), `read_current_values` (`false`/`true`) with clean live rollovers on M5 & Renko 2, and 6 two-pass live captures (1,600 files, 800 payload pairs) verified offline.
  - **Observed `panelIndex` ordering:** `panelIndex` follows internal `ChartData.Panels` collection order (`"Chart"` at `0`, Classic `OwnScale*` overlays carrying `isPricePanel: true` at their creation index). On observed Classic `8.0.17.240` and ATAS X `8.0.16.689` charts, non-price subpanels (`isPricePanel: false`) ran bottom-to-top—so visual top-to-bottom subpanel rank ran high-to-low—though ATAS does not formally guarantee layout order as an API contract.
  - **Remaining open live edge cases (covered in automated tests where applicable):** historical crosshair RSI display, live close-only indicator, `showZeroValue=false`, live forming oscillator zero, 1-bar startup / `1->2` first close, forced mid-call rollover race, and direct drag reorder on Classic. Note that the installer checks for running ATAS across Windows sessions and may warn if ATAS is open in another session.

## Verifying Downloads on Windows

In PowerShell, run:

```powershell
Get-FileHash .\DataBridge-for-ATAS-Setup-1.1.0.exe -Algorithm SHA256
Get-FileHash .\DataBridge-for-ATAS-1.1.0-public-beta.zip -Algorithm SHA256
```

Compare each hash (case-insensitive) with `SHA256SUMS.txt` or `DataBridge-for-ATAS-1.1.0-public-beta.zip.sha256`.

## License

GNU General Public License v3.0 (GPL-3.0). See `LICENSE.txt` (or `LICENSE` in the source archive).
