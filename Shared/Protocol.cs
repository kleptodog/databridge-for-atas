using System.Buffers.Binary;
using System.IO;
using System.Text.Json;

namespace DataBridge.Atas.Bridge;

public sealed record BridgeDescriptor(int Version, string BridgeId, string PipeName, int ProcessId, DateTime HeartbeatUtc);
public sealed record BridgeRequest(string Operation, string? ChartId = null, string? ExpectedRevision = null,
    int StartIndex = 0, int Count = 1, string[]? IndicatorIds = null,
    string? FromTime = null, string? ToTime = null,
    string? TypeName = null, Dictionary<string, string>? Settings = null,
    string? Panel = null, string? SeriesId = null, string? Name = null,
    string? PanelId = null, int? PanelIndex = null, bool? IsPricePanel = null, bool? IncludeMembers = null,
    bool? Visible = null, bool IncludeLastCompleted = false);
public sealed record BridgeReply(bool Ok, object? Data = null, string? Error = null);
public sealed record ChartListing(string ChartId, string Label, string Instrument, string TimeFrame,
    string Revision, int LoadedBars, int LastCompletedIndex, bool Loading, string ReaderVersion,
    ChartMetadata? Metadata = null, HistoryCoverage? HistoryCoverage = null, string[]? Capabilities = null);
public sealed record HistoryCoverage(string? FirstLoadedTime, string? LastCompletedTime, string? TimeKind);
public sealed record ChartMetadata(int SchemaVersion, string ConfigurationHash, bool EssentialFieldsAvailable,
    string? PlatformModuleId, string? Title, string? ChartType, string? NominalSize, string? SizeUnit,
    string? TickSize, string? TickValue, string? RenkoBodyPriceSpan,
    SortedDictionary<string, string?> Configuration, SortedDictionary<string, string> Unavailable, string Coverage);
public sealed record SeriesListing(int Index, string Id, string Name, string Type, bool Numeric,
    bool Hidden, bool Visible, int Count, bool? ShowZeroValue = null);
public sealed record IndicatorListing(string InstanceId, string Name, string CustomName, string Type,
    string Panel, bool Loading, bool Disposed, SeriesListing[] Series,
    SettingsSnapshot Settings, SourceListing Source,
    string? PanelId = null, int? PanelIndex = null, bool? IsPricePanel = null, bool? Visible = null);
public sealed record PanelMemberSummary(string InstanceId, string Name, string CustomName, string Type,
    int TotalSeriesCount, int NumericSeriesCount, bool? Visible = null);
public sealed record PanelListing(string PanelId, int PanelIndex, string Label, bool? IsPricePanel,
    int IndicatorCount, int TotalSeriesCount, int NumericSeriesCount,
    PanelMemberSummary[]? Members = null);
public sealed record AppliedPanelFilters(string? Panel = null, string? PanelId = null,
    int? PanelIndex = null, bool? IsPricePanel = null, bool? Visible = null);
public sealed record SettingsSnapshot(SortedDictionary<string, string?> Values,
    SortedDictionary<string, string> Unavailable, string Coverage);
public sealed record SourceListing(string? Identity, string? Type, string[] OwnerSeries);
public sealed record CandleRow(int Index, string Time, string TimeKind, string Open, string High, string Low, string Close);
public sealed record SeriesValues(int Index, string Id, string Name, string Type, Reading[] Values);
public sealed record Reading(int BarIndex, string Status, string? Value);
public sealed record IndicatorValues(string InstanceId, string Name, string Panel, SeriesValues[] Series);
public sealed class BridgeException(string message) : Exception(message);
public sealed class BridgeRequestTimeoutException(string message, Exception inner) : TimeoutException(message, inner);

public static class Wire
{
    public const int Version = 1;
    public const string PipePrefix = "DataBridge.Atas.v1.";
    public const int MaxFrame = 16 * 1024 * 1024;
    public const int MaxBars = 500;
    public const int MaxCells = 20000;
    public const string CapListPanels = "list_panels";
    public const string CapPanelFilters = "panel_filters";
    public const string CapReadCurrentValues = "read_current_values";
    public const string PanelMembershipChangedMessage = "Panel membership changed during read; retry.";
    public static readonly string[] ReaderCapabilities = [CapListPanels, CapPanelFilters, CapReadCurrentValues];
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public static string RegistryDirectory => Environment.GetEnvironmentVariable("DATABRIDGE_ATAS_BRIDGE_REGISTRY")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DataBridge", "ATAS", "bridges", "v1");
    public static bool HasNewPanelFilter(BridgeRequest request)
        => request.PanelId != null || request.PanelIndex.HasValue || request.IsPricePanel.HasValue || request.Visible.HasValue;
    public static async Task WriteAsync<T>(Stream stream, T message, CancellationToken ct)
    {
        byte[] body = JsonSerializer.SerializeToUtf8Bytes(message, Json);
        if (body.Length > MaxFrame) throw new BridgeException("Response too large; request fewer bars or indicators.");
        byte[] size = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(size, body.Length);
        await stream.WriteAsync(size, ct);
        await stream.WriteAsync(body, ct);
        await stream.FlushAsync(ct);
    }
    public static async Task<T> ReadAsync<T>(Stream stream, CancellationToken ct, int limit = MaxFrame)
    {
        byte[] header = new byte[4];
        await stream.ReadExactlyAsync(header, ct);
        int size = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (size <= 0 || size > limit) throw new BridgeException("Invalid IPC frame length.");
        byte[] body = new byte[size];
        await stream.ReadExactlyAsync(body, ct);
        return JsonSerializer.Deserialize<T>(body, Json) ?? throw new BridgeException("Empty IPC message.");
    }
    public static void CheckRange(int start, int count, int totalBars)
    {
        if (start < 0 || count < 1 || count > MaxBars) throw new BridgeException($"Use start_index >= 0 and count between 1 and {MaxBars}.");
        if ((long)start + count > totalBars - 1L)
            throw new BridgeException("Requested range includes the forming bar or is outside loaded history. Last completed index is " + (totalBars - 2) + ".");
    }
}
