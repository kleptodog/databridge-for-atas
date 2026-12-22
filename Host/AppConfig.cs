using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;

namespace DataBridge.Atas.Host;

public sealed record DataBridgeConfig(int Port, string Token, string HistoryRoot, int CollectionTimeoutMinutes = 60);

public static class AppConfig
{
    public const string ServiceName = "DataBridge.Atas.Host";
    public static readonly string ServiceVersion =
        typeof(AppConfig).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? "1.1.0";
    public const string ConfigEnvVar = "DATABRIDGE_ATAS_CONFIG";
    public const int DefaultPortStart = 4825;
    public const int DefaultPortEnd = 4899;

    public static string DefaultDataDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DataBridge", "ATAS");

    public static string DefaultConfigPath => Path.Combine(DefaultDataDirectory, "config.json");
    public static string DefaultHistoryRoot => Path.Combine(DefaultDataDirectory, "history");
    public static string DefaultLogsDirectory => Path.Combine(DefaultDataDirectory, "logs");

    public static string ResolveConfigPath()
    {
        string? env = Environment.GetEnvironmentVariable(ConfigEnvVar);
        return string.IsNullOrWhiteSpace(env) ? DefaultConfigPath : Path.GetFullPath(env);
    }

    public static string LogsDirectoryFor(string configPath)
        => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(configPath))!, "logs");

    public static void ApplyUserOnlyAcl(string directoryPath)
    {
        if (!OperatingSystem.IsWindows()) return;
        var identity = WindowsIdentity.GetCurrent();
        var userSid = identity.User ?? throw new InvalidOperationException("Unable to determine current Windows user SID.");
        var systemSid = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        var info = new DirectoryInfo(directoryPath);
        var security = new DirectorySecurity();
        security.SetOwner(userSid);
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new FileSystemAccessRule(userSid, FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(systemSid, FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        info.SetAccessControl(security);
    }

    public static int FindFreeLoopbackPort(int start = DefaultPortStart, int end = DefaultPortEnd)
    {
        for (int port = start; port <= end; port++)
        {
            TcpListener? listener = null;
            try
            {
                listener = new TcpListener(IPAddress.Loopback, port);
                listener.Start();
                return port;
            }
            catch (SocketException) { }
            finally { listener?.Stop(); }
        }
        throw new InvalidOperationException($"No free loopback port available in range {start}..{end}.");
    }

    public static DataBridgeConfig Load(string configPath)
    {
        if (!File.Exists(configPath))
            throw new FileNotFoundException("DataBridge configuration file not found.", configPath);
        var config = JsonSerializer.Deserialize<DataBridgeConfig>(File.ReadAllText(configPath))
            ?? throw new InvalidOperationException("Invalid DataBridge configuration.");
        Validate(config);
        return config;
    }

    public static void Validate(DataBridgeConfig config)
    {
        if (config.Port is < 1024 or > 65535)
            throw new InvalidOperationException("Invalid local port in configuration.");
        if (string.IsNullOrEmpty(config.Token) || config.Token.Length < 43)
            throw new InvalidOperationException("Invalid authentication token in configuration.");
        if (string.IsNullOrWhiteSpace(config.HistoryRoot))
            throw new InvalidOperationException("HistoryRoot must not be empty.");
        if (config.CollectionTimeoutMinutes is < 1 or > 240)
            throw new InvalidOperationException("CollectionTimeoutMinutes must be between 1 and 240.");
    }

    public static DataBridgeConfig EnsureInitialized(string? configPath = null)
    {
        string path = string.IsNullOrWhiteSpace(configPath) ? ResolveConfigPath() : Path.GetFullPath(configPath);
        string dir = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(dir);
        ApplyUserOnlyAcl(dir);
        Directory.CreateDirectory(LogsDirectoryFor(path));

        if (File.Exists(path))
        {
            var existing = Load(path);
            Directory.CreateDirectory(existing.HistoryRoot);
            return existing;
        }

        int port = FindFreeLoopbackPort();
        string token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        string historyRoot = string.Equals(dir, Path.GetFullPath(DefaultDataDirectory), StringComparison.OrdinalIgnoreCase)
            ? DefaultHistoryRoot
            : Path.Combine(dir, "history");
        var created = new DataBridgeConfig(port, token, historyRoot, 60);
        Directory.CreateDirectory(historyRoot);
        string temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(created, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temp, path, overwrite: true);
        return created;
    }

    public static async Task<bool> TryStopRunningAsync(string configPath)
    {
        if (!File.Exists(configPath)) return false;
        DataBridgeConfig config;
        try { config = Load(configPath); }
        catch { return false; }

        using var handler = new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false };
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(2) };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", config.Token);
        int pid;
        try
        {
            using var response = await client.GetAsync($"http://127.0.0.1:{config.Port}/health");
            if (!response.IsSuccessStatusCode) return false;
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var root = doc.RootElement;
            if (!root.TryGetProperty("service", out var svc) || svc.GetString() != ServiceName) return false;
            if (!root.TryGetProperty("processId", out var pidEl)) return false;
            pid = pidEl.GetInt32();
        }
        catch { return false; }

        try
        {
            using var process = Process.GetProcessById(pid);
            if (process.HasExited) return false;
            string? exe = process.MainModule?.FileName;
            if (exe is null || !exe.EndsWith("DataBridge.Host.exe", StringComparison.OrdinalIgnoreCase))
                return false;
            process.Kill();
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            return true;
        }
        catch { return false; }
    }
}
