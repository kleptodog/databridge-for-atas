# DataBridge for ATAS

Ask your AI assistant about the charts you already use in **ATAS Classic** or **ATAS X**. DataBridge is a free, read-only bridge that runs on your Windows PC and connects ATAS to AI apps through the Model Context Protocol (MCP).

## What it does

- **DataBridge Reader** reads completed candles and Renko bricks from your chart, along with the numeric values your indicators already store. One reader covers every panel on that chart.
- **Your AI assistant** can list charts and indicators, look up a time range, or answer questions like “What was RSI(14) at the close of each of the last five bricks?”
- **History capture** saves completed bars and indicator values on your PC. DataBridge reads the selected history twice and checks that both passes match, so you can analyse the saved copy after closing ATAS.

DataBridge excludes the forming bar. It cannot read order book depth, footprint tables, drawings or standalone widgets. It cannot send alerts or place, change or cancel orders.

## Quick install

**Windows 10 or 11 (64-bit)** · [Download the v1.0.1 beta installer](https://github.com/kleptodog/databridge-for-atas/releases/download/v1.0.1/DataBridge-for-ATAS-Setup-1.0.1.exe) · [Full beta ZIP, checksums and release notes](https://github.com/kleptodog/databridge-for-atas/releases/tag/v1.0.1)

**Installation path** — Keep the default folder. The installer copies the reader to ATAS for your Windows account. No Python, Node.js or build tools are required.

### Steps

1. **Download and check the installer above.** The beta installer is unsigned. Open PowerShell in the download folder and compare the result with the installer entry in [SHA256SUMS.txt](https://github.com/kleptodog/databridge-for-atas/releases/download/v1.0.1/SHA256SUMS.txt). Continue only if they match.

   ```powershell
   Get-FileHash .\DataBridge-for-ATAS-Setup-1.0.1.exe -Algorithm SHA256
   ```

2. **Close ATAS and run the installer.** If it asks for **ASP.NET Core Runtime 10**, install the Windows x64 version from Microsoft, then select **Re-check**.
3. **Register one chart.** Open ATAS Classic or ATAS X, load a chart with a numeric indicator such as **RSI(14)**, then choose **Indicators → Diagnostics → DataBridge Reader**. Add it once to each chart you want to share. The reader has no visible plot.
4. **Connect your AI app.** Copy the [one-time setup prompt](docs/CONNECTION_GUIDE.md#step-2-connect-your-ai-app-one-time-setup) into your local AI app. Follow its instructions to reload or restart if needed. No API key is required for DataBridge.
5. **Test the connection.** Check the privacy note below, then paste this into your AI app.

> **Privacy:** The reader can access hidden numeric series and exposed indicator settings on registered charts. DataBridge runs locally, but your AI app may send results to a cloud provider. Check your app’s privacy settings and your data provider’s terms before requesting chart data.

```text
Use DataBridge for ATAS to list my connected charts and their timeframes or brick sizes.
Let me choose a chart, then list its indicators. Once I choose one, show the last three
completed bars with the time, closing price and indicator value. Exclude the forming bar.
```

**Chart missing?** Open **Start → DataBridge for ATAS → DataBridge for ATAS - Status & Setup Check**. Check that the host is running and the chart has a reader attached.

## Documentation

- [**docs/CONNECTION_GUIDE.md**](docs/CONNECTION_GUIDE.md) — Copy the setup prompt, connect your AI app and try your first indicator query.
- [**docs/USER_GUIDE.md**](docs/USER_GUIDE.md) — Learn how completed bars, saved history and privacy settings work.
- [**docs/PILOT_CHECKLIST.md**](docs/PILOT_CHECKLIST.md) — Compare readings with your ATAS chart and check that the forming bar is excluded.
- [**docs/COMPATIBILITY.md**](docs/COMPATIBILITY.md) — See which ATAS builds were tested. The [beta release notes on GitHub](https://github.com/kleptodog/databridge-for-atas/releases/tag/v1.0.1) include the later live test results.
- [**docs/RELEASE_NOTES_v1.0.1.md**](docs/RELEASE_NOTES_v1.0.1.md) — Review installer changes, upgrade notes and known limitations.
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
| Find charts and indicators | `list_charts`, `list_indicators`, `resolve_indicator` |
| Read completed bars | `read_completed_bars`, `read_completed_bars_by_time` |
| Capture and read history | `collect_completed_history`, `get_history_collection`, `list_history_collections`, `cancel_history_collection`, `read_collected_bars` |

The reader supports per-bar numeric `ValueDataSeries`. Saved captures remain under `%LOCALAPPDATA%\DataBridge\ATAS\history\` after ATAS closes. Keep `%LOCALAPPDATA%\DataBridge\ATAS\config.json`, credentials, tokens, account numbers and full chart exports private.

## Building from Source

ATAS's proprietary assemblies (`ATAS.Indicators.dll`, `Utils.Common.dll`, `OFT.Rendering.dll`) are **never** committed or redistributed. `Reader` and `ReaderX` mark them `<Private>false</Private>` and build against your own local ATAS installation.

Requirements:
- `.NET 10 SDK`
- **Both** ATAS Classic (`C:\Program Files (x86)\ATAS Platform`) **and** ATAS X (`C:\Program Files\ATAS X`) to run the full release script (`build-release.ps1` builds **both** `Reader` and `ReaderX`). *End users installing the release only need their chosen platform, and developers building a single reader project directly (`dotnet build Reader\Reader.csproj` or `dotnet build ReaderX\ReaderX.csproj`) only need that platform.*
- [Inno Setup 6](https://jrsoftware.org/isinfo.php) to compile `dist\DataBridge-for-ATAS-Setup-1.0.1.exe` (the full release build requires `ISCC.exe` so a stale installer can never be packaged).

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

## Planned Future Scope

A future release may add on-demand snapshots of the forming candle's currently stored numeric values, explicitly labelled provisional with a capture timestamp. Continuous entry-trigger monitoring, alerts, and order execution are permanently out of scope.
