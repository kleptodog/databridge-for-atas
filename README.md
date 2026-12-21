# DataBridge for ATAS

A free, open-source, read-only local MCP service that gives compatible AI applications access to **completed bars/bricks and stored numeric indicator values** from your existing ATAS Classic or ATAS X charts.

> **Data mode: Completed bars &amp; per-bar numeric series only.**
> This release excludes the currently forming candle/bar and only reads indicators that attach numeric `ValueDataSeries` values to individual candles (it cannot currently read orderbook/DOM depth, per-price footprint tables, drawings, or standalone widgets). It does not monitor intrabar entry triggers, send alerts, or place/modify/cancel orders.

---

## Key Features

- **Reads existing indicators directly** — open your chart's **Indicators** window and add the **DataBridge Reader** indicator (**Indicators → Diagnostics → DataBridge Reader**) once per chart; it covers all panels on that chart with no visible plot and does not recreate, clone, or modify your attached indicators.
- **ATAS Classic & ATAS X** — separate builds (`DataBridge.AtasReader.dll` / `DataBridge.AtasReaderX.dll`) sharing one local background host (one running platform at a time).
- **Localhost-only & private** — communicates over same-user Windows named pipes and an authenticated loopback HTTP endpoint (`127.0.0.1`). No cloud relay, no telemetry, no account/credential traversal.
- **Pure `.NET 10` (no Python, Node, or `.NET` SDK required)** — includes a persistent background host (`DataBridge.Host.exe`) and a lightweight stdio MCP proxy (`DataBridge.McpProxy.exe`).
- **10 MCP tools:**
  - Discovery & resolution: `list_charts`, `list_indicators`, `resolve_indicator`
  - Live completed reads: `read_completed_bars`, `read_completed_bars_by_time`
  - Verified two-pass local history capture & offline reads: `collect_completed_history`, `get_history_collection`, `list_history_collections`, `cancel_history_collection`, `read_collected_bars`

## Prerequisites

- **Windows 10 / 11 (x64)**
- **ATAS Classic** and/or **ATAS X**
- **[Microsoft ASP.NET Core Runtime 10 (Windows x64)](https://dotnet.microsoft.com/en-us/download/dotnet/10.0)** — **not bundled** so Microsoft keeps it updated with security patches. The installer checks for this runtime automatically and guides you to Microsoft's official download page if it is missing. *(ATAS typically installs the .NET Desktop Runtime, which does not include ASP.NET Core.)*
- **Any local AI application or coding/analysis agent** installed on your Windows PC that supports local MCP tools / local program execution (not limited to a specific vendor — examples include Codex, Claude Code, Antigravity, Kimi Code, Cursor, Claude Desktop, and similar local tools). Cloud-hosted AI services accessed only through a web browser (e.g., ChatGPT, Gemini, or Claude in a standard browser) cannot connect to local PC programs.

No `.NET` SDK, Python, or Node.js is required to use the installer.

## Quick Start

1. Download `DataBridge-for-ATAS-Setup-1.0.0.exe` and verify its SHA-256 checksum against `SHA256SUMS.txt` from the GitHub Release.
2. Close ATAS and run the installer (per-user install, no admin required for the app itself).
3. Open ATAS Classic or ATAS X, load a chart, open the chart's **Indicators** window, and add the **DataBridge Reader** indicator (**Indicators → Diagnostics → DataBridge Reader**) once to each chart you want accessible. This indicator is what registers the chart with the DataBridge service — without it attached, a chart will not be registered or visible.
4. Connect your AI client using [docs/CONNECTION_GUIDE.md](docs/CONNECTION_GUIDE.md) (no token needs to be copied into client configs).
5. Run **Start Menu → DataBridge for ATAS → Status & Setup Check** to confirm the host is running and your chart is visible.

### Documentation

- [User Guide](docs/USER_GUIDE.md) — completed-bar semantics, platform switching, repainting caveats, troubleshooting, uninstall.
- [Connection Guide](docs/CONNECTION_GUIDE.md) — copy-paste MCP config snippets for Claude Desktop, Cursor, Antigravity, Kimi Code, and Codex.
- [First Verification Checklist](docs/PILOT_CHECKLIST.md) — step-by-step checks for verifying completed readings and forming-bar rejection.

## Building from Source

ATAS's proprietary assemblies (`ATAS.Indicators.dll`, `Utils.Common.dll`, `OFT.Rendering.dll`) are **never** committed or redistributed. `Reader` and `ReaderX` mark them `<Private>false</Private>` and build against your own local ATAS installation.

Requirements:
- `.NET 10 SDK`
- Local installation of ATAS Classic (`C:\Program Files (x86)\ATAS Platform`) and/or ATAS X (`C:\Program Files\ATAS X`)
- Optional: [Inno Setup 6](https://jrsoftware.org/isinfo.php) to compile `dist\DataBridge-for-ATAS-Setup-1.0.0.exe`

```powershell
# Run full build, automated test suite, framework-dependent staging, and (if installed) Inno Setup compile:
powershell -NoProfile -ExecutionPolicy Bypass -File .\build-release.ps1

# Override non-default ATAS paths if needed:
dotnet build Reader\Reader.csproj -c Release -p:AtasDir="D:\ATAS Platform"
dotnet build ReaderX\ReaderX.csproj -c Release -p:AtasDir="D:\ATAS X"
```

Outputs are staged framework-dependent (`--no-self-contained -r win-x64`) into `dist\stage\`, with SHA-256 checksums written to `dist\SHA256SUMS.txt`.

## Disclaimer

- **Independent, unofficial community project.** DataBridge for ATAS is **not** affiliated with, endorsed by, or supported by ATAS.
- **Internal reflection:** To read existing attached chart indicators without recreating them, the reader accesses undocumented ATAS internals (`ChartCore`, `Data.Panels`, `IPanel.Indicators`). Future ATAS platform updates may require updating `Shared/ChartIndicatorAccess.cs` or `Reader/ChartMetadataCapture.cs`.
- **Observational reads only:** Returned values reflect whatever each indicator currently stores; indicators may recalculate or repaint historical values. No warranty is provided — see [LICENSE](LICENSE).

## Planned Future Scope

A future release may add on-demand snapshots of the forming candle's currently stored numeric values, explicitly labelled provisional with a capture timestamp. Continuous entry-trigger monitoring, alerts, and order execution are permanently out of scope.

## License

Licensed under the **GNU General Public License v3.0 (GPL-3.0)** — see [LICENSE](LICENSE) for the full text. You are free to use, share, and modify this software, provided that distributed modifications are also made available under GPL-3.0.
