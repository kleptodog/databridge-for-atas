# DataBridge for ATAS — Compatibility Matrix

This table separates **automated build and simulated-contract checks** from **live ATAS checks** and **isolated Windows installer checks**. Untested combinations are marked explicitly.

| Component / Environment | ATAS Build | DataBridge Version | Build Against Refs | Automated Test Suite | Live Checks (panels / eye filter / completed + current / rollover / 2-pass capture) | Notes |
| --- | --- | --- | --- | --- | --- | --- |
| **ATAS Classic** (`OFT.Platform.exe`) | `8.0.17.240` (`ATAS.Indicators.dll 8.0.17.240`) | `1.1.0` | Compiled cleanly (`net10.0-windows`) | **302 passed, 0 failed** (simulated ATAS contracts + host/proxy integration) | **Conditional pass** (live M5 & Renko 2 tested on isolated account) | Passed: `list_panels`, `OwnScale1`, eye toggle with constant `mappingRevision`, 200-bar visible-price read, `resolve_indicator` scope, duplicate-reader rejection, completed-bar boundary, Wilder `RSI(14)` math match, `read_current_values` (`false`/`true`) & live rollovers, 2 two-pass captures + offline readback. Open: historical crosshair RSI display, live close-only indicator, `showZeroValue=false`, 1-bar startup / `1->2` first close, forced mid-call rollover race, direct drag reorder. |
| **ATAS X** (`OFT.PlatformX.exe`) | `8.0.16.689` (`ATAS.Indicators.dll 8.0.16.689`) | `1.1.0` | Compiled cleanly (`net10.0`) | **302 passed, 0 failed** (shared source suite with simulated ATAS contracts) | **Conditional pass** (live M5 & Renko 2 tested on isolated account) | Same live checks passed plus direct drag reorder and 4 two-pass captures + offline readback. Open: historical crosshair RSI display, live close-only indicator, `showZeroValue=false`, live oscillator zero on forming bar, 1-bar startup / `1->2` first close, forced mid-call rollover race. |
| **Windows Installer & Upgrade Lifecycle** | Isolated Windows 11 x64 account | `1.1.0` | Inno Setup 6 compiled | N/A | **Pass (`v1.0.1 -> v1.1.0` upgrade)** | Silent per-user upgrade exited `0`; port preserved; all 6 installed binaries matched `SHA256SUMS.txt`; all 26 pre-existing `v1.0.1` history files byte-identical and deserialized new nullable fields as `null`; offline 13-tool contract & all 13 `get_usage_guide` topics passed. Note: installer checks for running ATAS across Windows sessions and may warn if ATAS is open in another session. |
| **Other ATAS versions / macOS / Linux** | Any other | `1.1.0` | Not tested | Not tested | **UNTESTED** | Windows 10/11 x64 only. Internal reflection targets ATAS's current chart/panel internals; future ATAS updates may require updating `Shared/ChartIndicatorAccess.cs` or `Reader/ChartMetadataCapture.cs`. |

## Live Finding — `panelIndex` Order

- Live testing on both **ATAS Classic `8.0.17.240`** and **ATAS X `8.0.16.689`** showed that `panelIndex` follows internal `ChartData.Panels` collection order (0-based, with `"Chart"` grouped at `0` and Classic `OwnScale*` price overlays carrying `isPricePanel: true` at their creation index). On observed charts across both editions (including after panel moves, recreations, and X drag-reorders), non-price subpanels (`isPricePanel: false`) ran bottom-to-top—so visual top-to-bottom subpanel rank ran high-to-low—though ATAS does not formally guarantee layout order as an API contract.

## Automated vs. Live Evidence

- **Automated checks** exercise `DataBridge.Host`, `DataBridge.McpProxy`, `HistoryCollector`, `TimeSelection`, `IndicatorSettings`, `ChartMetadataCapture`, `UsageGuide`, and `DataBridgeReader` using **simulated ATAS contracts** plus compiled Release host/proxy HTTP and stdio integration (including controlled late-mutation timing probes and 10,000/10,001 distinct-series budget checks). They do **not** replace live verification inside ATAS Classic or ATAS X.
- **Required live acceptance checks per ATAS edition (Classic and X separately):**
  1. Offline `get_usage_guide` (with ATAS closed): `overview`, `workflows`, `troubleshooting`, and all 13 exact tool-name topics.
  2. Panel layout (`list_panels` compact/members): grouped `"Chart"` price panel, `OwnScale` price overlays (Classic), empty/collapsed panels, reorder/move/delete-recreate, moved reader, and `>1` reader rejection.
  3. Eye toggle (`ChartObject.Visible`) + 200-bar visible-price-panel workflow (`is_price_panel: true, visible: true`), verifying `mappingRevision` does not change when toggling visibility.
  4. `read_current_values` (`include_last_completed: false` and `true`) on both a time-based chart and a non-time chart (quiet + active tape, close-only indicator, genuine `0`, short series, live rollover, and 1-bar first close where reproducible).
  5. Confirm `read_completed_bars` / `read_completed_bars_by_time` still exclude the forming bar (`loadedBars - 1`).
  6. Separate cold-start vs warm GUI/end-to-end timings and response byte sizes (`list_panels` vs `list_indicators`).
  7. Two-pass `collect_completed_history` regression + untouched `v1.0.1` dataset offline readback.

## Mixed-Version Notes

- `Wire.Version` (`1`), `HistoryManifest.FormatVersion` (`1`), and `ChartMetadata.SchemaVersion` (`1`) remain unchanged.
- All new `IndicatorListing`, `PanelMemberSummary`, and `SeriesListing` fields are nullable so untouched `v1.0.1` saved datasets deserialize missing fields as `null`, never `0` or `false`.
- A `v1.1.0` host sending `panel_id`, `panel_index`, `is_price_panel`, or `visible` filters (or calling `list_panels` / `read_current_values`) against an older `v1.0.1` reader fails cleanly with an upgrade message instead of returning unfiltered or unsupported results.

## Runtime Requirement

- End users require **Microsoft ASP.NET Core Runtime 10 (Windows x64)** (not bundled so Microsoft keeps it patched). No `.NET` SDK, Python, or Node.js is required.
- Building from source via `build-release.ps1` builds **both** `Reader` and `ReaderX`, so it requires **both** ATAS Classic and ATAS X installations locally plus the `.NET 10 SDK` and Inno Setup 6.
