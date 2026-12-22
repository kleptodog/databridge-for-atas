# DataBridge for ATAS — Pilot Tester Checklist (v1.1.0)

Follow these six parts in order. Total time is usually about 10–15 minutes.

> **Reminder:** Completed-bar tools (`read_completed_bars`, `read_completed_bars_by_time`, `collect_completed_history`) strictly exclude the forming bar. The separate `read_current_values` tool returns an explicitly provisional snapshot of the forming bar's latest stored values. DataBridge cannot monitor intrabar triggers or place orders.

---

## Part 1 — Before You Install

- [ ] Confirm you already have **any local AI application or coding/analysis agent installed and signed in on this Windows PC that supports local MCP tools / local program execution** — not limited to a specific vendor (examples include **Codex**, **Claude Code**, **Antigravity**, **Kimi Code**, **Cursor**, **Claude Desktop**, and similar local MCP-capable tools).
  - *Cloud-hosted AI services accessed only through a web browser with no local PC capabilities (for example, ChatGPT, Gemini, or Claude in a standard web browser) will not work.*
- [ ] **Close ATAS Classic and ATAS X** before running the installer.

---

## Part 2 — Install & Verify Locally

- [ ] Run `DataBridge-for-ATAS-Setup-1.1.0.exe`.
  - If prompted for **Microsoft ASP.NET Core Runtime 10 (Windows x64)**, click **Download from Microsoft**, install it, then click **Re-check**.
  - No `.NET` SDK, Python, or Node.js is required.
- [ ] Leave the finish-screen options ticked (or open **Start Menu → DataBridge for ATAS → DataBridge for ATAS - Status & Setup Check** afterwards) and confirm:
  - `Service:` reports **`RUNNING (v1.1.0 ...)`**
  - Your ATAS edition's indicator DLL (`DataBridge Reader` for **ATAS Classic** or **ATAS X**) reports **`Installed`**

---

## Part 3 — Prepare a Chart in ATAS (Connection Guide Step 1)

- [ ] Open **one** ATAS platform (Classic or X).
- [ ] Load a quiet chart (or a longer timeframe) with a simple numeric indicator such as `RSI(14)` so you have time to compare values.
- [ ] Open the chart's **Indicators** window and add the **DataBridge Reader** indicator (**Indicators → Diagnostics → DataBridge Reader**) once to that chart. **This indicator is what registers the chart with the DataBridge service** — without it attached, the chart will not be registered or visible. It has no visible plot, and one instance covers **all panels** on that chart (including **hidden numeric series** and **exposed public scalar indicator settings**).
- [ ] Re-run **Start Menu → DataBridge for ATAS → DataBridge for ATAS - Status & Setup Check** and confirm your chart now appears under **Connected ATAS charts**.

---

## Part 4 — Connect Your AI App Once (Connection Guide Step 2)

- [ ] Open **Start Menu → DataBridge for ATAS → DataBridge for ATAS - Connection Guide** (this opens `CONNECTION_GUIDE.html` in your web browser).
- [ ] Under **Step 2**, click **Copy Setup Prompt** and paste it into your local AI app.
- [ ] Let your AI app register `databridge_atas` (or follow the simple step-by-step instructions it gives you if it cannot edit its own config file directly, such as Claude Desktop).
- [ ] **Wait 10–15 seconds** after it finishes (or reload / restart / start a new chat if it asks you to) before moving to Part 5 — MCP clients need a few seconds to register a newly added server.

---

## Part 5 — Verify Completed Bars, Panels, Usage Guide & Current Values (Connection Guide Step 3)

- [ ] **Privacy check before requesting chart data:** DataBridge runs locally and passes the chart data you request to your connected AI application. DataBridge itself has no cloud relay or telemetry, but your AI application may send tool results to a cloud provider for processing. Check your AI app's privacy settings and your data provider's terms before sharing chart data. Saved captures remain on disk after ATAS closes.
- [ ] In the **Connection Guide**, under **Step 3**, click **Copy First Test Prompt** and paste it into your AI app.
- [ ] Choose your chart when asked and let it show the **last 3 completed bars** (bar index, recorded time, close, and `RSI(14)`).
- [ ] Compare one returned row against the same candle in ATAS using the crosshair:
  - Match by **bar position and close** as well as time (multiple Renko bricks can share the same timestamp).
  - Confirm `RSI(14)` matches to the precision displayed in ATAS.
- [ ] Confirm `read_completed_bars` **rejects** the currently forming bar (`loadedBars - 1`).
- [ ] Once a **new bar begins** in ATAS, ask again for the latest completed bar and confirm the bar that was just forming is now readable.
- [ ] *(New in v1.1.0)* Ask your AI app to:
  - Call `list_panels` to show the chart's panels and series counts.
  - List only visible price-panel indicators (`is_price_panel: true, visible: true`), then toggle an indicator's eye icon and re-check.
  - Call `read_current_values` (with `include_last_completed: true`) and confirm the response labels the forming bar as provisional alongside the last completed bar.
  - Call `get_usage_guide` (works even when ATAS is closed).

---

## Part 6 — Sign-In Autostart, Everyday Use & Feedback

- [ ] At your next Windows sign-out / sign-in (or reboot), reopen ATAS and your AI app and ask: *"Use DataBridge for ATAS to list my connected charts."*
  - Confirm it works **without** starting DataBridge manually and **without** re-running the Step 2 Setup Prompt (DataBridge starts automatically with Windows, and `databridge_atas` stays registered).
- [ ] Send back quick feedback covering:
  1. Your Windows version, ATAS edition (Classic or X) & build number, and which AI app you used.
  2. Roughly how long setup took and whether you needed any extra download (such as ASP.NET Core Runtime 10).
  3. Whether completed-bar values matched ATAS, whether `read_completed_bars` excluded the forming bar, whether `read_current_values` and `list_panels` behaved as expected, and whether autostart worked after signing back in.
  4. Any confusing step or exact error message (include version `1.1.0` and which part/step you were on).
  5. The first useful question you asked about your own chart.

> **Privacy note:** Never share `%LOCALAPPDATA%\DataBridge\ATAS\config.json`, access tokens, credentials, account numbers, or full chart exports when sending feedback.
