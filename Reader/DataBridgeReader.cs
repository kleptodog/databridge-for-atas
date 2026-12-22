using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using ATAS.Indicators;
using DataBridge.Atas.Bridge;

namespace DataBridge.Atas.Reader;

[DisplayName("DataBridge Reader")]
[Category("Diagnostics")]
public sealed class DataBridgeReader : Indicator, IChartReader
{
    private static readonly string ReaderVersion =
        typeof(DataBridgeReader).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? "1.0.1";
    private static readonly Lazy<BridgeServer> Broker = new(() => new BridgeServer());
    private sealed class Identity { public string Id { get; } = Guid.NewGuid().ToString("N"); }
    private readonly ConditionalWeakTable<object, Identity> _identities = new();
    private long _generation;
    private long _mappingEpoch;
    private readonly HashSet<Indicator> _observed = new(ReferenceEqualityComparer.Instance);
    private int _busy;
    private volatile bool _recalculating = true;
    private volatile bool _disposed;
    private string _chartId = "";
    private string _status = "Waiting for chart attachment.";
    public string ReaderId { get; } = Guid.NewGuid().ToString("N");

    [Display(Name = "Chart label", GroupName = "DataBridge", Order = 0)]
    public string ChartLabel { get; set; } = "";
    [ReadOnly(true), Display(Name = "Chart ID", GroupName = "DataBridge", Order = 1)]
    public string ChartId => _chartId;
    [ReadOnly(true), Display(Name = "Status", GroupName = "DataBridge", Order = 2)]
    public string Status => Broker.IsValueCreated && Broker.Value.LastError is { } error ? _status + " | Last transport error: " + error : _status;

    public DataBridgeReader() : base(true)
    {
        Panel = IndicatorDataProvider.CandlesPanel;
        DataSeries[0].IsHidden = true;
        ((ValueDataSeries)DataSeries[0]).VisualType = VisualMode.Hide;
    }
    protected override void OnInitialize()
    {
        base.OnInitialize();
        _chartId = Broker.Value.Register(this);
        _status = "Registered; waiting for calculations.";
    }
    protected override void OnRecalculate()
    {
        _recalculating = true;
        Interlocked.Increment(ref _generation);
        base.OnRecalculate();
    }
    protected override void OnFinishRecalculate()
    {
        base.OnFinishRecalculate();
        _recalculating = false;
        _status = "Available to DataBridge for ATAS.";
    }
    protected override void OnCalculate(int bar, decimal value) { }
    protected override void OnDispose()
    {
        _disposed = true;
        lock (_observed)
        {
            foreach (var indicator in _observed)
                if (indicator is INotifyPropertyChanged changed) changed.PropertyChanged -= OnSettingChanged;
            _observed.Clear();
        }
        if (Broker.IsValueCreated) Broker.Value.Remove(_chartId);
        base.OnDispose();
    }

