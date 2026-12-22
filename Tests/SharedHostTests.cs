using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

internal static class SharedHostTests
{
    public static async Task Run(string root, string evidence, string chart, string revision, string[] ids, Action<bool, string> check)
    {
        var dir = Path.Combine(evidence, "shared-host-fixtures", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port; listener.Stop();
        string token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        string cfg = Path.Combine(dir, "config.json"), url = $"http://127.0.0.1:{port}";
        await File.WriteAllTextAsync(cfg, JsonSerializer.Serialize(new { Port = port, Token = token, HistoryRoot = Path.Combine(dir, "history"), CollectionTimeoutMinutes = 120 }));
        string hostExe = Path.Combine(root, "Host", "bin", "Release", "net10.0-windows", "DataBridge.Host.exe");
        var pi = new ProcessStartInfo(hostExe) { UseShellExecute = false, CreateNoWindow = true };
        pi.Environment["DATABRIDGE_ATAS_CONFIG"] = cfg;
        using var p = Process.Start(pi)!;
        HttpClient Client(bool auth = true)
        {
            var c = new HttpClient { BaseAddress = new Uri(url), Timeout = TimeSpan.FromSeconds(20) };
            if (auth) c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            c.DefaultRequestHeaders.Accept.ParseAdd("application/json, text/event-stream");
            c.DefaultRequestHeaders.Add("MCP-Protocol-Version", "2025-11-25"); return c;
        }
        int seq = 0;
        async Task<JsonElement> Rpc(HttpClient c, string method, object args)
        {
            int id = Interlocked.Increment(ref seq);
            using var body = new StringContent(JsonSerializer.Serialize(new { jsonrpc = "2.0", id, method, @params = args }), Encoding.UTF8, "application/json");
            using var response = await c.PostAsync("/mcp", body);
            string raw = await response.Content.ReadAsStringAsync();
            if (!response.IsSuccessStatusCode) throw new Exception($"HTTP {response.StatusCode}: {raw}");
            if (response.Content.Headers.ContentType?.MediaType == "text/event-stream")
            {
                foreach (var line in raw.Split('\n').Where(x => x.StartsWith("data: ")))
                { var json = JsonDocument.Parse(line[6..]).RootElement.Clone(); if (json.TryGetProperty("id", out var rid) && rid.GetInt32() == id) return json; }
                throw new Exception("No matching SSE response");
            }
            return JsonDocument.Parse(raw).RootElement.Clone();
        }
        JsonElement Data(JsonElement v) => JsonDocument.Parse(v.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString()!).RootElement.Clone();
        try
        {
            using var a = Client(); using var b = Client(); using var none = Client(false);
            bool up = false;
            for (int i = 0; i < 100; i++)
            {
                if (p.HasExited) throw new Exception($"DataBridge.Host exited early with code {p.ExitCode}");
                try { using var r = await a.GetAsync("/health"); up = r.IsSuccessStatusCode; } catch (HttpRequestException) { }
                if (up) break; await Task.Delay(100);
            }
            check(up, "DataBridge.Host starts independently of clients");
            using (var response = await a.GetAsync("/health"))
            {
                var health = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
                check(health.GetProperty("service").GetString() == "DataBridge.Atas.Host"
                    && health.GetProperty("version").GetString() == "1.1.0"
                    && health.GetProperty("collectionTimeoutMinutes").GetInt32() == 120,
                    "DataBridge.Host exposes branded service identity, version 1.1.0 and configured timeout");
            }
            using (var r = await none.GetAsync("/health")) check(r.StatusCode == HttpStatusCode.Unauthorized, "Shared HTTP rejects missing token");
            none.DefaultRequestHeaders.Authorization = new("Bearer", "wrong");
            using (var r = await none.GetAsync("/health")) check(r.StatusCode == HttpStatusCode.Unauthorized, "Shared HTTP rejects incorrect token");
            using (var req = new HttpRequestMessage(HttpMethod.Get, "/health"))
            { req.Headers.Host = "untrusted.invalid:" + port; using var r = await a.SendAsync(req); check(r.StatusCode == HttpStatusCode.Forbidden, "Shared HTTP rejects untrusted Host"); }
            using (var req = new HttpRequestMessage(HttpMethod.Get, "/health"))
            { req.Headers.Add("Origin", "https://untrusted.invalid"); using var r = await a.SendAsync(req); check(r.StatusCode == HttpStatusCode.Forbidden, "Shared HTTP rejects browser Origin"); }
            var init = await Rpc(a, "initialize", new { protocolVersion = "2025-11-25", capabilities = new { }, clientInfo = new { name = "client-a", version = "1" } });
            check(init.TryGetProperty("result", out _), "Shared HTTP initialize compatibility");
            var tls = await Task.WhenAll(Rpc(a, "tools/list", new { }), Rpc(b, "tools/list", new { }));
            check(tls.All(x => x.GetProperty("result").GetProperty("tools").GetArrayLength() == 13), "Two clients share same thirteen tool contracts");
            var toolNames = tls[0].GetProperty("result").GetProperty("tools").EnumerateArray().Select(t => t.GetProperty("name").GetString()).ToHashSet();
            check(toolNames.Contains("read_completed_bars") && toolNames.Contains("read_completed_bars_by_time") && toolNames.Contains("read_collected_bars")
                && toolNames.Contains("list_panels") && toolNames.Contains("get_usage_guide") && toolNames.Contains("read_current_values"),
                "Tool catalog includes generalized *_bars names plus list_panels, get_usage_guide, and read_current_values");
            check(tls[0].GetProperty("result").GetProperty("tools").EnumerateArray().Count(t => t.GetProperty("annotations").GetProperty("readOnlyHint").GetBoolean()) == 11,
                "Eleven tools declare read-only; collect/cancel declare local writes");
            var read = Data(await Rpc(b, "tools/call", new { name = "read_completed_bars", arguments = new { chart_id = chart, expected_revision = revision, start_index = 0, count = 3, indicator_ids = ids } }));
            check(read.GetProperty("bars").GetArrayLength() == 3, "Shared HTTP reads production fixture reader");
            check(read.GetProperty("indicators")[0].GetProperty("series")[0].GetProperty("values")[1].GetProperty("value").GetString() == "71.444858105774628672998112857", "HTTP retains exact decimal values");
            var timeReply = Data(await Rpc(b, "tools/call", new { name = "read_completed_bars_by_time", arguments = new { chart_id = chart, expected_revision = revision, from_time = "2026-11-25T12:00:00", to_time = "2026-11-25T12:00:00", indicator_ids = ids } }));
            check(timeReply.GetProperty("count").GetInt32() == 2, "HTTP time method defaults preserve both exact-time matches");
            var formErr = await Rpc(b, "tools/call", new { name = "read_completed_bars", arguments = new { chart_id = chart, expected_revision = revision, start_index = 3, count = 1, indicator_ids = ids } });
            check(formErr.GetProperty("result").GetProperty("isError").GetBoolean(), "HTTP tool error for forming bar");
            var job = Data(await Rpc(a, "tools/call", new { name = "collect_completed_history", arguments = new { chart_id = chart, expected_revision = revision, indicator_ids = ids, page_size = 1 } }));
            string dataset = job.GetProperty("datasetId").GetString()!;
            a.Dispose();
            var second = await Rpc(b, "tools/call", new { name = "collect_completed_history", arguments = new { chart_id = chart, expected_revision = revision, indicator_ids = ids, page_size = 1 } });
            check(second.GetProperty("result").GetProperty("isError").GetBoolean(), "Shared collector rejects overlapping same-chart capture");
            string? state = null;
            for (int i = 0; i < 100; i++)
            {
                var status = Data(await Rpc(b, "tools/call", new { name = "get_history_collection", arguments = new { dataset_id = dataset } }));
                state = status.GetProperty("status").GetProperty("state").GetString();
                if (state != "collecting") break; await Task.Delay(50);
            }
            check(state == "complete", "Capture survives starting client's disconnect; second client observes completion");
            var saved = Data(await Rpc(b, "tools/call", new { name = "read_collected_bars", arguments = new { dataset_id = dataset, start_index = 0, count = 3, indicator_ids = ids } }));
            check(saved.GetProperty("bars").GetArrayLength() == 3, "Second client reads first client's saved dataset");
            using var duplicate = Process.Start(pi)!;
            await duplicate.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            check(duplicate.ExitCode != 0 && !p.HasExited, "Singleton lease rejects duplicate shared host without disrupting original");
        }
        finally
        {
            if (!p.HasExited) p.Kill(true);
            await p.WaitForExitAsync();
        }
    }
}
