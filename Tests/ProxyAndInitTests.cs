using System.Diagnostics;
using System.Text.Json;

internal static class ProxyAndInitTests
{
    public static async Task Run(string root, string evidence, string chartId, string revision, string[] ids, Action<bool, string> check)
    {
        string dir = Path.Combine(evidence, "proxy-init-fixtures", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string configPath = Path.Combine(dir, "config.json");
        string hostExe = Path.Combine(root, "Host", "bin", "Release", "net10.0-windows", "DataBridge.Host.exe");
        string proxyExe = Path.Combine(root, "Proxy", "bin", "Release", "net10.0-windows", "DataBridge.McpProxy.exe");

        async Task<(int ExitCode, string StdOut, string StdErr)> RunExe(string exe, params string[] arguments)
        {
            var si = new ProcessStartInfo(exe)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            foreach (var a in arguments) si.ArgumentList.Add(a);
            si.Environment["DATABRIDGE_ATAS_CONFIG"] = configPath;
            using var proc = Process.Start(si)!;
            var outTask = proc.StandardOutput.ReadToEndAsync();
            var errTask = proc.StandardError.ReadToEndAsync();
            await proc.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20));
            return (proc.ExitCode, await outTask, await errTask);
        }

        try
        {
            // 1. --init creates config.json and is idempotent.
            var init1 = await RunExe(hostExe, "--init");
            check(init1.ExitCode == 0 && File.Exists(configPath), "DataBridge.Host.exe --init creates config.json");
            var cfg1 = JsonDocument.Parse(await File.ReadAllTextAsync(configPath)).RootElement.Clone();
            int port1 = cfg1.GetProperty("Port").GetInt32();
            string token1 = cfg1.GetProperty("Token").GetString()!;
            check(port1 is >= 4825 and <= 4899 && token1.Length >= 43, "Initialized config picks free port in 4825..4899 and >=43-char token");

            var init2 = await RunExe(hostExe, "--init");
            var cfg2 = JsonDocument.Parse(await File.ReadAllTextAsync(configPath)).RootElement.Clone();
            check(init2.ExitCode == 0 && cfg2.GetProperty("Port").GetInt32() == port1 && cfg2.GetProperty("Token").GetString() == token1,
                "Second --init is idempotent and preserves existing port and token");

            // 2. --print-config outputs valid config with proxy path and no secret.
            var printCfg = await RunExe(proxyExe, "--print-config");
            check(printCfg.ExitCode == 0 && printCfg.StdOut.Contains("databridge_atas") && printCfg.StdOut.Contains("DataBridge.McpProxy.exe") && !printCfg.StdOut.Contains(token1),
                "DataBridge.McpProxy.exe --print-config emits clean config without leaking token");

            // 3. Stdio proxy auto-starts host and completes full end-to-end MCP workflow.
            var psi = new ProcessStartInfo(proxyExe)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            psi.Environment["DATABRIDGE_ATAS_CONFIG"] = configPath;
            using var proxy = Process.Start(psi)!;
            var stderrTask = proxy.StandardError.ReadToEndAsync();
            int call = 0;
            async Task<JsonElement> Rpc(string method, object parameters)
            {
                int id = ++call;
                await proxy.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new { jsonrpc = "2.0", id, method, @params = parameters }));
                await proxy.StandardInput.FlushAsync();
                while (true)
                {
                    var line = await proxy.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(25));
                    if (line is null) throw new Exception("DataBridge.McpProxy exited unexpectedly. Stderr: " + await stderrTask);
                    var doc = JsonDocument.Parse(line).RootElement.Clone();
                    if (doc.TryGetProperty("id", out var rid) && rid.GetInt32() == id) return doc;
                }
            }
            JsonElement ToolData(JsonElement response) => JsonDocument.Parse(response.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString()!).RootElement.Clone();

            try
            {
                var hello = await Rpc("initialize", new { protocolVersion = "2025-11-25", capabilities = new { }, clientInfo = new { name = "proxy-test", version = "1" } });
                check(hello.TryGetProperty("result", out var helloResult)
                    && helloResult.TryGetProperty("instructions", out var instEl)
                    && instEl.GetString()!.Contains("get_usage_guide"),
                    "DataBridge.McpProxy auto-starts host, completes MCP initialize, and returns terse ServerInstructions");
                await proxy.StandardInput.WriteLineAsync("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}");
                await proxy.StandardInput.FlushAsync();

                var tools = await Rpc("tools/list", new { });
                var toolArr = tools.GetProperty("result").GetProperty("tools").EnumerateArray().ToArray();
                var toolMap = toolArr.ToDictionary(t => t.GetProperty("name").GetString()!);
                var originalTen = new Dictionary<string, string[]>
                {
                    ["list_charts"] = [],
                    ["list_indicators"] = ["chart_id"],
                    ["resolve_indicator"] = ["chart_id"],
                    ["read_completed_bars"] = ["chart_id", "expected_revision", "start_index", "count", "indicator_ids"],
                    ["read_completed_bars_by_time"] = ["chart_id", "expected_revision", "from_time", "to_time", "indicator_ids"],
                    ["collect_completed_history"] = ["chart_id", "expected_revision", "indicator_ids"],
                    ["get_history_collection"] = ["dataset_id"],
                    ["list_history_collections"] = [],
                    ["cancel_history_collection"] = ["dataset_id"],
                    ["read_collected_bars"] = ["dataset_id", "start_index", "count", "indicator_ids"]
                };
                bool originalsIntact = originalTen.All(kv =>
                {
                    if (!toolMap.TryGetValue(kv.Key, out var t)) return false;
                    var req = t.GetProperty("inputSchema").TryGetProperty("required", out var rEl)
                        ? rEl.EnumerateArray().Select(x => x.GetString()!).ToHashSet(StringComparer.Ordinal)
                        : new HashSet<string>(StringComparer.Ordinal);
                    return req.SetEquals(kv.Value);
                });
                check(toolArr.Length == 13 && originalsIntact && toolMap.ContainsKey("list_panels") && toolMap.ContainsKey("get_usage_guide") && toolMap.ContainsKey("read_current_values"),
                    "Proxy tools/list returns all 13 MCP tools with exact required-argument set equality on original 10 tools");

                bool ValidateStep(JsonElement step, out string? error)
                {
                    error = null;
                    string toolName = step.GetProperty("tool").GetString()!;
                    if (!toolMap.TryGetValue(toolName, out var schemaTool))
                    { error = $"Unknown tool {toolName}"; return false; }
                    var schema = schemaTool.GetProperty("inputSchema");
                    var props = schema.TryGetProperty("properties", out var pEl) ? pEl : default;
                    var reqSet = schema.TryGetProperty("required", out var rEl)
                        ? rEl.EnumerateArray().Select(x => x.GetString()!).ToHashSet(StringComparer.Ordinal)
                        : new HashSet<string>(StringComparer.Ordinal);
                    var argsObj = step.GetProperty("arguments");
                    var argNames = argsObj.EnumerateObject().Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
                    if (!reqSet.All(argNames.Contains))
                    { error = $"Missing required arg in {toolName}"; return false; }
                    foreach (var prop in argsObj.EnumerateObject())
                    {
                        if (props.ValueKind != JsonValueKind.Object || !props.TryGetProperty(prop.Name, out var propSchema))
                        { error = $"Unknown arg {prop.Name} in {toolName}"; return false; }
                        string expectedTypes = propSchema.TryGetProperty("type", out var tEl) ? tEl.GetRawText() : "";
                        bool typeOk = prop.Value.ValueKind switch
                        {
                            JsonValueKind.String => expectedTypes.Contains("string"),
                            JsonValueKind.Number => expectedTypes.Contains("integer") || expectedTypes.Contains("number"),
                            JsonValueKind.True or JsonValueKind.False => expectedTypes.Contains("boolean"),
                            JsonValueKind.Array => expectedTypes.Contains("array"),
                            JsonValueKind.Object => expectedTypes.Contains("object"),
                            _ => true
                        };
                        if (!typeOk && !string.IsNullOrEmpty(expectedTypes))
                        { error = $"Type mismatch {prop.Name} in {toolName}: {prop.Value.ValueKind} vs {expectedTypes}"; return false; }
                    }
                    return true;
                }

                // Validate get_usage_guide covers every exposed tool, supports exact tool-name topic lookups, and all JSON examples match tools/list schemas
                var guideOverview = ToolData(await Rpc("tools/call", new { name = "get_usage_guide", arguments = new { } }));
                var guideTools = ToolData(await Rpc("tools/call", new { name = "get_usage_guide", arguments = new { topic = "tools" } }));
                var guideWorkflows = ToolData(await Rpc("tools/call", new { name = "get_usage_guide", arguments = new { topic = "workflows" } }));
                var guideTrouble = ToolData(await Rpc("tools/call", new { name = "get_usage_guide", arguments = new { topic = "troubleshooting" } }));
                var guideUnknown = ToolData(await Rpc("tools/call", new { name = "get_usage_guide", arguments = new { topic = "nonexistent" } }));
                var documentedTools = guideTools.GetProperty("tools").EnumerateArray().Select(t => t.GetProperty("name").GetString()!).ToHashSet();
                check(guideOverview.GetProperty("topic").GetString() == "overview"
                    && guideTrouble.GetProperty("items").GetArrayLength() >= 5
                    && guideUnknown.GetProperty("found").GetBoolean() == false
                    && toolMap.Keys.All(documentedTools.Contains) && documentedTools.Count == toolMap.Count,
                    "get_usage_guide serves all topics and documents every exposed MCP tool");

                bool allToolTopicsValid = true;
                string? toolTopicErr = null;
                foreach (var tName in toolMap.Keys.OrderBy(x => x, StringComparer.Ordinal))
                {
                    var topicData = ToolData(await Rpc("tools/call", new { name = "get_usage_guide", arguments = new { topic = tName } }));
                    if (!topicData.TryGetProperty("found", out var fEl) || !fEl.GetBoolean())
                    { allToolTopicsValid = false; toolTopicErr = $"Tool topic {tName} returned found!=true"; break; }
                    if (!ValidateStep(topicData.GetProperty("example"), out toolTopicErr))
                    { allToolTopicsValid = false; break; }
                }
                check(allToolTopicsValid, "Every exact tool name from tools/list resolves in get_usage_guide with schema-valid example" + (toolTopicErr != null ? $" ({toolTopicErr})" : ""));

                bool allExamplesValid = true;
                string? exampleErr = null;
                foreach (var wf in guideWorkflows.GetProperty("examples").EnumerateArray())
                {
                    foreach (var step in wf.GetProperty("steps").EnumerateArray())
                    {
                        if (!ValidateStep(step, out exampleErr)) { allExamplesValid = false; break; }
                    }
                    if (!allExamplesValid) break;
                }
                check(allExamplesValid, "All get_usage_guide workflow JSON examples validate against tools/list schemas" + (exampleErr != null ? $" ({exampleErr})" : ""));

                var panels = ToolData(await Rpc("tools/call", new { name = "list_panels", arguments = new { chart_id = chartId, include_members = true } }));
                string fixturePanelId = panels.GetProperty("panels")[0].GetProperty("panelId").GetString()!;
                check(panels.GetProperty("panels").GetArrayLength() == 1 && !panels.TryGetProperty("revision", out _),
                    "Proxy list_panels works end-to-end without issuing a read revision");

                var filteredList = ToolData(await Rpc("tools/call", new { name = "list_indicators", arguments = new { chart_id = chartId, panel_id = fixturePanelId, visible = true } }));
                check(filteredList.GetProperty("indicators").GetArrayLength() == 2
                    && filteredList.GetProperty("appliedFilters").GetProperty("panelId").GetString() == fixturePanelId
                    && filteredList.GetProperty("appliedFilters").GetProperty("visible").GetBoolean() == true,
                    "Proxy filtered list_indicators acknowledges appliedFilters including visible end-to-end");

                var charts = ToolData(await Rpc("tools/call", new { name = "list_charts", arguments = new { } }));
                check(charts.GetProperty("charts").GetArrayLength() == 1, "Proxy discovers attached fixture DataBridgeReader over named pipe");

                var resolved = ToolData(await Rpc("tools/call", new { name = "resolve_indicator", arguments = new { chart_id = chartId, type_name = "Indicator", panel = "1", settings = new { Period = "14" } } }));
                check(resolved.GetProperty("status").GetString() == "unique", "Proxy resolve_indicator uses live scalar settings end-to-end");

                var read = ToolData(await Rpc("tools/call", new { name = "read_completed_bars", arguments = new { chart_id = chartId, expected_revision = revision, start_index = 0, count = 3, indicator_ids = ids } }));
                check(read.GetProperty("count").GetInt32() == 3, "Proxy read_completed_bars returns completed bars end-to-end");

                var current = ToolData(await Rpc("tools/call", new { name = "read_current_values", arguments = new { chart_id = chartId, expected_revision = revision, indicator_ids = ids, include_last_completed = true } }));
                check(current.GetProperty("barState").GetString() == "forming"
                    && current.GetProperty("currentBar").GetProperty("isForming").GetBoolean() == true
                    && current.GetProperty("lastCompleted").GetProperty("index").GetInt32() == 2,
                    "Proxy read_current_values returns forming bar and verified lastCompleted end-to-end");

                var collected = ToolData(await Rpc("tools/call", new { name = "collect_completed_history", arguments = new { chart_id = chartId, expected_revision = revision, indicator_ids = ids, page_size = 2 } }));
                string datasetId = collected.GetProperty("datasetId").GetString()!;
                JsonElement st = default;
                for (int i = 0; i < 100; i++)
                {
                    st = ToolData(await Rpc("tools/call", new { name = "get_history_collection", arguments = new { dataset_id = datasetId } }));
                    if (st.GetProperty("status").GetProperty("state").GetString() != "collecting") break;
                    await Task.Delay(50);
                }
                check(st.GetProperty("status").GetProperty("state").GetString() == "complete", "Proxy collect_completed_history completes through host and named pipe");

                var saved = ToolData(await Rpc("tools/call", new { name = "read_collected_bars", arguments = new { dataset_id = datasetId, start_index = 0, count = 3, indicator_ids = ids } }));
                check(saved.GetProperty("bars").GetArrayLength() == 3 && saved.GetProperty("indicators")[0].GetProperty("series")[0].GetProperty("values")[1].GetProperty("value").GetString() == "71.444858105774628672998112857",
                    "Proxy read_collected_bars preserves exact decimal values");
            }
            finally
            {
                proxy.StandardInput.Close();
                bool exitedCleanly = true;
                try { await proxy.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5)); }
                catch (TimeoutException) { exitedCleanly = false; proxy.Kill(true); }
                await stderrTask.WaitAsync(TimeSpan.FromSeconds(5));
                check(exitedCleanly, "DataBridge.McpProxy exits cleanly on stdin EOF while host keeps running");
            }

            // 4. --check reports healthy service and connected chart without leaking token.
            var chk = await RunExe(proxyExe, "--check");
            check(chk.ExitCode == 0
                && chk.StdOut.Contains("RUNNING (v1.1.0")
                && chk.StdOut.Contains("Fixture A")
                && !chk.StdOut.Contains(token1)
                && !chk.StdErr.Contains(token1),
                "DataBridge.McpProxy.exe --check reports running host and connected chart without leaking token");

            // 6. get_usage_guide works via DataBridge.McpProxy with a FRESH ISOLATED host config + empty registry (no ATAS running).
            var isoDir = Path.Combine(dir, "isolated-no-atas");
            Directory.CreateDirectory(isoDir);
            var isoConfig = Path.Combine(isoDir, "config.json");
            var emptyReg = Path.Combine(isoDir, "empty-registry");
            Directory.CreateDirectory(emptyReg);
            var psiNoAtas = new ProcessStartInfo(proxyExe)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            psiNoAtas.Environment["DATABRIDGE_ATAS_CONFIG"] = isoConfig;
            psiNoAtas.Environment["DATABRIDGE_ATAS_BRIDGE_REGISTRY"] = emptyReg;
            using var proxyNoAtas = Process.Start(psiNoAtas)!;
            var errNoAtas = proxyNoAtas.StandardError.ReadToEndAsync();
            try
            {
                await proxyNoAtas.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 1, method = "initialize", @params = new { protocolVersion = "2025-11-25", capabilities = new { }, clientInfo = new { name = "no-atas-test", version = "1" } } }));
                await proxyNoAtas.StandardInput.WriteLineAsync("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}");
                await proxyNoAtas.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 2, method = "tools/call", @params = new { name = "list_charts", arguments = new { } } }));
                await proxyNoAtas.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 3, method = "tools/call", @params = new { name = "get_usage_guide", arguments = new { topic = "overview" } } }));
                await proxyNoAtas.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 4, method = "tools/call", @params = new { name = "get_usage_guide", arguments = new { topic = "read_completed_bars" } } }));
                await proxyNoAtas.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 5, method = "tools/call", @params = new { name = "get_usage_guide", arguments = new { topic = "read_current_values" } } }));
                await proxyNoAtas.StandardInput.FlushAsync();
                var resps = new Dictionary<int, JsonElement>();
                while (resps.Count < 5)
                {
                    var line = await proxyNoAtas.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(20));
                    if (line is null) throw new Exception("No-ATAS proxy exited unexpectedly. Stderr: " + await errNoAtas);
                    var doc = JsonDocument.Parse(line).RootElement.Clone();
                    if (doc.TryGetProperty("id", out var rid)) resps[rid.GetInt32()] = doc;
                }
                var lcData = JsonDocument.Parse(resps[2].GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString()!).RootElement;
                var ovData = JsonDocument.Parse(resps[3].GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString()!).RootElement;
                var toolData = JsonDocument.Parse(resps[4].GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString()!).RootElement;
                var curToolData = JsonDocument.Parse(resps[5].GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString()!).RootElement;
                check(lcData.GetProperty("charts").GetArrayLength() == 0
                    && ovData.GetProperty("topic").GetString() == "overview" && ovData.GetProperty("version").GetString() == "1.1.0"
                    && toolData.GetProperty("found").GetBoolean() == true && toolData.GetProperty("name").GetString() == "read_completed_bars"
                    && curToolData.GetProperty("found").GetBoolean() == true && curToolData.GetProperty("name").GetString() == "read_current_values",
                    "Fresh isolated host with empty registry reports 0 charts and serves get_usage_guide overview + exact tool-name topics");
            }
            finally
            {
                proxyNoAtas.StandardInput.Close();
                try { await proxyNoAtas.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5)); } catch { proxyNoAtas.Kill(true); }
                await errNoAtas.WaitAsync(TimeSpan.FromSeconds(5));
                var stopIso = new ProcessStartInfo(hostExe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
                stopIso.ArgumentList.Add("--stop");
                stopIso.Environment["DATABRIDGE_ATAS_CONFIG"] = isoConfig;
                using var stopProc = Process.Start(stopIso)!;
                await stopProc.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
            }

            // 7. --stop cleanly stops host and exits 0; second --stop also exits 0.
            var stop1 = await RunExe(hostExe, "--stop");
            check(stop1.ExitCode == 0, "DataBridge.Host.exe --stop stops running host and exits 0");
            var chkAfter = await RunExe(proxyExe, "--check");
            check(chkAfter.ExitCode == 0 && chkAfter.StdOut.Contains("NOT RUNNING"), "Host is no longer running after --stop");
            var stop2 = await RunExe(hostExe, "--stop");
            check(stop2.ExitCode == 0, "Second DataBridge.Host.exe --stop exits 0 when already stopped");
        }
        finally
        {
            await RunExe(hostExe, "--stop");
        }
    }
}
