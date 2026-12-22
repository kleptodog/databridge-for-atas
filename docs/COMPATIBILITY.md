# DataBridge for ATAS — Compatibility Matrix

This table separates **automated build and simulated-contract checks** from **live ATAS checks** and **isolated Windows installer checks**. Untested combinations are marked explicitly.

| Component / Environment | ATAS Build | DataBridge Version | Build Against Refs | Automated Test Suite | Live Checks (panels / eye filter / completed + current / rollover / 2-pass capture) | Notes |
| --- | --- | --- | --- | --- | --- | --- |
| **ATAS Classic** (`OFT.Platform.exe`) | `8.0.17.240` (`ATAS.Indicators.dll 8.0.17.240`) | `1.1.0` (local RC) | Compiled cleanly (`net10.0-windows`) | **302 passed, 0 failed** (simulated ATAS contracts + host/proxy integration) | **PENDING** (live v1.1.0 acceptance not yet run) | `v1.0.1` passed live completed-bar checks earlier; `v1.1.0` adds `list_panels`, `visible`/`is_price_panel` filters, `get_usage_guide`, and `read_current_values` requiring fresh live Classic acceptance. |
| **ATAS X** (`OFT.PlatformX.exe`) | `8.0.16.689` (`ATAS.Indicators.dll 8.0.16.689`) | `1.1.0` (local RC) | Compiled cleanly (`net10.0`) | **302 passed, 0 failed** (shared source suite with simulated ATAS contracts) | **PENDING** (live v1.1.0 acceptance not yet run) | Run the same live acceptance checklist independently on ATAS X. |
| **Windows Installer & Upgrade Lifecycle** | Isolated Windows 10/11 x64 account | `1.1.0` (local RC) | Inno Setup 6 compiled | N/A | **PENDING** | Test `v1.0.1 -> v1.1.0` upgrade preserving `config.json` and saved `history\`, offline `get_usage_guide`, and `v1.0.1` saved dataset readback. |
| **Other ATAS versions / macOS / Linux** | Any other | `1.1.0` | Not tested | Not tested | **UNTESTED** | Windows 10/11 x64 only. Internal reflection targets ATAS's current chart/panel internals; future ATAS updates may require updating `Shared/ChartIndicatorAccess.cs` or `Reader/ChartMetadataCapture.cs`. |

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
