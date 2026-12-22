using System.Diagnostics;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DataBridge.Atas.Bridge;
using DataBridge.Atas.Host;

namespace DataBridge.Atas.Proxy;

internal static class Program
{
    private const int MaxRequestLineChars = 2 * 1024 * 1024;
    private const int MaxResponseBytes = 64 * 1024 * 1024;
    private const int MaxConcurrentRequests = 4;

    private static string ResolveSelfPath()
    {
        string? processPath = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(processPath)) return Path.GetFullPath(processPath);
        return Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "DataBridge.McpProxy.exe"));
    }

    private static string ResolveHostPath()
    {
        string baseDir = AppContext.BaseDirectory;
        string sibling = Path.Combine(baseDir, "DataBridge.Host.exe");
        if (File.Exists(sibling)) return sibling;
        string devRelative = Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "Host", "bin", "Release", "net10.0-windows", "DataBridge.Host.exe"));
        return File.Exists(devRelative) ? devRelative : sibling;
    }

    private static HttpClient CreateLocalClient(DataBridgeConfig config, TimeSpan timeout)
    {
        var handler = new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false };
        var client = new HttpClient(handler) { Timeout = timeout };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", config.Token);
        return client;
    }

    private static async Task<(bool Healthy, JsonElement? Payload, string? Error)> CheckHealthAsync(DataBridgeConfig config)
    {
        using var client = CreateLocalClient(config, TimeSpan.FromSeconds(2));
        try
        {
            using var response = await client.GetAsync($"http://127.0.0.1:{config.Port}/health");
            if (!response.IsSuccessStatusCode)
                return (false, null, $"HTTP {(int)response.StatusCode} from health endpoint (authentication or endpoint mismatch).");
            string body = await response.Content.ReadAsStringAsync();
            var doc = JsonDocument.Parse(body).RootElement.Clone();
            bool ok = doc.TryGetProperty("service", out var svc) && svc.GetString() == AppConfig.ServiceName;
            return ok ? (true, doc, null) : (false, doc, "Unexpected service identity on configured port.");
        }
        catch (HttpRequestException e) { return (false, null, e.GetType().Name); }
        catch (TaskCanceledException) { return (false, null, "Timeout"); }
        catch (JsonException) { return (false, null, "Invalid health response JSON"); }
    }

    private static void PrintConfigSnippets(TextWriter output)
    {
        string self = ResolveSelfPath();
        string jsonPath = JsonSerializer.Serialize(self);
        string tomlPath = self.Replace("\\", "\\\\");
        output.WriteLine("JSON (Claude Desktop, Cursor, Antigravity, Kimi):");
        output.WriteLine("{");
        output.WriteLine("  \"mcpServers\": {");
        output.WriteLine("    \"databridge_atas\": {");
        output.WriteLine($"      \"command\": {jsonPath},");
        output.WriteLine("      \"args\": []");
        output.WriteLine("    }");
        output.WriteLine("  }");
        output.WriteLine("}");
        output.WriteLine();
        output.WriteLine("TOML (Codex):");
        output.WriteLine("[mcp_servers.databridge_atas]");
        output.WriteLine($"command = \"{tomlPath}\"");
        output.WriteLine("args = []");
    }

    private static async Task<int> RunCheckAsync(bool pause)
    {
        var output = Console.Out;
        output.WriteLine("DataBridge for ATAS — Status & Setup Check");
        output.WriteLine("==========================================");
        output.WriteLine("Data mode: Completed-bar reads (forming bar excluded) plus explicit read_current_values for the forming bar.");
        output.WriteLine($".NET runtime: {Environment.Version}");
        output.WriteLine($"Proxy path:   {ResolveSelfPath()}");
        output.WriteLine($"Host path:    {ResolveHostPath()}");
        output.WriteLine();

        string configPath = AppConfig.ResolveConfigPath();
        output.WriteLine($"Config path:  {configPath}");
        if (!File.Exists(configPath))
        {
            output.WriteLine("Service:      Not initialized (config.json not found).");
            output.WriteLine("              Run DataBridge.Host.exe --init or start your AI client to initialize.");
        }
        else
        {
            DataBridgeConfig? config = null;
            try { config = AppConfig.Load(configPath); }
            catch (Exception e) { output.WriteLine($"Config error: {e.Message}"); }

            if (config != null)
            {
                var (healthy, payload, error) = await CheckHealthAsync(config);
                if (healthy && payload.HasValue)
                {
                    var p = payload.Value;
                    string ver = p.TryGetProperty("version", out var v) ? v.GetString() ?? "?" : "?";
                    int pid = p.TryGetProperty("processId", out var pidEl) ? pidEl.GetInt32() : 0;
                    int mins = p.TryGetProperty("collectionTimeoutMinutes", out var tEl) ? tEl.GetInt32() : config.CollectionTimeoutMinutes;
                    output.WriteLine($"Service:      RUNNING (v{ver}, PID {pid}, 127.0.0.1:{config.Port}, timeout {mins}m)");
                }
                else
                {
                    output.WriteLine($"Service:      NOT RUNNING ({error ?? "unreachable"}) on port {config.Port}");
                }
                output.WriteLine($"History dir:  {config.HistoryRoot}");
            }
        }

        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string classicDll = Path.Combine(appData, "ATAS", "Indicators", "DataBridge.AtasReader.dll");
        string xDll = Path.Combine(appData, "ATAS X", "Indicators", "DataBridge.AtasReaderX.dll");
        output.WriteLine();
        output.WriteLine("Installed ATAS indicator DLLs (DataBridge Reader):");
        output.WriteLine($"  ATAS Classic: {(File.Exists(classicDll) ? "Installed" : "Not found")} ({classicDll})");
        output.WriteLine($"  ATAS X:       {(File.Exists(xDll) ? "Installed" : "Not found")} ({xDll})");

        output.WriteLine();
        output.WriteLine("Connected ATAS charts:");
        var bridge = new BridgeClient();
        var listing = JsonSerializer.SerializeToElement(await bridge.ListChartsAsync(CancellationToken.None), Wire.Json);
        var charts = listing.GetProperty("charts").EnumerateArray().ToArray();
        if (charts.Length == 0)
        {
            output.WriteLine("  None detected.");
            output.WriteLine("  Open ATAS Classic or ATAS X, load a chart, open the chart's Indicators window,");
            output.WriteLine("  and add the indicator: Diagnostics -> DataBridge Reader");
            output.WriteLine("  This indicator is what registers the chart with the DataBridge service.");
            output.WriteLine("  Without it attached, a chart will not be registered or visible to DataBridge.");
            output.WriteLine("  (Add it once per chart; it has no visible plot and covers all panels.)");
        }
        else
        {
            foreach (var c in charts)
            {
                string label = c.TryGetProperty("label", out var l) ? l.GetString() ?? "" : "";
                string inst = c.TryGetProperty("instrument", out var i) ? i.GetString() ?? "" : "";
                string tf = c.TryGetProperty("timeFrame", out var t) ? t.GetString() ?? "" : "";
                int loaded = c.TryGetProperty("loadedBars", out var lb) ? lb.GetInt32() : 0;
                int lastDone = c.TryGetProperty("lastCompletedIndex", out var lc) ? lc.GetInt32() : -1;
                string rver = c.TryGetProperty("readerVersion", out var rv) ? rv.GetString() ?? "" : "";
                string chartType = "";
                if (c.TryGetProperty("metadata", out var m) && m.ValueKind == JsonValueKind.Object &&
                    m.TryGetProperty("chartType", out var ctEl) && ctEl.ValueKind == JsonValueKind.String)
                    chartType = ctEl.GetString() + " ";
                string displayLabel = string.IsNullOrWhiteSpace(label) ? "(unlabelled)" : label;
                output.WriteLine($"  - {displayLabel} | {inst} | {chartType}{tf} | loaded={loaded} | lastCompleted={lastDone} | reader v{rver}");
            }
        }

        var unavailable = listing.GetProperty("unavailable").EnumerateArray().ToArray();
        if (unavailable.Length > 0)
        {
            output.WriteLine($"  ({unavailable.Length} bridge/chart entry currently unavailable or busy.)");
        }

        output.WriteLine();
        output.WriteLine("AI Client Connection Configuration (no token required):");
        PrintConfigSnippets(output);

        if (pause)
        {
            output.WriteLine();
            output.Write("Press Enter to close...");
            Console.ReadLine();
        }
        return 0;
    }

    private static async Task<DataBridgeConfig> EnsureHostRunningAsync()
    {
        string configPath = AppConfig.ResolveConfigPath();
        string hostPath = ResolveHostPath();

        if (!File.Exists(configPath))
        {
            if (!File.Exists(hostPath))
                throw new InvalidOperationException("DataBridge.Host.exe not found next to DataBridge.McpProxy.exe.");
            var initStart = new ProcessStartInfo(hostPath)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = false,
                RedirectStandardError = false
            };
            initStart.ArgumentList.Add("--init");
            initStart.Environment[AppConfig.ConfigEnvVar] = configPath;
            using var initProc = Process.Start(initStart) ?? throw new InvalidOperationException("Failed to start DataBridge.Host.exe --init.");
            await initProc.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
            if (initProc.ExitCode != 0)
                throw new InvalidOperationException("DataBridge.Host.exe --init failed.");
        }

        var config = AppConfig.Load(configPath);
        var health = await CheckHealthAsync(config);
        if (health.Healthy) return config;

        if (!File.Exists(hostPath))
            throw new InvalidOperationException("DataBridge.Host.exe is not running and could not be found to start.");

        StartDetachedHost(hostPath, configPath);

        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < TimeSpan.FromSeconds(15))
        {
            await Task.Delay(200);
            var check = await CheckHealthAsync(config);
            if (check.Healthy) return config;
        }
        throw new InvalidOperationException("DataBridge host did not become healthy within 15 seconds. Inspect local logs.");
    }

    // Spawn the persistent background host with bInheritHandles = false so it never
    // inherits the AI client's stdin/stdout/stderr pipe handles from this stdio proxy.
    private static void StartDetachedHost(string hostPath, string configPath)
    {
        const uint CREATE_NO_WINDOW = 0x08000000;
        const uint DETACHED_PROCESS = 0x00000008;
        const uint CREATE_UNICODE_ENVIRONMENT = 0x00000400;

        string workDir = Path.GetDirectoryName(hostPath) ?? AppContext.BaseDirectory;
        var env = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (System.Collections.DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            if (entry.Key is string k && entry.Value is string v)
                env[k] = v;
        }
        env[AppConfig.ConfigEnvVar] = configPath;

        var envBlock = new StringBuilder();
        foreach (var kv in env)
            envBlock.Append(kv.Key).Append('=').Append(kv.Value).Append('\0');
        envBlock.Append('\0');

        var si = new STARTUPINFO { cb = Marshal.SizeOf<STARTUPINFO>() };
        var cmdLine = new StringBuilder($"\"{hostPath}\"");
        if (!CreateProcessW(
                lpApplicationName: hostPath,
                lpCommandLine: cmdLine,
                lpProcessAttributes: IntPtr.Zero,
                lpThreadAttributes: IntPtr.Zero,
                bInheritHandles: false,
                dwCreationFlags: CREATE_NO_WINDOW | DETACHED_PROCESS | CREATE_UNICODE_ENVIRONMENT,
                lpEnvironment: envBlock.ToString(),
                lpCurrentDirectory: workDir,
                lpStartupInfo: ref si,
                lpProcessInformation: out var pi))
        {
            int err = Marshal.GetLastWin32Error();
            throw new InvalidOperationException($"Failed to start DataBridge.Host.exe (Win32 error {err}).");
        }
        CloseHandle(pi.hThread);
        CloseHandle(pi.hProcess);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct STARTUPINFO
    {
        public int cb;
        public string? lpReserved;
        public string? lpDesktop;
        public string? lpTitle;
        public int dwX;
        public int dwY;
        public int dwXSize;
        public int dwYSize;
        public int dwXCountChars;
        public int dwYCountChars;
        public int dwFillAttribute;
        public int dwFlags;
        public short wShowWindow;
        public short cbReserved2;
        public IntPtr lpReserved2;
        public IntPtr hStdInput;
        public IntPtr hStdOutput;
        public IntPtr hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_INFORMATION
    {
        public IntPtr hProcess;
        public IntPtr hThread;
        public int dwProcessId;
        public int dwThreadId;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcessW(
        string? lpApplicationName,
        StringBuilder? lpCommandLine,
        IntPtr lpProcessAttributes,
        IntPtr lpThreadAttributes,
        bool bInheritHandles,
        uint dwCreationFlags,
        string lpEnvironment,
        string? lpCurrentDirectory,
        ref STARTUPINFO lpStartupInfo,
        out PROCESS_INFORMATION lpProcessInformation);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    private static async Task<int> RunStdioProxyAsync()
    {
        var config = await EnsureHostRunningAsync();
        string mcpUrl = $"http://127.0.0.1:{config.Port}/mcp";
        using var http = CreateLocalClient(config, TimeSpan.FromSeconds(45));
        using var stdin = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
        using var stdout = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
        var writeLock = new object();
        var concurrency = new SemaphoreSlim(MaxConcurrentRequests, MaxConcurrentRequests);
        string protocolVersion = "2025-11-25";

        void Emit(string json)
        {
            lock (writeLock)
            {
                stdout.WriteLine(json);
                stdout.Flush();
            }
        }

        async Task ForwardAsync(string line)
        {
            JsonNode? reqNode = null;
            JsonNode? ridNode = null;
            bool hasId = false;
            string? method = null;
            try
            {
                reqNode = JsonNode.Parse(line);
                if (reqNode is not JsonObject reqObj) return;
                hasId = reqObj.TryGetPropertyValue("id", out ridNode);
                method = reqObj["method"]?.GetValue<string>();
                if (method == "initialize")
                {
                    string? requested = reqObj["params"]?["protocolVersion"]?.GetValue<string>();
                    if (!string.IsNullOrWhiteSpace(requested)) Volatile.Write(ref protocolVersion, requested);
                }

                using var request = new HttpRequestMessage(HttpMethod.Post, mcpUrl)
                {
                    Content = new StringContent(line, new UTF8Encoding(false), "application/json")
                };
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
                request.Headers.Add("MCP-Protocol-Version", Volatile.Read(ref protocolVersion));

                using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
                await using var stream = await response.Content.ReadAsStreamAsync();
                using var ms = new MemoryStream();
                byte[] buffer = new byte[16384];
                int read;
                while ((read = await stream.ReadAsync(buffer)) > 0)
                {
                    if (ms.Length + read > MaxResponseBytes)
                        throw new InvalidOperationException("Response exceeds proxy limit.");
                    ms.Write(buffer, 0, read);
                }
                if (ms.Length == 0) return;

                string mediaType = response.Content.Headers.ContentType?.MediaType ?? "";
                string raw = Encoding.UTF8.GetString(ms.ToArray());
                var messages = new List<JsonNode>();
                if (string.Equals(mediaType, "text/event-stream", StringComparison.OrdinalIgnoreCase))
                {
                    var dataLines = new List<string>();
                    foreach (string rawLine in raw.Split('\n'))
                    {
                        string l = rawLine.TrimEnd('\r');
                        if (l.StartsWith("data:", StringComparison.Ordinal))
                            dataLines.Add(l[5..].TrimStart());
                        else if (l.Length == 0 && dataLines.Count > 0)
                        {
                            var parsed = JsonNode.Parse(string.Join("\n", dataLines));
                            if (parsed != null) messages.Add(parsed);
                            dataLines.Clear();
                        }
                    }
                    if (dataLines.Count > 0)
                    {
                        var parsed = JsonNode.Parse(string.Join("\n", dataLines));
                        if (parsed != null) messages.Add(parsed);
                    }
                }
                else
                {
                    var parsed = JsonNode.Parse(raw);
                    if (parsed != null) messages.Add(parsed);
                }

                string? expectedIdJson = hasId ? ridNode?.ToJsonString() : null;
                foreach (var msg in messages)
                {
                    if (msg is not JsonObject msgObj) continue;
                    bool msgHasId = msgObj.TryGetPropertyValue("id", out var msgIdNode);
                    if (!msgHasId || (hasId && msgIdNode?.ToJsonString() == expectedIdJson))
                    {
                        if (method == "initialize")
                        {
                            string? agreed = msgObj["result"]?["protocolVersion"]?.GetValue<string>();
                            if (!string.IsNullOrWhiteSpace(agreed)) Volatile.Write(ref protocolVersion, agreed);
                        }
                        Emit(msgObj.ToJsonString());
                    }
                }
            }
            catch (Exception e)
            {
                // Never echo headers, auth configuration, or remote response bodies.
                if (hasId)
                {
                    var errObj = new JsonObject
                    {
                        ["jsonrpc"] = "2.0",
                        ["id"] = ridNode?.DeepClone(),
                        ["error"] = new JsonObject
                        {
                            ["code"] = -32603,
                            ["message"] = "DataBridge transport failed: " + e.GetType().Name
                        }
                    };
                    Emit(errObj.ToJsonString());
                }
                else
                {
                    await Console.Error.WriteLineAsync("DataBridge notification transport failed: " + e.GetType().Name);
                }
            }
        }

        var inFlight = new List<Task>();
        while (await stdin.ReadLineAsync() is { } line)
        {
            if (line.Length == 0) continue;
            if (line.Length > MaxRequestLineChars)
                throw new InvalidOperationException("Request exceeds proxy limit.");

            bool isInit = false;
            try
            {
                using var doc = JsonDocument.Parse(line);
                if (doc.RootElement.TryGetProperty("method", out var m) && m.GetString() == "initialize")
                    isInit = true;
            }
            catch { }

            if (isInit)
            {
                await ForwardAsync(line);
            }
            else
            {
                await concurrency.WaitAsync();
                var t = Task.Run(async () =>
                {
                    try { await ForwardAsync(line); }
                    finally { concurrency.Release(); }
                });
                lock (inFlight)
                {
                    inFlight.RemoveAll(x => x.IsCompleted);
                    inFlight.Add(t);
                }
            }
        }

        Task[] remaining;
        lock (inFlight) remaining = inFlight.ToArray();
        await Task.WhenAll(remaining);
        return 0;
    }

    public static async Task<int> Main(string[] args)
    {
        if (args.Contains("--print-config", StringComparer.OrdinalIgnoreCase))
        {
            PrintConfigSnippets(Console.Out);
            return 0;
        }
        if (args.Contains("--check", StringComparer.OrdinalIgnoreCase))
        {
            bool pause = args.Contains("--pause", StringComparer.OrdinalIgnoreCase);
            return await RunCheckAsync(pause);
        }
        return await RunStdioProxyAsync();
    }
}
