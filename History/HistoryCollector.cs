using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DataBridge.Atas.Bridge;

namespace DataBridge.Atas.History;

public sealed record HistoryPage(CandleRow[] Bars, IndicatorValues[] Indicators);
public sealed record PageEvidence(string File, string Sha256, string PayloadHash, int StartIndex, int Count, string[] IndicatorIds);
public sealed record HistoryManifest(int FormatVersion, string DatasetId, string CreatedUtc, string CompletedUtc,
    ChartListing Chart, int StartIndex, int Count, int Cutoff, string[] IndicatorIds,
    JsonElement InitialInventory, JsonElement FinalInventory, PageEvidence[] Pages, PageEvidence[] VerificationPages,
    string ContentHash, string CollectorAssemblyHash, string Consistency, string ValueSemantics);
public sealed record CollectionState(string DatasetId, string State, string Phase, int CompletedRequests,
    int TotalRequests, int StartIndex, int Count, string ChartId, string CreatedUtc, string UpdatedUtc,
    int OwnerPid, long OwnerStartTicks, string Directory, string? Error = null, string? ManifestHash = null,
    int TransientRetries = 0);

// No ATAS/UI references here. A capture is observational and never advertised as atomic.
public sealed class HistoryCollector
{
    public const string Consistency = "Two complete sequential passes matched every requested candle and stored series value, with stable observed chart/mapping identity. Not an atomic snapshot; historical repainting and unobserved settings remain possible.";
    private const long MaxBytes = 1_000_000_000;
    private readonly Func<BridgeRequest, CancellationToken, Task<JsonElement>> _send;
    private readonly string _root;
    private readonly CancellationToken _shutdown;
    private readonly ConcurrentDictionary<string, Task> _jobs = new();
    private readonly ConcurrentDictionary<string, string> _jobFailures = new();
    private readonly int _pauseMs;
    public int CollectionTimeoutMinutes { get; }
    private static readonly int[] RetryDelaysMs = [250, 500, 1000, 2000];
    private sealed record Plan(JsonElement Inventory, ChartListing Chart, IndicatorListing[] Selected,
        string[][] Batches, int Start, int Count, int PageSize, int Requests);

    public HistoryCollector(Func<BridgeRequest, CancellationToken, Task<JsonElement>> send, string root,
        CancellationToken shutdown = default, int pauseMs = 75, int collectionTimeoutMinutes = 60)
    {
        if (collectionTimeoutMinutes is < 1 or > 240)
            throw new ArgumentOutOfRangeException(nameof(collectionTimeoutMinutes), "Collection timeout must be 1..240 minutes.");
        _send = send; _root = Path.GetFullPath(root); _shutdown = shutdown; _pauseMs = pauseMs;
        CollectionTimeoutMinutes = collectionTimeoutMinutes;
    }

