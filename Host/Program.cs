using System.Net;
using System.Security.Cryptography;
using System.Text;
using DataBridge.Atas.Bridge;
using DataBridge.Atas.History;
using DataBridge.Atas.Host;
using ModelContextProtocol.AspNetCore;

string configPath = AppConfig.ResolveConfigPath();
string logsDir = AppConfig.LogsDirectoryFor(configPath);

void WriteLog(string level, string message)
{
    try
    {
        Directory.CreateDirectory(logsDir);
        string line = $"{DateTime.UtcNow:O} [{level}] {message}{Environment.NewLine}";
        File.AppendAllText(Path.Combine(logsDir, $"host-{DateTime.UtcNow:yyyyMMdd}.log"), line);
    }
    catch { }
}

if (args is ["--init"])
{
    try
    {
        var initialized = AppConfig.EnsureInitialized(configPath);
        WriteLog("INFO", $"Configuration initialized (port={initialized.Port}, timeout={initialized.CollectionTimeoutMinutes}m).");
        return 0;
    }
    catch (Exception e)
    {
        WriteLog("ERROR", "Initialization failed: " + e.Message);
        return 1;
    }
}

if (args is ["--stop"])
{
    try
    {
        bool stopped = await AppConfig.TryStopRunningAsync(configPath);
        WriteLog("INFO", stopped ? "Stopped running host instance." : "No matching running host instance found.");
        return 0;
    }
    catch (Exception e)
    {
        WriteLog("ERROR", "Stop failed: " + e.Message);
        return 1;
    }
}

DataBridgeConfig config;
try
{
    config = AppConfig.EnsureInitialized(configPath);
}
catch (Exception e)
{
    WriteLog("ERROR", "Failed to load/initialize config: " + e.Message);
    return 1;
}

FileStream lease;
try
{
    lease = new FileStream(Path.Combine(Path.GetDirectoryName(configPath)!, "host.lock"),
        FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
}
catch (IOException)
{
    WriteLog("WARN", "Another DataBridge.Host instance already holds host.lock; exiting.");
    return 2;
}

using (lease)
{
    try
    {
        var tokenHash = SHA256.HashData(Encoding.UTF8.GetBytes("Bearer " + config.Token));
        var builder = WebApplication.CreateBuilder(args);
        builder.Logging.ClearProviders();
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.WebHost.ConfigureKestrel(o =>
        {
            o.Listen(IPAddress.Loopback, config.Port);
            o.Limits.MaxRequestBodySize = 2 * 1024 * 1024;
        });
        builder.Services.AddSingleton<BridgeClient>();
        builder.Services.AddSingleton(sp => new HistoryCollector(sp.GetRequiredService<BridgeClient>().ForChartAsync,
            config.HistoryRoot, sp.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping,
            collectionTimeoutMinutes: config.CollectionTimeoutMinutes));
        builder.Services.AddMcpServer(o =>
            {
                o.ServerInstructions = "DataBridge for ATAS exposes completed-bar indicator reads (forming bar excluded), explicit read_current_values for the forming bar, and local frozen captures. Call get_usage_guide for compact workflows, exact parameters, tool-name topics, and pagination rules. For live reads, call list_indicators or resolve_indicator for chart.revision first; offline reads of frozen datasets use saved IDs with no live chart.";
            })
            .WithHttpTransport(o => o.SessionMode = HttpServerSessionMode.Stateless)
            .WithTools<IndicatorTools>();
        var app = builder.Build();
        // Loopback binding plus explicit Host/Origin/auth checks: no public or browser endpoint.
        app.Use(async (ctx, next) =>
        {
            if (ctx.Connection.RemoteIpAddress is not { } ip || !IPAddress.IsLoopback(ip) ||
                ctx.Request.Host.Port != config.Port || ctx.Request.Host.Host is not ("127.0.0.1" or "localhost"))
            { ctx.Response.StatusCode = 403; return; }
            if (ctx.Request.Headers.ContainsKey("Origin"))
            { ctx.Response.StatusCode = 403; return; }
            var supplied = ctx.Request.Headers.Authorization.ToString();
            if (supplied.Length > 512 || !CryptographicOperations.FixedTimeEquals(tokenHash,
                SHA256.HashData(Encoding.UTF8.GetBytes(supplied))))
            { ctx.Response.StatusCode = 401; return; }
            ctx.Response.Headers.CacheControl = "no-store";
            await next(ctx);
        });
        // Validate before accepting requests, including the configured collection deadline.
        _ = app.Services.GetRequiredService<HistoryCollector>();
        app.MapGet("/health", () => new
        {
            service = AppConfig.ServiceName,
            version = AppConfig.ServiceVersion,
            processId = Environment.ProcessId,
            port = config.Port,
            transport = "streamable-http",
            lifetime = "independent of clients",
            collectionTimeoutMinutes = config.CollectionTimeoutMinutes
        });
        app.MapMcp("/mcp");
        WriteLog("INFO", $"Starting {AppConfig.ServiceName} v{AppConfig.ServiceVersion} on 127.0.0.1:{config.Port} (PID {Environment.ProcessId}).");
        await app.RunAsync();
        return 0;
    }
    catch (Exception e)
    {
        WriteLog("ERROR", "Host terminated with error: " + e.Message);
        return 1;
    }
}
