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
                check(hello.TryGetProperty("result", out _), "DataBridge.McpProxy auto-starts host and completes MCP initialize");
                await proxy.StandardInput.WriteLineAsync("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}");
                await proxy.StandardInput.FlushAsync();

                var tools = await Rpc("tools/list", new { });
                var toolArr = tools.GetProperty("result").GetProperty("tools").EnumerateArray().ToArray();
                var names = toolArr.Select(t => t.GetProperty("name").GetString()).ToHashSet();
                check(toolArr.Length == 10 && names.Contains("read_completed_bars") && names.Contains("read_completed_bars_by_time") && names.Contains("read_collected_bars"),
                    "Proxy tools/list returns all 10 renamed MCP tools");

                var charts = ToolData(await Rpc("tools/call", new { name = "list_charts", arguments = new { } }));
                check(charts.GetProperty("charts").GetArrayLength() == 1, "Proxy discovers attached fixture DataBridgeReader over named pipe");

                var resolved = ToolData(await Rpc("tools/call", new { name = "resolve_indicator", arguments = new { chart_id = chartId, type_name = "Indicator", panel = "1", settings = new { Period = "14" } } }));
                check(resolved.GetProperty("status").GetString() == "unique", "Proxy resolve_indicator uses live scalar settings end-to-end");

                var read = ToolData(await Rpc("tools/call", new { name = "read_completed_bars", arguments = new { chart_id = chartId, expected_revision = revision, start_index = 0, count = 3, indicator_ids = ids } }));
                check(read.GetProperty("count").GetInt32() == 3, "Proxy read_completed_bars returns completed bars end-to-end");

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
                && chk.StdOut.Contains("RUNNING (v1.0.1")
                && chk.StdOut.Contains("Fixture A")
                && !chk.StdOut.Contains(token1)
                && !chk.StdErr.Contains(token1),
                "DataBridge.McpProxy.exe --check reports running host and connected chart without leaking token");

            // 5. --stop cleanly stops host and exits 0; second --stop also exits 0.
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