    private static string Hash(byte[] data) => Convert.ToHexString(SHA256.HashData(data));
    private static byte[] Bytes<T>(T value) => JsonSerializer.SerializeToUtf8Bytes(value, Wire.Json);
    private static string Now() => DateTime.UtcNow.ToString("O");
    private string Folder(string id)
    {
        if (!Guid.TryParseExact(id, "N", out _)) throw new BridgeException("Invalid dataset_id.");
        return Path.Combine(_root, id);
    }
    private static async Task<byte[]> ReadFile(string path, CancellationToken ct)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete, 65536, FileOptions.Asynchronous);
        if (stream.Length > Wire.MaxFrame * 2L) throw new BridgeException("Dataset file exceeds the size limit.");
        using var bytes = new MemoryStream(); await stream.CopyToAsync(bytes, ct); return bytes.ToArray();
    }
    private static async Task AtomicState(string dir, CollectionState state)
    {
        string tmp = Path.Combine(dir, "status-" + Guid.NewGuid().ToString("N") + ".tmp");
        await File.WriteAllBytesAsync(tmp, Bytes(state));
        // Windows sync/indexing software can briefly deny replacement even with
        // our readers sharing delete access. Bound retries; never loop forever.
        for (int attempt = 0; ; attempt++)
        {
            try { File.Move(tmp, Path.Combine(dir, "status.json"), true); break; }
            catch (Exception e) when (attempt < 7 && e is IOException or UnauthorizedAccessException)
            { await Task.Delay(50 * (attempt + 1)); }
        }
    }
    private static bool Transient(Exception e) => e is EndOfStreamException or BridgeRequestTimeoutException ||
        e is BridgeException &&
        (e.Message.Contains("Panel busy", StringComparison.OrdinalIgnoreCase) ||
         e.Message.Contains("Panels busy", StringComparison.OrdinalIgnoreCase) ||
         e.Message.Contains("reader busy", StringComparison.OrdinalIgnoreCase) ||
         e.Message.StartsWith("Read exceeded the 250 ms chart work budget", StringComparison.Ordinal) ||
         e.Message == "Chart bridge unavailable or expired. Call list_charts again." ||
         e.Message == Wire.PanelMembershipChangedMessage ||
         // Reader uses this combined error when CurrentBar grows DURING a page.
         // Repeat the original request/revision, never refresh identity: an actual
         // reload/settings/inventory change must still fail the retry's validation.
         e.Message == "Chart or indicator inventory changed during read. Retry with a fresh listing.");

    private async Task<JsonElement> Send(BridgeRequest request, CancellationToken ct,
        Func<Exception, int, int, Task>? onRetry = null, Action? checkCancellation = null)
    {
        for (int attempt = 0; ; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            checkCancellation?.Invoke();
            try { return await _send(request, ct); }
            catch (Exception e) when (!ct.IsCancellationRequested && attempt < RetryDelaysMs.Length && Transient(e))
            {
                int delay = RetryDelaysMs[attempt];
                if (onRetry != null) await onRetry(e, attempt + 1, delay);
                await Task.Delay(delay, ct);
            }
        }
    }
    private async Task<Plan> Prepare(string chartId, string revision, string[] ids, int start, int? count, int pageSize, CancellationToken ct)
    {
        if (ids.Length is < 1 or > 512 || ids.Distinct(StringComparer.Ordinal).Count() != ids.Length)
            throw new BridgeException("Select 1..512 distinct current indicator IDs.");
        if (start < 0 || pageSize is < 1 or > 500) throw new BridgeException("Use start_index >= 0 and page_size 1..500.");
        var inventory = await Send(new("list_indicators", chartId), ct);
        var chart = inventory.GetProperty("chart").Deserialize<ChartListing>(Wire.Json)!;
        if (chart.ChartId != chartId || chart.Revision != revision || chart.Loading)
            throw new BridgeException("Chart or mapping revision changed; resolve the selection again.");
        if (chart.Metadata is not { EssentialFieldsAvailable: true, SchemaVersion: 1 })
            throw new BridgeException("Essential chart metadata unavailable. DataBridge Reader 1.0+ must be loaded; inspect metadata.unavailable or restart ATAS after updating the reader. Older saved datasets remain readable.");
        int rows = count ?? (chart.LastCompletedIndex - start + 1);
        if (rows < 1 || rows > 200_000 || (long)start + rows - 1 > chart.LastCompletedIndex)
            throw new BridgeException("Requested capture must contain 1..200000 loaded completed bars; forming bars are excluded.");
        var all = inventory.GetProperty("indicators").Deserialize<IndicatorListing[]>(Wire.Json)!;
        var selected = ids.Select(id => all.SingleOrDefault(i => i.InstanceId == id)
            ?? throw new BridgeException("Selected indicator was removed or replaced.")).ToArray();
        if (selected.Any(i => i.Loading || i.Disposed)) throw new BridgeException("Selected indicator is loading or disposed.");
        if (selected.Any(i => i.Series.Length == 0)) throw new BridgeException("Selected indicator has no stored series.");
        int totalSeries = selected.Sum(i => i.Series.Length);
        long totalCells = (long)rows * totalSeries;
        if (totalCells > 10_000_000)
        {
            int maxBars = totalSeries > 0 ? (int)(10_000_000L / totalSeries) : 0;
            throw new BridgeException(
                $"Capture exceeds the 10000000 total capture series-cell limit (smaller page_size cannot bypass this limit): " +
                $"{rows} bars x {selected.Length} indicator IDs ({totalSeries} total series) = {totalCells} cells. " +
                $"Select fewer indicators or <= {maxBars} bars (per-page limit is {Wire.MaxCells} cells).");
        }
        // Split both on indicator count and series-cell capacity, including a single very wide indicator.
        var batches = new List<string[]>(); var batch = new List<string>(); int series = 0;
        foreach (var indicator in selected)
        {
            if (indicator.Series.Length > Wire.MaxCells)
                throw new BridgeException($"One indicator ({indicator.InstanceId}) has {indicator.Series.Length} total series, exceeding the {Wire.MaxCells} per-page series-cell limit.");
            if (batch.Count == 64 || series + indicator.Series.Length > Wire.MaxCells)
            { batches.Add(batch.ToArray()); batch.Clear(); series = 0; }
            batch.Add(indicator.InstanceId); series += indicator.Series.Length;
        }
        if (batch.Count > 0) batches.Add(batch.ToArray());
        int largest = batches.Max(b => selected.Where(i => b.Contains(i.InstanceId)).Sum(i => i.Series.Length));
        int size = Math.Min(pageSize, Wire.MaxCells / largest);
        int requests = checked(((rows + size - 1) / size) * batches.Count * 2);
        return new(inventory.Clone(), chart, selected, batches.ToArray(), start, rows, size, requests);
    }

    public async Task<CollectionState> StartAsync(string chartId, string revision, string[] ids,
        int start, int? count, int pageSize, CancellationToken ct)
    {
        var plan = await Prepare(chartId, revision, ids, start, count, pageSize, ct);
        Directory.CreateDirectory(_root);
        Directory.CreateDirectory(Path.Combine(_root, "locks"));
        FileStream lease;
        try { lease = new FileStream(Path.Combine(_root, "locks", Hash(Encoding.UTF8.GetBytes(chartId)) + ".lock"),
            FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException) { throw new BridgeException("A collection is already running for this chart. Wait or cancel it before starting another."); }
        string id = Guid.NewGuid().ToString("N"), dir = Folder(id), created = Now();
        try
        {
            Directory.CreateDirectory(dir);
            var state = new CollectionState(id, "collecting", "capture", 0, plan.Requests, plan.Start, plan.Count,
                chartId, created, created, Environment.ProcessId, Process.GetCurrentProcess().StartTime.ToUniversalTime().Ticks, dir);
            await File.WriteAllBytesAsync(Path.Combine(dir, "initial-inventory.json"), Bytes(plan.Inventory), ct);
            await File.WriteAllBytesAsync(Path.Combine(dir, "collection-policy.json"), Bytes(new {
                collectionTimeoutMinutes = CollectionTimeoutMinutes, retryDelaysMs = RetryDelaysMs,
                requestedPageSize = pageSize, effectivePageSize = plan.PageSize,
                transientErrors = new[] { "reader/panel busy", "panel membership changed during read", "250 ms chart work budget", "EndOfStreamException", "bridge request/connection timeout", "bridge unavailable/expired (same frozen chart identity only)", "in-page chart/inventory race (retry original revision only)" },
                cutoffIndex = plan.Start + plan.Count - 1,
                appendPolicy = "Frozen cutoff; appends after cutoff do not extend capture. Retry rejected pages with ORIGINAL revision, never silently refresh identity.",
                adaptivePaging = false, automaticResume = false
            }), ct);
            await AtomicState(dir, state);
            var task = Task.Run(() => Run(plan, state, lease), CancellationToken.None);
            _jobs[id] = task;
            _ = task.ContinueWith(completed =>
            {
                if (completed.IsFaulted) _jobFailures[id] = completed.Exception!.GetBaseException().Message;
                _jobs.TryRemove(id, out var ignored);
            }, TaskScheduler.Default);
            return state;
        }
        catch { lease.Dispose(); throw; }
    }
    private static void CheckChart(JsonElement reply, Plan plan)
    {
        var chart = reply.GetProperty("chart").Deserialize<ChartListing>(Wire.Json)!;
        if (chart.ChartId != plan.Chart.ChartId || chart.Revision != plan.Chart.Revision ||
            chart.Instrument != plan.Chart.Instrument || chart.TimeFrame != plan.Chart.TimeFrame ||
            chart.ReaderVersion != plan.Chart.ReaderVersion || chart.Loading ||
            chart.Metadata?.ConfigurationHash != plan.Chart.Metadata?.ConfigurationHash ||
            chart.Metadata?.EssentialFieldsAvailable != true ||
            chart.LastCompletedIndex < plan.Start + plan.Count - 1)
            throw new BridgeException("Chart identity, history or mapping changed during collection; start a new dataset.");
    }
    private static HistoryPage CheckedPage(JsonElement reply, Plan plan, string[] ids, int start, int count)
    {
        CheckChart(reply, plan);
        var bars = reply.GetProperty("bars").Deserialize<CandleRow[]>(Wire.Json)!;
        if (reply.GetProperty("startIndex").GetInt32() != start || reply.GetProperty("count").GetInt32() != count ||
            bars.Length != count || !bars.Select(b => b.Index).SequenceEqual(Enumerable.Range(start, count)))
            throw new BridgeException("Missing, duplicated or reordered candle indices.");
        var indicators = reply.GetProperty("indicators").Deserialize<IndicatorValues[]>(Wire.Json)!;
        if (indicators.Length != ids.Length || !indicators.Select(i => i.InstanceId).Order().SequenceEqual(ids.Order()))
            throw new BridgeException("Returned indicator identities do not match selection.");
        foreach (var indicator in indicators)
        {
            var expected = plan.Selected.Single(i => i.InstanceId == indicator.InstanceId);
            if (indicator.Series.Length != expected.Series.Length || indicator.Series.Select(s => s.Index).Distinct().Count() != indicator.Series.Length)
                throw new BridgeException("Series inventory changed.");
            foreach (var s in indicator.Series)
            {
                var definition = expected.Series.SingleOrDefault(x => x.Index == s.Index);
                if (definition == null || definition.Id != s.Id || definition.Type != s.Type ||
                    s.Values.Length != count || !s.Values.Select(v => v.BarIndex).SequenceEqual(bars.Select(b => b.Index)))
                    throw new BridgeException("Series identity or row alignment changed.");
                foreach (var v in s.Values)
                    if (v.Status == "stored" ? !decimal.TryParse(v.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out _) :
                        v.Status is not ("out-of-range" or "unsupported-series-type") || v.Value != null)
                        throw new BridgeException("Invalid value/status contract.");
            }
        }
        return new(bars, indicators.OrderBy(i => i.InstanceId, StringComparer.Ordinal)
            .Select(i => i with { Series = i.Series.OrderBy(s => s.Index).ToArray() }).ToArray());
    }
    private async Task Run(Plan plan, CollectionState state, FileStream lease)
    {
        using (lease)
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(_shutdown))
        {
            timeout.CancelAfter(TimeSpan.FromMinutes(CollectionTimeoutMinutes));
            var ct = timeout.Token;
            var captured = new List<PageEvidence>(); var verified = new List<PageEvidence>();
            string dir = state.Directory; long bytesWritten = 0;
            void CheckCancellation()
            {
                ct.ThrowIfCancellationRequested();
                if (File.Exists(Path.Combine(dir, "cancel.request"))) throw new OperationCanceledException("Collection cancelled by request.");
            }
            Task<JsonElement> Request(BridgeRequest request) => Send(request, ct, async (error, attempt, delay) => {
                CheckCancellation();
                state = state with { TransientRetries = state.TransientRetries + 1, UpdatedUtc = Now() };
                var entry = new { utc = Now(), operation = request.Operation, startIndex = request.StartIndex,
                    count = request.Count, indicatorIds = request.IndicatorIds, retry = attempt,
                    delayMs = delay, errorType = error.GetType().Name, error = error.Message };
                await File.AppendAllTextAsync(Path.Combine(dir, "retries.jsonl"),
                    JsonSerializer.Serialize(entry, Wire.Json) + "\n", ct);
            }, CheckCancellation);
            try
            {
                for (int pass = 0; pass < 2; pass++)
                {
                    CheckCancellation();
                    CheckChart(await Request(new("list_indicators", plan.Chart.ChartId)), plan);
                    int ordinal = 0;
                    for (int start = plan.Start; start < plan.Start + plan.Count; start += plan.PageSize)
                    {
                        int count = Math.Min(plan.PageSize, plan.Start + plan.Count - start);
                        string? candleHash = null;
                        foreach (var batch in plan.Batches)
                        {
                            CheckCancellation();
                            var reply = await Request(new("read_completed_bars", plan.Chart.ChartId, plan.Chart.Revision, start, count, batch));
                            var page = CheckedPage(reply, plan, batch, start, count);
                            string barHash = Hash(Bytes(page.Bars));
                            if (candleHash != null && candleHash != barHash) throw new BridgeException("Candle rows changed between indicator batches.");
                            candleHash = barHash;
                            string payloadHash = Hash(Bytes(page));
                            byte[] raw = Bytes(reply);
                            bytesWritten += raw.Length;
                            if (bytesWritten > MaxBytes) throw new BridgeException("Capture exceeds the 1 GB evidence limit.");
                            string file = $"{(pass == 0 ? "capture" : "verify")}-{ordinal:D6}.json";
                            await File.WriteAllBytesAsync(Path.Combine(dir, file), raw, ct);
                            var evidence = new PageEvidence(file, Hash(raw), payloadHash, start, count, batch);
                            if (pass == 0) captured.Add(evidence);
                            else
                            {
                                verified.Add(evidence);
                                if (captured[ordinal].PayloadHash != payloadHash)
                                    throw new BridgeException($"History values or candles changed between full passes at index {start}; dataset is incomplete.");
                            }
                            ordinal++;
                            state = state with { Phase = pass == 0 ? "capture" : "verification", CompletedRequests = state.CompletedRequests + 1, UpdatedUtc = Now() };
                            await AtomicState(dir, state);
                            if (_pauseMs > 0) await Task.Delay(_pauseMs, ct);
                        }
                    }
                }
                CheckCancellation();
                var final = await Request(new("list_indicators", plan.Chart.ChartId));
                CheckChart(final, plan);
                CheckCancellation();
                string assembly = typeof(HistoryCollector).Assembly.Location;
                var manifest = new HistoryManifest(1, state.DatasetId, state.CreatedUtc, Now(), plan.Chart,
                    plan.Start, plan.Count, plan.Start + plan.Count - 1, plan.Selected.Select(i => i.InstanceId).ToArray(),
                    plan.Inventory, final.Clone(), captured.ToArray(), verified.ToArray(),
                    Hash(Encoding.UTF8.GetBytes(string.Join("\n", captured.Select(p => p.PayloadHash)))),
                    Hash(await File.ReadAllBytesAsync(assembly, ct)), Consistency,
                    "Currently stored values; decimals retained as strings; missing/unsupported are not zero; no historical non-repainting or execution claim.");
                byte[] content = Bytes(manifest);
                string temporary = Path.Combine(dir, "manifest.tmp");
                await File.WriteAllBytesAsync(temporary, content, ct);
                CheckCancellation();
                File.Move(temporary, Path.Combine(dir, "manifest.json"));
                state = state with { State = "complete", Phase = "complete", UpdatedUtc = Now(), ManifestHash = Hash(content) };
                await AtomicState(dir, state);
            }
            catch (Exception e)
            {
                string error = timeout.IsCancellationRequested && !_shutdown.IsCancellationRequested
                    ? $"Collection exceeded its {CollectionTimeoutMinutes}-minute timeout. Partial data is not a complete dataset."
                    : e.Message;
                bool cancelled = ct.IsCancellationRequested || File.Exists(Path.Combine(dir, "cancel.request"));
                if (e is OperationCanceledException && !cancelled)
                    error = "An individual reader operation was cancelled without a collection cancellation: " + e.Message;
                state = state with { State = cancelled ? "cancelled" : "failed", Phase = "incomplete", UpdatedUtc = Now(), Error = error, ManifestHash = null };
                await AtomicState(dir, state);
            }
        }
    }

    public async Task<CollectionState> StatusAsync(string id, CancellationToken ct)
    {
        var status = JsonSerializer.Deserialize<CollectionState>(await ReadFile(Path.Combine(Folder(id), "status.json"), ct), Wire.Json)
            ?? throw new BridgeException("Invalid collection status.");
        if (_jobFailures.TryGetValue(id, out var failure))
            return status with { State = "failed", Phase = "incomplete", Error = "Could not persist final status: " + failure, ManifestHash = null };
        if (status.State == "collecting")
        {
            bool alive;
            try { using var p = Process.GetProcessById(status.OwnerPid); alive = !p.HasExited && p.StartTime.ToUniversalTime().Ticks == status.OwnerStartTicks; }
            catch (ArgumentException) { alive = false; }
            if (!alive) status = status with { State = "interrupted", Phase = "incomplete", Error = "Owning MCP host exited. Start a new capture; partial data is not reusable." };
        }
        return status;
    }
    public async Task<CollectionState> CancelAsync(string id, CancellationToken ct)
    {
        var state = await StatusAsync(id, ct);
        if (state.State == "collecting") await File.WriteAllTextAsync(Path.Combine(Folder(id), "cancel.request"), Now(), ct);
        return state with { Phase = state.State == "collecting" ? "cancellation-requested" : state.Phase };
    }
    public async Task<object> ListAsync(CancellationToken ct)
    {
        var states = new List<CollectionState>(); var unavailable = new List<object>();
        if (Directory.Exists(_root))
            foreach (var dir in Directory.EnumerateDirectories(_root).Where(d => Guid.TryParseExact(Path.GetFileName(d), "N", out _)))
            {
                try { states.Add(await StatusAsync(Path.GetFileName(dir), ct)); }
                catch (Exception e) when (e is IOException or JsonException or BridgeException)
                { unavailable.Add(new { directory = dir, error = e.Message }); }
            }
        return new { datasets = states.OrderByDescending(s => s.CreatedUtc), unavailable };
    }
    public async Task<HistoryManifest> ManifestAsync(string id, CancellationToken ct)
    {
        var state = await StatusAsync(id, ct);
        if (state.State != "complete") throw new BridgeException("Dataset is not complete: " + state.State);
        var bytes = await ReadFile(Path.Combine(Folder(id), "manifest.json"), ct);
        if (Hash(bytes) != state.ManifestHash) throw new BridgeException("Saved manifest hash mismatch.");
        var manifest = JsonSerializer.Deserialize<HistoryManifest>(bytes, Wire.Json)!;
        if (manifest.DatasetId != id || manifest.FormatVersion != 1) throw new BridgeException("Saved dataset identity or format mismatch.");
        return manifest;
    }
    public async Task<object> ReadAsync(string id, int start, int count, string[] ids, CancellationToken ct)
    {
        var manifest = await ManifestAsync(id, ct);
        if (count is < 1 or > 500 || start < manifest.StartIndex || (long)start + count > (long)manifest.StartIndex + manifest.Count)
            throw new BridgeException("Requested rows are outside the saved dataset, or count is not 1..500.");
        if (ids.Length is < 1 or > 64 || ids.Distinct().Count() != ids.Length || ids.Any(i => !manifest.IndicatorIds.Contains(i)))
            throw new BridgeException("Select 1..64 distinct indicator IDs included in the dataset.");
        var definitions = manifest.InitialInventory.GetProperty("indicators").Deserialize<IndicatorListing[]>(Wire.Json)!;
        if ((long)definitions.Where(i => ids.Contains(i.InstanceId)).Sum(i => i.Series.Length) * count > Wire.MaxCells)
            throw new BridgeException("Saved read exceeds 20000 series cells.");
        var bars = new SortedDictionary<int, CandleRow>();
        var rows = new Dictionary<(string, int), List<Reading>>();
        var templates = new Dictionary<string, IndicatorValues>();
        foreach (var entry in manifest.Pages.Where(p => p.StartIndex < start + count && p.StartIndex + p.Count > start && p.IndicatorIds.Any(ids.Contains)))
        {
            if (Path.GetFileName(entry.File) != entry.File) throw new BridgeException("Invalid saved page path.");
            byte[] bytes = await ReadFile(Path.Combine(Folder(id), entry.File), ct);
            if (Hash(bytes) != entry.Sha256) throw new BridgeException("Saved page hash mismatch: " + entry.File);
            using var doc = JsonDocument.Parse(bytes);
            foreach (var bar in doc.RootElement.GetProperty("bars").Deserialize<CandleRow[]>(Wire.Json)!.Where(b => b.Index >= start && b.Index < start + count))
            { if (bars.TryGetValue(bar.Index, out var old) && old != bar) throw new BridgeException("Saved candles disagree between batches."); bars[bar.Index] = bar; }
            foreach (var indicator in doc.RootElement.GetProperty("indicators").Deserialize<IndicatorValues[]>(Wire.Json)!.Where(i => ids.Contains(i.InstanceId)))
            {
                templates[indicator.InstanceId] = indicator;
                foreach (var s in indicator.Series)
                {
                    var key = (indicator.InstanceId, s.Index);
                    if (!rows.TryGetValue(key, out var values)) rows[key] = values = [];
                    values.AddRange(s.Values.Where(v => v.BarIndex >= start && v.BarIndex < start + count));
                }
            }
        }
        if (!bars.Keys.SequenceEqual(Enumerable.Range(start, count)) || templates.Count != ids.Length ||
            rows.Values.Any(v => !v.Select(x => x.BarIndex).Order().SequenceEqual(bars.Keys)))
            throw new BridgeException("Saved row coverage is incomplete or duplicated.");
        var indicators = ids.Select(i => templates[i] with { Series = templates[i].Series.Select(s => s with { Values = rows[(i, s.Index)].OrderBy(v => v.BarIndex).ToArray() }).ToArray() }).ToArray();
        return new { datasetId = id, manifest.ContentHash, manifest.Chart, startIndex = start, count,
            nextIndex = start + count <= manifest.Cutoff ? (int?)(start + count) : null,
            bars = bars.Values.ToArray(), indicators, consistency = Consistency, source = "Frozen saved capture; no live ATAS request." };
    }
}
