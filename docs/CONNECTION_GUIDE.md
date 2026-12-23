# DataBridge for ATAS — Connection Guide

[Online documentation](https://github.com/kleptodog/databridge-for-atas/blob/main/docs/USER_GUIDE.md) · [Setup prompt](#step-2-connect-your-ai-app-one-time-setup) · [Test the connection](#step-3-test-the-connection) · [Troubleshooting](#if-something-goes-wrong)

You don't need to edit configuration files by hand. Once **DataBridge for ATAS** is installed on your PC, follow the three steps below once to connect your AI app.

---

## Before You Start: What Kind of AI Tool Do You Need?

DataBridge for ATAS is **not tied to a single vendor or fixed list of apps**. It works with **any local AI application or coding/analysis agent installed on your Windows PC that supports local MCP tools / local program execution** — already installed and signed in. Examples of this type of tool include:

- **Codex**
- **Claude Code**
- **Antigravity**
- **Kimi Code**
- **Cursor**
- **Claude Desktop**
- *(and other similar local MCP-capable tools)*

> **Cloud-hosted web chats will not work.** AI services hosted elsewhere and accessed only through a web browser with no local PC capabilities — for example, **ChatGPT, Gemini, or Claude in a standard web browser** — cannot run or reach programs on your local PC.

---

## Step 1: Prepare a Chart in ATAS

1. Open **ATAS Classic** or **ATAS X** (one platform at a time).
2. Load a quiet chart (or a longer timeframe) and add a simple numeric indicator to test with, such as **`RSI(14)`**.
3. Open the chart's **Indicators** window and add the **DataBridge Reader** indicator (**Indicators → Diagnostics → DataBridge Reader**) once to that chart.

> **Important:** The **DataBridge Reader** indicator is what registers the chart with the DataBridge service. Without it attached, a chart will **not** be registered or visible to your AI app. It has no visible plot, and one instance covers **all panels** on that chart — including **hidden numeric series** and **exposed public scalar indicator settings**.

---

## Step 2: Connect Your AI App (One-Time Setup)

Open your local AI app on this PC and paste the prompt below. It will find DataBridge for ATAS, connect itself (or guide you step-by-step if it cannot edit its own settings), and leave your existing tools untouched.

```text
Please connect yourself to DataBridge for ATAS, which I have installed on this Windows PC.

It is a read-only local stdio MCP service for reading completed ATAS bars/bricks, panel layouts, optional provisional current-bar values, and stored numeric indicator values. No API key or bearer token is needed in the MCP configuration.

The proxy executable is installed at:
%LOCALAPPDATA%\Programs\DataBridge for ATAS\DataBridge.McpProxy.exe

Please:
1. Expand %LOCALAPPDATA% to my actual Windows path and verify that DataBridge.McpProxy.exe exists there.
2. Optionally run "DataBridge.McpProxy.exe --print-config" or "DataBridge.McpProxy.exe --check" to inspect the exact configuration and confirm the host and charts are reachable.
3. If you can edit your own MCP configuration on this PC (for example Codex, Claude Code, Antigravity, Kimi Code, Cursor, or similar local agents), add a stdio MCP server named "databridge_atas" with command set to that full DataBridge.McpProxy.exe path and empty args ([]). Preserve all of my existing MCP servers and settings without overwriting them.
4. If you cannot edit your own configuration directly (for example Claude Desktop), give me simple step-by-step instructions and the exact snippet to paste into the right file.
5. After saving the configuration (and confirming --check shows RUNNING, if you ran it), STOP — do NOT try to call the databridge_atas MCP tools in this same turn. MCP clients commonly need 10–15 seconds (or a reload, restart, or new chat) to register a newly added server. Simply tell me whether to wait 10–15 seconds, reload, restart, or start a new chat before running Step 3.
```

---

## Step 3: Test the Connection

> **Privacy notice (before requesting chart data):** DataBridge runs locally and passes the chart data you request to your connected AI application. DataBridge itself has no cloud relay or telemetry. Your AI application may send tool results to a cloud provider for processing. Check its privacy settings and your data provider's terms before sharing chart data. An attached reader covers all panels on that chart (including hidden numeric series and exposed public scalar indicator settings), and saved captures remain available on disk after ATAS closes. Never share `%LOCALAPPDATA%\DataBridge\ATAS\config.json`, access tokens, credentials, account numbers, or full chart exports.

> **Wait 10–15 seconds** after Step 2 finishes (or reload / restart / start a new chat if your AI app asked you to), then paste the prompt below.

```text
Using DataBridge for ATAS, list my connected ATAS charts and their timeframes or brick sizes. Let me choose a chart, then list its indicators. Once I pick one, show me the last 3 completed bars with bar index, recorded time, close, and a numeric indicator value (like RSI), and confirm that the currently forming bar is excluded.

If the databridge_atas MCP tools are not visible in your tool list yet, do NOT troubleshoot or edit any configuration files — simply tell me the server is still registering or needs a reload/new chat so I can wait 10–15 seconds and retry.
```

*(Note: `read_completed_bars`, `read_completed_bars_by_time`, and `collect_completed_history` strictly exclude the forming bar. A separate `read_current_values` tool returns an explicitly provisional snapshot of the forming bar's latest stored numeric values. Your AI can call `get_usage_guide` anytime for examples.)*

---

## Everyday Use (After One-Time Setup)

- You do **not** need to run the Step 2 Setup Prompt again on future sessions.
- **DataBridge for ATAS starts automatically with Windows**, and your AI app now has `databridge_atas` permanently registered.
- Just open ATAS (with the **DataBridge Reader** indicator on any chart you want registered) and open your AI app as usual.
- Whenever you want to refer to it explicitly in a prompt, simply say:
  > **"Use DataBridge for ATAS to ..."**  
  *(For example: "Use DataBridge for ATAS to check the last completed bar and RSI on my chart.")*

---

## If Something Goes Wrong

Run **Start Menu → DataBridge for ATAS → DataBridge for ATAS - Status & Setup Check** to see whether:
- The background host (`DataBridge.Host.exe`) is running
- Your ATAS Classic / ATAS X indicator DLL (`DataBridge Reader`) is installed
- Your open chart has the **DataBridge Reader** indicator added (**Indicators → Diagnostics → DataBridge Reader**)

Do not share `%LOCALAPPDATA%\DataBridge\ATAS\config.json`, access tokens, credentials, account numbers, or full chart exports when asking for help.

---

## Technical Reference (For Your AI Assistant / Manual Setup)

Most traders can ignore this section — it is included for AI assistants or advanced users who prefer manual setup.

- **Server key:** `databridge_atas`
- **Transport:** `stdio` (no bearer token required in client config)
- **Command:** `%LOCALAPPDATA%\Programs\DataBridge for ATAS\DataBridge.McpProxy.exe`
- **Args:** `[]`
- **Helper flags:** `--check` (status & chart check), `--print-config` (prints escaped JSON and TOML snippets)

### Available MCP Tools (13)

| Tool | Purpose |
|---|---|
| `get_usage_guide` | Return in-memory tool docs, examples, workflows, and troubleshooting (works without ATAS) |
| `list_charts` | List connected ATAS Classic / X charts with DataBridge Reader attached |
| `list_panels` | List compact panel layout and series counts without settings or a read revision |
| `list_indicators` | List attached indicators and settings; optional `panel_id`, `panel_index`, `is_price_panel`, `visible` filters |
| `resolve_indicator` | Find indicators by `type_name` or `name` (plus optional `settings`, `panel`, `series_id`, and panel/`visible` filters) |
| `read_completed_bars` | Read completed OHLC + stored numeric series by exact bar index (excludes forming bar) |
| `read_completed_bars_by_time` | Read completed bars in an inclusive raw candle-clock ISO range (excludes forming bar) |
| `read_current_values` | Read provisional forming-bar snapshot (optional two-pass verified `lastCompleted` comparison) |
| `collect_completed_history` | Start a verified two-pass local history capture (completed bars only) |
| `get_history_collection` | Poll capture progress and retrieve the manifest after completion |
| `list_history_collections` | List local captures (all states) without calling ATAS |
| `cancel_history_collection` | Request cancellation of an active capture |
| `read_collected_bars` | Read offline from a completed, hash-verified local dataset |
