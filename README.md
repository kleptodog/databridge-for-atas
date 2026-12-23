# DataBridge for ATAS

**[Online documentation](https://github.com/kleptodog/databridge-for-atas/blob/main/docs/USER_GUIDE.md)** · [Quick install](#quick-install) · [Connect your AI app](docs/CONNECTION_GUIDE.md) · [Troubleshooting](docs/CONNECTION_GUIDE.md#if-something-goes-wrong)

Ask your AI assistant about the charts you already use in **ATAS Classic** or **ATAS X**. DataBridge is a free, read-only local bridge for Windows that connects ATAS to MCP-compatible AI apps—letting you inspect completed bars, check provisional live values, discover indicators by panel or visibility, and capture verified bar history for offline analysis.

> [!IMPORTANT]
> **Which indicator values can DataBridge read?**
> DataBridge reads only the numeric values an indicator stores for each bar in an ATAS `ValueDataSeries`. Depending on the indicator's design, these may represent calculated values, signal locations, price levels or other information used to display the indicator on the chart.
>
> Indicators that do not store their calculated values in a `ValueDataSeries` may still be identified by DataBridge but may return no numeric values or a series of zeros. These zeros should not be interpreted as meaningful indicator readings.

## What it does

Add **DataBridge Reader** once per chart to cover every panel on that chart. Through 13 local MCP tools, your AI assistant can:

- **Read completed bars & indicator history** — fetch OHLC and stored per-bar numeric `ValueDataSeries` values by index or timestamp range (`read_completed_bars`, `read_completed_bars_by_time`), or run two-pass SHA-256-verified background history captures (`collect_completed_history`) that remain readable after ATAS closes. Completed-bar tools always exclude the forming bar.
- **Inspect provisional live values** — take an on-demand snapshot of the currently forming bar's latest stored OHLC and indicator values (`read_current_values`), optionally paired with the last verified completed bar side by side.
- **Discover charts, panels & visible indicators** — get compact panel summaries (`list_panels`) and filter indicators by price panel (including own-scale price overlays) or chart eye-icon visibility (`list_indicators`, `resolve_indicator`), enabling queries like *"Give me the last 200 bars of all currently visible indicators on the price panel."*
- **Self-orient with a built-in AI guide** — query `get_usage_guide` at any time (even when ATAS is closed) for tool parameters, workflow recipes, and troubleshooting rules.

**What it does not do:** DataBridge is strictly read-only. It cannot read order book depth (DOM), footprint tables, chart drawings, or standalone widgets, and it cannot send alerts or place, modify, or cancel orders.

## Quick install

**Windows 10 or 11 (64-bit)** · [Download latest beta release (`v1.1.0`)](https://github.com/kleptodog/databridge-for-atas/releases/tag/v1.1.0)

**Installation path** — Keep the default folder. The installer copies the reader to ATAS for your Windows account. No Python, Node.js or build tools are required.

### Steps

1. **Download and check the installer above.** The beta installer is unsigned. Open PowerShell in the download folder and compare the result with the installer entry in `SHA256SUMS.txt`. Continue only if they match.

   ```powershell
   Get-FileHash .\DataBridge-for-ATAS-Setup-1.1.0.exe -Algorithm SHA256
   ```

2. **Close ATAS and run the installer.** If it asks for **ASP.NET Core Runtime 10**, install the Windows x64 version from Microsoft, then select **Re-check**.
3. **Register one chart.** Open ATAS Classic or ATAS X, load a chart with a numeric indicator such as **RSI(14)**, then choose **Indicators → Diagnostics → DataBridge Reader**. Add it once to each chart you want to share. The reader has no visible plot.
4. **Connect your AI app.** Copy the [one-time setup prompt](docs/CONNECTION_GUIDE.md#step-2-connect-your-ai-app-one-time-setup) into your local AI app. Follow its instructions to reload or restart if needed. No API key is required for DataBridge.
5. **Test the connection.** Check the privacy note below, then paste this into your AI app.

> **Privacy:** The reader can access hidden numeric series and exposed indicator settings on registered charts. DataBridge runs locally, but your AI app may send results to a cloud provider. Check your app’s privacy settings and your data provider’s terms before requesting chart data.

```text
Use DataBridge for ATAS to list my connected charts and show the instrument and chart type for each.
Let me choose a chart, then list its indicators. Once I choose one, show the last three
completed bars with the time, closing price and indicator value. Exclude the forming bar.
```

**Chart missing?** Open **Start → DataBridge for ATAS → DataBridge for ATAS - Status & Setup Check**. Check that the host is running and the chart has a reader attached.

## Documentation

- [**docs/CONNECTION_GUIDE.md**](docs/CONNECTION_GUIDE.md) — Copy the setup prompt, connect your AI app and try your first indicator query.
- [**docs/USER_GUIDE.md**](docs/USER_GUIDE.md) — Learn how completed bars, current-value snapshots, panels, saved history and privacy settings work.
- [**docs/PILOT_CHECKLIST.md**](docs/PILOT_CHECKLIST.md) — Compare readings with your ATAS chart and check both the forming-bar boundary and new v1.1 features.
- [**docs/COMPATIBILITY.md**](docs/COMPATIBILITY.md) — See which ATAS builds were tested and what live checks remain pending.
- [**docs/RELEASE_NOTES_v1.1.0.md**](docs/RELEASE_NOTES_v1.1.0.md) — Review v1.1.0 additions, compatibility notes and known limitations.
- [**Building from source**](#building-from-source) — Set up the .NET SDK and compile the readers or the full installer.

## Requirements

- **Windows 10 or 11** (x64).
- **ATAS Classic or ATAS X** installed on the same PC. Run one edition at a time.
- [**Microsoft ASP.NET Core Runtime 10**](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) for Windows x64. The .NET Desktop Runtime alone is insufficient.
- **A local AI app that supports MCP**, such as Codex, Claude Code, Antigravity, Kimi Code, Cursor or Claude Desktop. A browser-only chat cannot launch the local DataBridge program.

## License

GNU General Public License v3.0 (GPL-3.0) — see [LICENSE](LICENSE).

You can use, modify and share DataBridge under the terms of the GPL. This is an independent community project. ATAS does not endorse or support it.

---

## Technical reference

DataBridge uses same-user Windows named pipes and an authenticated loopback HTTP endpoint (`127.0.0.1`). The Classic and X readers (`DataBridge.AtasReader.dll` and `DataBridge.AtasReaderX.dll`) share one background host (`DataBridge.Host.exe`). Your AI app connects through the local stdio proxy (`DataBridge.McpProxy.exe`). DataBridge has no cloud relay or telemetry.

| Task | MCP tools |
| --- | --- |
| Learn usage & examples | `get_usage_guide` |
| Find charts, panels and indicators | `list_charts`, `list_panels`, `list_indicators`, `resolve_indicator` |
| Read completed bars | `read_completed_bars`, `read_completed_bars_by_time` |
| Read provisional current values | `read_current_values` |
| Capture and read history | `collect_completed_history`, `get_history_collection`, `list_history_collections`, `cancel_history_collection`, `read_collected_bars` |

The reader supports per-bar numeric `ValueDataSeries`. Saved captures remain under `%LOCALAPPDATA%\DataBridge\ATAS\history\` after ATAS closes. Keep `%LOCALAPPDATA%\DataBridge\ATAS\config.json`, credentials, tokens, account numbers and full chart exports private.

## Building from Source

ATAS's proprietary assemblies (`ATAS.Indicators.dll`, `Utils.Common.dll`, `OFT.Rendering.dll`) are **never** committed or redistributed. `Reader` and `ReaderX` mark them `<Private>false</Private>` and build against your own local ATAS installation.

Requirements:
- `.NET 10 SDK`
- **Both** ATAS Classic (`C:\Program Files (x86)\ATAS Platform`) **and** ATAS X (`C:\Program Files\ATAS X`) to run the full release script (`build-release.ps1` builds **both** `Reader` and `ReaderX`). *End users installing the release only need their chosen platform, and developers building a single reader project directly (`dotnet build Reader\Reader.csproj` or `dotnet build ReaderX\ReaderX.csproj`) only need that platform.*
- [Inno Setup 6](https://jrsoftware.org/isinfo.php) to compile `dist\DataBridge-for-ATAS-Setup-1.1.0.exe` (the full release build requires `ISCC.exe` so a stale installer can never be packaged).

```powershell
# Run full build, automated test suite, framework-dependent staging, Inno Setup compile,
# source/beta ZIP packaging, and automated privacy scan:
powershell -NoProfile -ExecutionPolicy Bypass -File .\build-release.ps1

# Build a single reader project when only one ATAS edition is installed:
dotnet build Reader\Reader.csproj -c Release -p:AtasDir="D:\ATAS Platform"
dotnet build ReaderX\ReaderX.csproj -c Release -p:AtasDir="D:\ATAS X"
```

Outputs are staged framework-dependent (`--no-self-contained -r win-x64`) into `dist\stage\`, with Release symbols excluded and source paths mapped to a neutral prefix. Recipient files, the matching GPL source archive, public-beta ZIP, and SHA-256 checksums are written under `dist\`.

## Disclaimer

- **Internal reflection:** To read existing attached chart indicators without recreating them, the reader accesses undocumented ATAS internals (`ChartCore`, `Data.Panels`, `IPanel.Indicators`). Future ATAS platform updates may require updating `Shared/ChartIndicatorAccess.cs` or `Reader/ChartMetadataCapture.cs`.
- **Observational reads only:** Returned values reflect whatever each indicator currently stores; indicators may recalculate or repaint historical values. No warranty is provided — see [LICENSE](LICENSE).

## Out of Scope

Continuous intrabar entry-trigger monitoring, alerts, order placement/modification/cancellation, and non-numeric data (orderbook/DOM depth, per-price footprint tables, drawings, standalone widgets) are outside the scope of DataBridge for ATAS.