    public async Task<object> ExecuteAsync(BridgeRequest request, CancellationToken ct)
    {
        if (_disposed || IsDisposed) throw new BridgeException("Reader disposed.");
        var provider = DataProvider ?? throw new BridgeException("Chart is not attached yet.");
        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0)
            throw new BridgeException("Chart reader busy. Retry after the previous request finishes.");
        var completion = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
        // Some providers synchronously wait for the GUI. Keep that wait off the IPC
        // listener and keep the busy flag until the queued callback actually exits.
        _ = Task.Run(() =>
        {
            try
            {
                provider.DoActionInGuiThread(() =>
                {
                    try
                    {
                        ct.ThrowIfCancellationRequested();
                        if (_disposed || IsDisposed) throw new BridgeException("Reader disposed.");
                        completion.TrySetResult(Capture(request, ct));
                    }
                    catch (Exception e) { completion.TrySetException(e); }
                    finally { Volatile.Write(ref _busy, 0); }
                });
            }
            catch (Exception e) { Volatile.Write(ref _busy, 0); completion.TrySetException(e); }
        });
        return await completion.Task.WaitAsync(ct);
    }

    private string Id(object value) => _identities.GetValue(value, _ => new()).Id;
    private static string Number(decimal x) => x.ToString("G29", CultureInfo.InvariantCulture);
    private CandleRow Candle(int index)
    {
        var c = GetCandle(index);
        return new(index, c.Time.ToString("O", CultureInfo.InvariantCulture), c.Time.Kind.ToString(),
            Number(c.Open), Number(c.High), Number(c.Low), Number(c.Close));
    }
    private string Revision(Action? budget = null, ChartMetadata? metadata = null)
    {
        metadata ??= ChartMetadataCapture.Capture(ChartInfo, InstrumentInfo, budget ?? (() => { }));
        string first = CurrentBar > 0 ? System.Text.Json.JsonSerializer.Serialize(Candle(0), Wire.Json) : "empty";
        string key = $"{ReaderId}|{Interlocked.Read(ref _generation)}|{InstrumentInfo?.Instrument}|{ChartInfo?.TimeFrame}|{metadata.ConfigurationHash}|{first}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
    }
    private ChartListing Chart(Action budget)
    {
        var metadata = ChartMetadataCapture.Capture(ChartInfo, InstrumentInfo, budget);
        var first = CurrentBar > 0 ? Candle(0) : null;
        var last = CurrentBar > 1 ? Candle(CurrentBar - 2) : null;
        return new(_chartId, ChartLabel, InstrumentInfo?.Instrument ?? "", ChartInfo?.TimeFrame ?? "",
            Revision(budget, metadata), CurrentBar, CurrentBar - 2,
            _recalculating || IsLoading || ChartInfo == null, ReaderVersion, metadata,
            new(first?.Time, last?.Time, first?.TimeKind));
    }

    private sealed record Target(Indicator Indicator, string InstanceId, IDataSeries[] Series);
    private Target[] Targets(Indicator[] inventory) => inventory
        .Where(i => i is not DataBridgeReader)
        .Select(i => new Target(i, Id(i), i.IsDisposed ? [] : i.DataSeries.ToArray())).ToArray();
    private void OnSettingChanged(object? sender, PropertyChangedEventArgs e)
    {
        // Calculation/series-size events are not settings. Reconciliation below
        // also compares actual settings, even if an indicator emits no event.
        if (e.PropertyName is "CurrentBar" or "IsLoading" or "LastTime" or "Item[]") return;
        Interlocked.Increment(ref _mappingEpoch);
    }
    private void Observe(Target[] targets)
    {
        lock (_observed)
        {
            if (_disposed) throw new BridgeException("Reader disposed.");
            var active = new HashSet<Indicator>(targets.Select(t => t.Indicator), ReferenceEqualityComparer.Instance);
            foreach (var old in _observed.Where(i => !active.Contains(i)).ToArray())
            {
                if (old is INotifyPropertyChanged notify) notify.PropertyChanged -= OnSettingChanged;
                _observed.Remove(old);
                Interlocked.Increment(ref _mappingEpoch);
            }
            foreach (var current in active)
                if (_observed.Add(current))
                {
                    if (current is INotifyPropertyChanged notify) notify.PropertyChanged += OnSettingChanged;
                    Interlocked.Increment(ref _mappingEpoch);
                }
        }
    }
    private IndicatorListing Describe(Target t, Target[] all, Action check)
    {
        var series = t.Series.Select((s, n) =>
            new SeriesListing(n, s.Id, s.Name, s.GetType().FullName ?? "", s is ValueDataSeries,
                s.IsHidden, s.IsVisible, s.Count)).ToArray();
        var settings = t.Indicator.IsDisposed ? new SettingsSnapshot(new(), new(), "disposed") : IndicatorSettings.Read(t.Indicator, check);
        var source = t.Indicator.IsDisposed ? null : t.Indicator.SourceDataSeries;
        var owners = all.SelectMany(owner => owner.Series.Select((s, n) => (s, owner.InstanceId, n)))
            .Where(p => source != null && ReferenceEquals(p.s, source)).Select(p => p.InstanceId + ":" + p.n).ToArray();
        return new(t.InstanceId, t.Indicator.Name, t.Indicator.CustomName ?? "", t.Indicator.GetType().FullName ?? "", t.Indicator.Panel,
            t.Indicator.IsLoading, t.Indicator.IsDisposed, series, settings,
            new(source == null ? null : Id(source), source?.GetType().FullName, owners));
    }
    private string MappingHash(Target[] targets, IndicatorListing[] listings, long epoch)
    {
        var payload = listings.OrderBy(i => i.InstanceId, StringComparer.Ordinal).Select(i => new
        {
            i.InstanceId, i.Name, i.CustomName, i.Type, i.Panel, i.Disposed, i.Settings, i.Source,
            series = i.Series.Select(s => new { s.Index, s.Id, s.Name, s.Type, s.Numeric,
                identity = Id(targets.Single(t => t.InstanceId == i.InstanceId).Series[s.Index]) })
        });
        string json = System.Text.Json.JsonSerializer.Serialize(new { epoch, payload }, Wire.Json);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json)));
    }
    private static string CombinedRevision(string chartRevision, string mappingRevision)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(chartRevision + ":" + mappingRevision)));

    private object Capture(BridgeRequest request, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        void CheckBudget()
        {
            ct.ThrowIfCancellationRequested();
            if (watch.ElapsedMilliseconds > 250)
                throw new BridgeException("Read exceeded the 250 ms chart work budget; request fewer bars or indicators.");
        }
        var chart = Chart(CheckBudget);
        string chartRevision = chart.Revision;
        if (request.Operation == "list_charts") return chart;
        if (chart.Loading) throw new BridgeException("Chart loading or recalculating. Retry when ready.");
        var chartInfo = ChartInfo ?? throw new BridgeException("Chart detached.");
        var inventory = ChartIndicatorAccess.GetChartIndicators(chartInfo);
        if (inventory.Count(i => i is DataBridgeReader) > 1)
            throw new BridgeException("Multiple readers on this chart. Keep exactly one DataBridge Reader.");
        var all = Targets(inventory);
        Observe(all);
        long mappingEpoch = Interlocked.Read(ref _mappingEpoch);
        var descriptions = all.Select(t => Describe(t, all, CheckBudget)).ToArray();
        string mappingRevision = MappingHash(all, descriptions, mappingEpoch);
        chart = chart with { Revision = CombinedRevision(chartRevision, mappingRevision) };
        void CheckMapping()
        {
            var latest = ChartIndicatorAccess.GetChartIndicators(chartInfo);
            if (inventory.Length != latest.Length || !new HashSet<Indicator>(inventory, ReferenceEqualityComparer.Instance).SetEquals(latest))
                throw new BridgeException("Indicator mapping changed during request. Call list_indicators again.");
            var targets = Targets(latest);
            var descriptionAfter = targets.Select(t => Describe(t, targets, CheckBudget)).ToArray();
            if (mappingRevision != MappingHash(targets, descriptionAfter, Interlocked.Read(ref _mappingEpoch))
                || chartRevision != Revision(CheckBudget) || IsLoading || _recalculating || _disposed)
                throw new BridgeException("Indicator settings or mapping changed during request. Call list_indicators again.");
        }
        if (request.Operation is "list_indicators" or "resolve_indicator")
        {
            CheckMapping(); CheckBudget();
            if (request.Operation == "list_indicators") return new { chart, mappingRevision, indicators = descriptions };
            var matches = IndicatorSettings.Resolve(descriptions, request);
            return new { chart, mappingRevision, status = matches.Length == 0 ? "not-found" : matches.Length == 1 ? "unique" : "ambiguous",
                matches, instructions = "Use returned chart.revision for reads. Never pick the first ambiguous match; refine by panel/settings or choose an explicit instance ID. Public scalar settings do not cover hidden or nested state." };
        }
        bool byTime = request.Operation == "read_completed_bars_by_time";
        if (!byTime && request.Operation != "read_completed_bars") throw new BridgeException("Unknown operation.");
        if (string.IsNullOrWhiteSpace(request.ExpectedRevision) || request.ExpectedRevision != chart.Revision)
            throw new BridgeException("Chart or mapping revision changed (an indicator may have been removed or replaced, added, moved or reconfigured). Call list_indicators or resolve_indicator again.");
        if (!byTime) Wire.CheckRange(request.StartIndex, request.Count, chart.LoadedBars);
        else if (request.Count < 1 || request.Count > Wire.MaxBars)
            throw new BridgeException("page_size must be between 1 and 500.");
        if (request.IndicatorIds is not { Length: > 0 and <= 64 })
            throw new BridgeException("Choose between 1 and 64 existing indicator instance IDs from list_indicators.");
        var requested = new HashSet<string>(request.IndicatorIds, StringComparer.Ordinal);
        if (requested.Count != request.IndicatorIds.Length) throw new BridgeException("Duplicate indicator IDs in request.");
        var selected = all.Where(x => requested.Contains(x.InstanceId)).ToArray();
        if (selected.Length != requested.Count) throw new BridgeException("An indicator was removed or replaced. Call list_indicators again.");
        if ((long)selected.Sum(t => t.Series.Length) * request.Count > Wire.MaxCells)
            throw new BridgeException("Request exceeds 20000 series cells. Request fewer bars or indicators.");
        if (selected.Any(x => x.Indicator.IsLoading || x.Indicator.IsDisposed))
            throw new BridgeException("A selected indicator is loading or disposed. Retry after calculation settles.");

        TimePage? timePage = null;
        DateTime from = default, to = default;
        int[] indices;
        if (byTime)
        {
            from = TimeSelection.Parse(request.FromTime);
            to = TimeSelection.Parse(request.ToTime);
            timePage = TimeSelection.Select(i => GetCandle(i).Time, Math.Max(0, chart.LoadedBars - 1),
                request.StartIndex, request.Count, from, to, CheckBudget);
            indices = timePage.Indices;
        }
        else indices = Enumerable.Range(request.StartIndex, request.Count).ToArray();
        var bars = new CandleRow[indices.Length];
        for (int n = 0; n < bars.Length; n++) { CheckBudget(); bars[n] = Candle(indices[n]); }
        var values = ReadValues(selected, bars, CheckBudget);
        // Check original references and values again, without retaining a second
        // response or converting decimals through floating point.
        CheckUnchanged(selected, bars, values, CheckBudget);
        if (timePage != null) TimeSelection.CheckMatches(i => GetCandle(i).Time,
            request.StartIndex, timePage, from, to, CheckBudget);
        var after = ChartIndicatorAccess.GetChartIndicators(chartInfo);
        if (inventory.Length != after.Length || !new HashSet<Indicator>(inventory, ReferenceEqualityComparer.Instance).SetEquals(after) ||
            !ReferenceEquals(chartInfo, ChartInfo) || chartRevision != Revision(CheckBudget) || chart.LoadedBars != CurrentBar ||
            IsLoading || _recalculating || _disposed)
            throw new BridgeException("Chart or indicator inventory changed during read. Retry with a fresh listing.");
        CheckMapping();
        CheckBudget();
        _status = $"Read {bars.Length} completed bars at {DateTime.UtcNow:HH:mm:ss} UTC.";
        int next = timePage?.ScanEndExclusive ?? request.StartIndex + bars.Length;
        return new
        {
            chart, mappingRevision, capturedUtc = DateTime.UtcNow.ToString("O"), startIndex = request.StartIndex, count = bars.Length,
            nextIndex = next <= chart.LastCompletedIndex ? (int?)next : null,
            timeQuery = timePage == null ? null : new { fromTime = request.FromTime, toTime = request.ToTime,
                endpoints = "inclusive", clock = "raw recorded candle time; no timezone conversion",
                scanStart = request.StartIndex, scanEndExclusive = timePage.ScanEndExclusive },
            consistency = "Two equal observational reads with unchanged candle rows, references and reader revision; not an atomic calculation snapshot.",
            valueSemantics = "Currently stored ValueDataSeries decimals, not point-in-time historical knowledge. Zero is a stored value, not proof of initialization. Candle time kind is preserved; Unspecified is not assumed UTC.",
            bars, indicators = values
        };
    }

    private static Reading Read(IDataSeries series, int index)
    {
        if (series is not ValueDataSeries v) return new(index, "unsupported-series-type", null);
        if (index >= v.Count) return new(index, "out-of-range", null);
        return new(index, "stored", Number(v[index]));
    }
    private static IndicatorValues[] ReadValues(Target[] targets, CandleRow[] bars, Action check)
    {
        return targets.Select(t => new IndicatorValues(t.InstanceId, t.Indicator.Name, t.Indicator.Panel,
            t.Series.Select((s, n) =>
            {
                check();
                var values = new Reading[bars.Length];
                for (int b = 0; b < bars.Length; b++) { if (b % 32 == 0) check(); values[b] = Read(s, bars[b].Index); }
                return new SeriesValues(n, s.Id, s.Name, s.GetType().FullName ?? "", values);
            }).ToArray())).ToArray();
    }
    private void CheckUnchanged(Target[] targets, CandleRow[] bars, IndicatorValues[] values, Action check)
    {
        for (int b = 0; b < bars.Length; b++)
        {
            check();
            if (Candle(bars[b].Index) != bars[b]) throw new BridgeException("A requested candle changed during the read. Retry.");
        }
        for (int i = 0; i < targets.Length; i++)
        {
            check();
            var t = targets[i];
            if (t.Indicator.IsLoading || t.Indicator.IsDisposed) throw new BridgeException("Indicator changed during read. Retry.");
            var series = t.Indicator.DataSeries.ToArray();
            if (series.Length != t.Series.Length || !series.Zip(t.Series).All(p => ReferenceEquals(p.First, p.Second)))
                throw new BridgeException("Indicator series were replaced. Retry with a fresh listing.");
            for (int s = 0; s < series.Length; s++)
                for (int b = 0; b < bars.Length; b++)
                {
                    if (b % 32 == 0) check();
                    if (Read(series[s], bars[b].Index) != values[i].Series[s].Values[b])
                        throw new BridgeException("Indicator values changed between reads. Retry after calculation settles.");
                }
        }
    }
}
