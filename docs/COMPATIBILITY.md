# DataBridge for ATAS — Compatibility Matrix

This table separates **automated build and simulated-contract checks** from **live ATAS checks** and **isolated Windows installer checks**. Untested combinations are marked explicitly.

| Component / Environment | ATAS Build | DataBridge Version | Build Against Refs | Automated Test Suite | Live Checks (3 bars / forming-bar / transition / 2-pass capture) | Notes |
| --- | --- | --- | --- | --- | --- | --- |
| **ATAS Classic** (`OFT.Platform.exe`) | `8.0.17.240` (`ATAS.Indicators.dll 8.0.17.240`) | `1.0.1` (public beta candidate) | Compiled cleanly (`net10.0-windows`) | **197 passed, 0 failed** (simulated ATAS contracts + host/proxy integration) | **PENDING** (not yet run live on `1.0.1`) | Verify 3 completed bars against chart, forming-bar rejection, next-bar transition, and small two-pass capture with offline readback. |
| **ATAS X** (`OFT.PlatformX.exe`) | `8.0.16.689` (`ATAS.Indicators.dll 8.0.16.689`) | `1.0.1` (public beta candidate) | Compiled cleanly (`net10.0`) | **197 passed, 0 failed** (shared source suite with simulated ATAS contracts) | **PENDING** (not yet run live on `1.0.1`) | Same four live checks pending; pilot feedback may cover additional ATAS X builds. |
| **Windows Installer & Lifecycle** | Isolated Windows 10/11 x64 account | `1.0.1` (public beta candidate) | Inno Setup 6 compiled | N/A | **PENDING** | Re-check fresh install, status screen, onboarding prompts, v1.0.0 → v1.0.1 upgrade preserving settings & saved `history\`, restart/autostart, and uninstall. |
| **Other ATAS versions / macOS / Linux** | Any other | `1.0.1` | Not tested | Not tested | **UNTESTED** | Windows 10/11 x64 only. Internal reflection targets ATAS's current chart/panel internals; future ATAS updates may require updating `Shared/ChartIndicatorAccess.cs` or `Reader/ChartMetadataCapture.cs`. |

## Automated vs. Live Evidence

- **Automated checks** exercise `DataBridge.Host`, `DataBridge.McpProxy`, `HistoryCollector`, `TimeSelection`, `IndicatorSettings`, `ChartMetadataCapture`, and `DataBridgeReader` using **simulated ATAS contracts** plus compiled host/proxy HTTP and stdio integration. They do **not** replace live verification inside ATAS Classic or ATAS X.
- **Required live checklist per ATAS edition (Classic and X separately):**
  1. Compare **three completed bars** (bar index, recorded time, close, and a numeric indicator value such as `RSI(14)`) directly against the ATAS chart.
  2. Confirm **forming-bar rejection** (requesting the active forming bar returns an error/unavailable notice rather than provisional data).
  3. Confirm **transition to the next bar** (once a new bar begins, the previously forming bar becomes readable).
  4. Run a **small two-pass history capture** (`collect_completed_history`) and verify **offline readback** (`read_collected_bars`).

## Runtime Requirement

- End users require **Microsoft ASP.NET Core Runtime 10 (Windows x64)** (not bundled so Microsoft keeps it patched). No `.NET` SDK, Python, or Node.js is required.
- Building from source via `build-release.ps1` builds **both** `Reader` and `ReaderX`, so it requires **both** ATAS Classic and ATAS X installations locally plus the `.NET 10 SDK` and Inno Setup 6.
