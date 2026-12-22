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
        ?? "1.1.0";
    private static readonly Lazy<BridgeServer> Broker = new(() => new BridgeServer());
    private sealed class Identity { public string Id { get; } = Guid.NewGuid().ToString("N"); }
    private readonly ConditionalWeakTable<object, Identity> _identities = new();
    // Classic and ATAS X create one CustomIndicatorWrapper(Id="Chart") per indicator
    // placed on the price chart. Group all IsChart==true wrappers under one stable
    // runtime panel identity for this reader instance.
    private readonly object _pricePanelIdentity = new();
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
    private string FirstBarIdentity(int loadedBars)
    {
        if (loadedBars <= 0) return "empty";
        var c = GetCandle(0);
        if (loadedBars == 1)
        {
            // While bar 0 is still forming, omit OHLC so live ticks do not invalidate
            // expected_revision. Once CurrentBar >= 2, switch to full Candle(0) so the
            // first bar close forces fresh discovery.
            return System.Text.Json.JsonSerializer.Serialize(new
            {
                index = 0,
                time = c.Time.ToString("O", CultureInfo.InvariantCulture),
                timeKind = c.Time.Kind.ToString()
            }, Wire.Json);
        }
        return System.Text.Json.JsonSerializer.Serialize(Candle(0), Wire.Json);
    }
    private string Revision(Action? budget = null, ChartMetadata? metadata = null, int? loadedBarsOverride = null)
    {
        metadata ??= ChartMetadataCapture.Capture(ChartInfo, InstrumentInfo, budget ?? (() => { }));
        int count = loadedBarsOverride ?? CurrentBar;
        string first = FirstBarIdentity(count);
        string key = $"{ReaderId}|{Interlocked.Read(ref _generation)}|{InstrumentInfo?.Instrument}|{ChartInfo?.TimeFrame}|{metadata.ConfigurationHash}|{first}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
    }
    private ChartListing Chart(Action budget, int loadedBars)
    {
        var metadata = ChartMetadataCapture.Capture(ChartInfo, InstrumentInfo, budget);
        var first = loadedBars > 0 ? Candle(0) : null;
        var last = loadedBars > 1 ? Candle(loadedBars - 2) : null;
        return new(_chartId, ChartLabel, InstrumentInfo?.Instrument ?? "", ChartInfo?.TimeFrame ?? "",
            Revision(budget, metadata, loadedBars), loadedBars, loadedBars - 2,
            _recalculating || IsLoading || ChartInfo == null, ReaderVersion, metadata,
            new(first?.Time, last?.Time, first?.TimeKind), Wire.ReaderCapabilities);
    }

    private sealed record LogicalPanel(string PanelId, int PanelIndex, string Label, bool? IsPricePanel, Indicator[] Members);
    private sealed record Target(Indicator Indicator, string InstanceId, IDataSeries[] Series,
        string PanelId, int PanelIndex, bool? IsPricePanel);
    private sealed record PanelLayoutKey(string PanelId, int PanelIndex, string Label, bool? IsPricePanel, string[] MemberIds);

    private LogicalPanel[] BuildLogicalPanels(ChartPanelSnapshot[] rawPanels)
    {
        // Detect multiple DataBridge Readers across ALL raw panels BEFORE excluding them.
        int readerCount = 0;
        foreach (var raw in rawPanels)
            foreach (var indicator in raw.Indicators)
                if (indicator is DataBridgeReader) readerCount++;
        if (readerCount > 1)
            throw new BridgeException("Multiple readers on this chart. Keep exactly one DataBridge Reader.");

        var result = new List<LogicalPanel>(rawPanels.Length);
        int priceGroupIndex = -1;
        List<Indicator>? priceMembers = null;
        foreach (var raw in rawPanels)
        {
            if (raw.IsChart == true)
            {
                if (priceGroupIndex < 0)
                {
                    priceGroupIndex = result.Count;
                    priceMembers = [];
                    result.Add(new LogicalPanel(Id(_pricePanelIdentity), priceGroupIndex, IndicatorDataProvider.CandlesPanel, true, []));
                }
                foreach (var indicator in raw.Indicators)
                    if (indicator is not DataBridgeReader) priceMembers!.Add(indicator);
            }
            else
            {
                // Three-valued Kleene OR on bool?:
                //   either true  -> true  (IsChart or OverlayOnPrice)
                //   both false   -> false
                //   all others   -> null  (both unavailable, or one unavailable and the other false)
                bool? isPricePanel = raw.IsChart | raw.OverlayOnPrice;
                var members = raw.Indicators.Where(i => i is not DataBridgeReader).ToArray();
                result.Add(new LogicalPanel(Id(raw.Panel), result.Count, raw.PlatformPanelId ?? "", isPricePanel, members));
            }
        }
        if (priceGroupIndex >= 0)
            result[priceGroupIndex] = result[priceGroupIndex] with { Members = priceMembers!.ToArray() };
        return result.ToArray();
    }

    private PanelLayoutKey[] BuildLayoutKeys(LogicalPanel[] panels) => panels
        .Select(p => new PanelLayoutKey(
            p.PanelId,
            p.PanelIndex,
            p.Label,
            p.IsPricePanel,
            p.Members.Select(Id).OrderBy(x => x, StringComparer.Ordinal).ToArray()))
        .ToArray();

    private static bool LayoutsEqual(PanelLayoutKey[] a, PanelLayoutKey[] b)
    {
        if (a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++)
        {
            if (a[i].PanelId != b[i].PanelId || a[i].PanelIndex != b[i].PanelIndex
                || a[i].Label != b[i].Label || a[i].IsPricePanel != b[i].IsPricePanel
                || !a[i].MemberIds.SequenceEqual(b[i].MemberIds, StringComparer.Ordinal))
                return false;
        }
        return true;
    }

    private Target[] Targets(LogicalPanel[] panels)
    {
        var result = new List<Target>();
        foreach (var panel in panels)
        {
            foreach (var indicator in panel.Members)
            {
                result.Add(new Target(
                    indicator,
                    Id(indicator),
                    indicator.IsDisposed ? [] : indicator.DataSeries.ToArray(),
                    panel.PanelId,
                    panel.PanelIndex,
                    panel.IsPricePanel));
            }
        }
        return result.ToArray();
    }

    private static Dictionary<object, string[]> BuildOwnerIndex(Target[] all)
    {
        var map = new Dictionary<object, List<string>>(ReferenceEqualityComparer.Instance);
        foreach (var owner in all)
        {
            for (int n = 0; n < owner.Series.Length; n++)
            {
                var s = owner.Series[n];
                if (!map.TryGetValue(s, out var list))
                    map[s] = list = [];
                list.Add(owner.InstanceId + ":" + n);
            }
        }
        var result = new Dictionary<object, string[]>(map.Count, ReferenceEqualityComparer.Instance);
        foreach (var pair in map)
            result[pair.Key] = pair.Value.ToArray();
        return result;
    }

    private void OnSettingChanged(object? sender, PropertyChangedEventArgs e)
    {
        // Calculation/series-size events are not settings. Reconciliation below
        // also compares actual settings, even if an indicator emits no event.
        if (e.PropertyName is "CurrentBar" or "IsLoading" or "LastTime" or "Item[]" or "Visible") return;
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
    private IndicatorListing Describe(Target t, Dictionary<object, string[]> ownerIndex, Action check)
    {
        var series = t.Series.Select((s, n) =>
            new SeriesListing(n, s.Id, s.Name, s.GetType().FullName ?? "", s is ValueDataSeries,
                s.IsHidden, s.IsVisible, s.Count, s is ValueDataSeries vds ? vds.ShowZeroValue : null)).ToArray();
        var settings = t.Indicator.IsDisposed ? new SettingsSnapshot(new(), new(), "disposed") : IndicatorSettings.Read(t.Indicator, check);
        var source = t.Indicator.IsDisposed ? null : t.Indicator.SourceDataSeries;
        string[] owners = source != null && ownerIndex.TryGetValue(source, out var found) ? found : [];
        return new(t.InstanceId, t.Indicator.Name, t.Indicator.CustomName ?? "", t.Indicator.GetType().FullName ?? "", t.Indicator.Panel,
            t.Indicator.IsLoading, t.Indicator.IsDisposed, series, settings,
            new(source == null ? null : Id(source), source?.GetType().FullName, owners),
            t.PanelId, t.PanelIndex, t.IsPricePanel, t.Indicator.Visible);
    }
    private string MappingHash(Target[] targets, IndicatorListing[] listings, PanelLayoutKey[] layout, long epoch)
    {
        var targetById = new Dictionary<string, Target>(targets.Length, StringComparer.Ordinal);
        foreach (var t in targets) targetById[t.InstanceId] = t;
        var payload = listings.OrderBy(i => i.InstanceId, StringComparer.Ordinal).Select(i =>
        {
            var target = targetById[i.InstanceId];
            return new
            {
                i.InstanceId, i.Name, i.CustomName, i.Type, i.Panel, i.PanelId, i.PanelIndex, i.IsPricePanel,
                i.Disposed, i.Settings, i.Source,
                series = i.Series.Select(s => new { s.Index, s.Id, s.Name, s.Type, s.Numeric,
                    identity = Id(target.Series[s.Index]) })
            };
        });
        // Volatile UI flags (IsHidden, Collapsed) are intentionally NOT included in layout or payload.
        string json = System.Text.Json.JsonSerializer.Serialize(new { epoch, layout, payload }, Wire.Json);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json)));
    }
    private static string CombinedRevision(string chartRevision, string mappingRevision)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(chartRevision + ":" + mappingRevision)));

    private object BuildScope(BridgeRequest request, IndicatorListing[] allDescriptions, IndicatorListing[] returned, LogicalPanel[] panels, bool isResolve)
    {
        bool hasResolveConstraint = isResolve && (
            !string.IsNullOrWhiteSpace(request.TypeName)
            || !string.IsNullOrWhiteSpace(request.Name)
            || request.SeriesId != null
            || (request.Settings != null && request.Settings.Count > 0));
        bool anyFilter = request.Panel != null || Wire.HasNewPanelFilter(request) || hasResolveConstraint;
        bool stalePanelId = request.PanelId != null && !panels.Any(p => p.PanelId == request.PanelId);

        // Chart-wide unknown counts vs excluded-after-other-filters counts.
        int unknownPriceChartWide = allDescriptions.Count(i => !i.IsPricePanel.HasValue);
        int unknownVisibleChartWide = allDescriptions.Count(i => !i.Visible.HasValue);

        IEnumerable<IndicatorListing> MatchExceptIsPrice(IEnumerable<IndicatorListing> src)
        {
            var q = IndicatorSettings.FilterByPanel(src, request with { IsPricePanel = null });
            return isResolve ? q.Where(i => MatchesResolveConstraints(i, request)) : q;
        }
        IEnumerable<IndicatorListing> MatchExceptVisible(IEnumerable<IndicatorListing> src)
        {
            var q = IndicatorSettings.FilterByPanel(src, request with { Visible = null });
            return isResolve ? q.Where(i => MatchesResolveConstraints(i, request)) : q;
        }
        int unknownPriceExcluded = request.IsPricePanel.HasValue
            ? MatchExceptIsPrice(allDescriptions).Count(i => !i.IsPricePanel.HasValue)
            : 0;
        int unknownVisibleExcluded = request.Visible.HasValue
            ? MatchExceptVisible(allDescriptions).Count(i => !i.Visible.HasValue)
            : 0;

        var notes = new List<string>();
        if (stalePanelId)
            notes.Add("Requested panel_id was not found on this chart; returned empty scope instead of falling back to all panels.");
        if (unknownPriceExcluded > 0)
            notes.Add($"{unknownPriceExcluded} indicator(s) matching other active filters have isPricePanel=null (unknown/partial platform status) and were excluded from is_price_panel={request.IsPricePanel!.Value.ToString().ToLowerInvariant()} (chart-wide unknown: {unknownPriceChartWide}).");
        if (unknownVisibleExcluded > 0)
            notes.Add($"{unknownVisibleExcluded} indicator(s) matching other active filters have visible=null (unavailable) and were excluded from visible={request.Visible!.Value.ToString().ToLowerInvariant()} (chart-wide unknown: {unknownVisibleChartWide}).");
        if (anyFilter && notes.Count == 0)
            notes.Add(isResolve
                ? "Constrained resolve_indicator match scope; chart.revision and mappingRevision cover the full chart inventory and remain valid for reads."
                : "Filtered subset only; chart.revision and mappingRevision cover the full chart inventory and remain valid for reads.");
        return new
        {
            filtered = anyFilter,
            totalIndicators = allDescriptions.Length,
            returnedIndicators = returned.Length,
            totalPanels = panels.Length,
            unknownPricePanelCount = unknownPriceChartWide,
            unknownPricePanelCountBasis = "chart-wide",
            unknownPricePanelExcludedCount = unknownPriceExcluded,
            unknownPricePanelExcludedBasis = "excluded-after-other-filters",
            unknownVisibleCount = unknownVisibleChartWide,
            unknownVisibleCountBasis = "chart-wide",
            unknownVisibleExcludedCount = unknownVisibleExcluded,
            unknownVisibleExcludedBasis = "excluded-after-other-filters",
            staleOrUnmatchedPanelId = stalePanelId,
            note = notes.Count == 0 ? "Full unfiltered chart inventory." : string.Join(" ", notes)
        };
    }

    private static bool MatchesResolveConstraints(IndicatorListing i, BridgeRequest query)
        => !i.Loading && !i.Disposed
            && (query.TypeName == null || i.Type == query.TypeName || i.Type.Split('.').Last() == query.TypeName)
            && (query.Name == null || string.Equals(i.Name, query.Name, StringComparison.OrdinalIgnoreCase)
                || string.Equals(i.CustomName, query.Name, StringComparison.OrdinalIgnoreCase))
            && (query.SeriesId == null || i.Series.Any(s => s.Id == query.SeriesId))
            && (query.Settings == null || query.Settings.All(p => i.Settings.Values.TryGetValue(p.Key, out var v) && v == p.Value));

    private object Capture(BridgeRequest request, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        void CheckBudget()
        {
            ct.ThrowIfCancellationRequested();
            if (watch.ElapsedMilliseconds > 250)
                throw new BridgeException("Read exceeded the 250 ms chart work budget; request fewer bars or indicators.");
        }

        if (request.Operation == "list_panels")
        {
            bool loading = _recalculating || IsLoading || ChartInfo == null;
            if (loading) throw new BridgeException("Chart loading or recalculating. Retry when ready.");
            var panelChartInfo = ChartInfo ?? throw new BridgeException("Chart detached.");
            var panelsBefore = BuildLogicalPanels(ChartIndicatorAccess.GetChartPanels(panelChartInfo));
            var layoutBefore = BuildLayoutKeys(panelsBefore);
            bool includeMembers = request.IncludeMembers == true;
            var listings = new PanelListing[panelsBefore.Length];
            for (int i = 0; i < panelsBefore.Length; i++)
            {
                CheckBudget();
                var p = panelsBefore[i];
                int panelTotalSeries = 0, panelNumericSeries = 0;
                PanelMemberSummary[]? members = includeMembers ? new PanelMemberSummary[p.Members.Length] : null;
                for (int m = 0; m < p.Members.Length; m++)
                {
                    var ind = p.Members[m];
                    int sCount = 0, nCount = 0;
                    if (!ind.IsDisposed)
                    {
                        var ds = ind.DataSeries;
                        sCount = ds.Count;
                        for (int s = 0; s < sCount; s++)
                            if (ds[s] is ValueDataSeries) nCount++;
                    }
                    panelTotalSeries += sCount;
                    panelNumericSeries += nCount;
                    if (members != null)
                        members[m] = new PanelMemberSummary(Id(ind), ind.Name, ind.CustomName ?? "", ind.GetType().FullName ?? "", sCount, nCount, ind.Visible);
                }
                listings[i] = new PanelListing(p.PanelId, p.PanelIndex, p.Label, p.IsPricePanel,
                    p.Members.Length, panelTotalSeries, panelNumericSeries, members);
            }
            var panelsAfter = BuildLogicalPanels(ChartIndicatorAccess.GetChartPanels(panelChartInfo));
            if (!LayoutsEqual(layoutBefore, BuildLayoutKeys(panelsAfter))
                || !ReferenceEquals(panelChartInfo, ChartInfo) || IsLoading || _recalculating || _disposed)
                throw new BridgeException(ChartIndicatorAccess.PanelMembershipChangedMessage);
            CheckBudget();
            return new
            {
                chartId = _chartId,
                label = ChartLabel,
                instrument = InstrumentInfo?.Instrument ?? "",
                timeFrame = ChartInfo?.TimeFrame ?? "",
                loading = false,
                orderBasis = "0-based ChartData.Panels collection order with IsChart==true wrappers grouped at first occurrence; visual screen order is not verified live.",
                pricePanelBasis = "Three-valued OR of IPanel.IsChart | IPanel.OverlayOnPrice (either true -> true; both false -> false; all other partial/unavailable combinations -> null; never inferred from index 0). OwnScale* overlays have isPricePanel=true while retaining distinct panelId/label.",
                note = "Compact discovery summary; issues no read-authorising revision. Call list_indicators or resolve_indicator for chart.revision before reading values.",
                panels = listings
            };
        }

        string observationStartUtc = DateTime.UtcNow.ToString("O");
        int loadedBars = CurrentBar;
        long startGen = Interlocked.Read(ref _generation);
        var chart = Chart(CheckBudget, loadedBars);
        string chartRevision = chart.Revision;
        if (request.Operation == "list_charts") return chart;
        if (chart.Loading) throw new BridgeException("Chart loading or recalculating. Retry when ready.");
        var chartInfo = ChartInfo ?? throw new BridgeException("Chart detached.");
        string firstBarIdentity = loadedBars > 0 ? FirstBarIdentity(loadedBars) : "empty";
        var rawPanels = ChartIndicatorAccess.GetChartPanels(chartInfo);
        var logicalPanels = BuildLogicalPanels(rawPanels);
        var layoutKeys = BuildLayoutKeys(logicalPanels);
        var inventory = rawPanels.SelectMany(p => p.Indicators).ToArray();
        var all = Targets(logicalPanels);
        Observe(all);
        long mappingEpoch = Interlocked.Read(ref _mappingEpoch);
        var ownerIndex = BuildOwnerIndex(all);
        var descriptions = all.Select(t => Describe(t, ownerIndex, CheckBudget)).ToArray();
        string mappingRevision = MappingHash(all, descriptions, layoutKeys, mappingEpoch);
        chart = chart with { Revision = CombinedRevision(chartRevision, mappingRevision) };
        void CheckMapping()
        {
            var latestRaw = ChartIndicatorAccess.GetChartPanels(chartInfo);
            var latestPanels = BuildLogicalPanels(latestRaw);
            var latestLayout = BuildLayoutKeys(latestPanels);
            var latest = latestRaw.SelectMany(p => p.Indicators).ToArray();
            if (inventory.Length != latest.Length || !new HashSet<Indicator>(inventory, ReferenceEqualityComparer.Instance).SetEquals(latest))
                throw new BridgeException("Indicator mapping changed during request. Call list_indicators again.");
            if (!LayoutsEqual(layoutKeys, latestLayout))
                throw new BridgeException("Indicator settings or mapping changed during request. Call list_indicators again.");
            var targets = Targets(latestPanels);
            var latestOwnerIndex = BuildOwnerIndex(targets);
            var descriptionAfter = targets.Select(t => Describe(t, latestOwnerIndex, CheckBudget)).ToArray();
            if (mappingRevision != MappingHash(targets, descriptionAfter, latestLayout, Interlocked.Read(ref _mappingEpoch))
                || chartRevision != Revision(CheckBudget) || IsLoading || _recalculating || _disposed)
                throw new BridgeException("Indicator settings or mapping changed during request. Call list_indicators again.");
        }
        if (request.Operation is "list_indicators" or "resolve_indicator")
        {
            CheckMapping(); CheckBudget();
            var appliedFilters = new AppliedPanelFilters(request.Panel, request.PanelId, request.PanelIndex, request.IsPricePanel, request.Visible);
            if (request.Operation == "list_indicators")
            {
                var filtered = IndicatorSettings.FilterByPanel(descriptions, request);
                var scope = BuildScope(request, descriptions, filtered, logicalPanels, isResolve: false);
                return new { chart, mappingRevision, appliedFilters, scope, indicators = filtered };
            }
            var matches = IndicatorSettings.Resolve(descriptions, request);
            var resolveScope = BuildScope(request, descriptions, matches, logicalPanels, isResolve: true);
            return new { chart, mappingRevision, appliedFilters, scope = resolveScope,
                status = matches.Length == 0 ? "not-found" : matches.Length == 1 ? "unique" : "ambiguous",
                matches, instructions = "Use returned chart.revision for reads. Never pick the first ambiguous match; refine by panel/panel_id/panel_index/is_price_panel/visible/settings or choose an explicit instance ID. Public scalar settings do not cover hidden or nested state." };
        }
        if (request.Operation == "read_current_values")
        {
            if (string.IsNullOrWhiteSpace(request.ExpectedRevision) || request.ExpectedRevision != chart.Revision)
                throw new BridgeException("Chart or mapping revision changed (an indicator may have been removed or replaced, added, moved or reconfigured, or the first bar closed). Call list_indicators or resolve_indicator again.");
            if (loadedBars <= 0)
                throw new BridgeException("Chart has no loaded bars yet. Wait for market data and retry.");
            if (request.IndicatorIds is not { Length: > 0 and <= 64 })
                throw new BridgeException("Choose between 1 and 64 existing indicator instance IDs from list_indicators.");
            var curRequested = new HashSet<string>(request.IndicatorIds, StringComparer.Ordinal);
            if (curRequested.Count != request.IndicatorIds.Length) throw new BridgeException("Duplicate indicator IDs in request.");
            var curSelected = all.Where(x => curRequested.Contains(x.InstanceId)).ToArray();
            if (curSelected.Length != curRequested.Count) throw new BridgeException("An indicator was removed or replaced. Call list_indicators again.");
            bool wantCompleted = request.IncludeLastCompleted && loadedBars >= 2;
            int rowFactor = wantCompleted ? 2 : 1;
            int curTotalSeries = curSelected.Sum(t => t.Series.Length);
            long curRequestedCells = (long)curTotalSeries * rowFactor;
            if (curRequestedCells > Wire.MaxCells)
            {
                throw new BridgeException(
                    $"Current-values request exceeds the {Wire.MaxCells} series-cell page limit: " +
                    $"{rowFactor} row(s) x {curSelected.Length} indicator IDs ({curTotalSeries} total series) = {curRequestedCells} cells. " +
                    (wantCompleted
                        ? "Split indicators into smaller batches or set include_last_completed=false."
                        : $"Split indicators into smaller batches (<= {Wire.MaxCells} total series per call)."));
            }
            if (curSelected.Any(x => x.Indicator.IsLoading || x.Indicator.IsDisposed))
                throw new BridgeException("A selected indicator is loading or disposed. Retry after calculation settles.");

            int currentIdx = loadedBars - 1;
            int lastCompletedIdx = loadedBars - 2;
            CandleRow? completedBar = null;
            IndicatorValues[]? completedValues = null;
            if (wantCompleted)
            {
                CheckBudget();
                completedBar = Candle(lastCompletedIdx);
                completedValues = ReadValues(curSelected, [completedBar], CheckBudget);
            }
            CheckBudget();
            var rawCurrentCandle = GetCandle(currentIdx);
            DateTime currentBarTime = rawCurrentCandle.Time;
            DateTimeKind currentBarTimeKind = rawCurrentCandle.Time.Kind;
            var currentCandle = new CandleRow(currentIdx,
                currentBarTime.ToString("O", CultureInfo.InvariantCulture),
                currentBarTimeKind.ToString(),
                Number(rawCurrentCandle.Open), Number(rawCurrentCandle.High),
                Number(rawCurrentCandle.Low), Number(rawCurrentCandle.Close));
            var currentValues = ReadValues(curSelected, [currentCandle], CheckBudget);

            CheckStructureUnchanged(curSelected, CheckBudget);
            if (!ReferenceEquals(chartInfo, ChartInfo) || IsLoading || _recalculating || _disposed)
                throw new BridgeException("Chart detached, loading, or disposed during read; retry.");
            if (Interlocked.Read(ref _generation) != startGen)
                throw new BridgeException("Chart reloaded or recalculated during read; retry.");
            if (CurrentBar != loadedBars)
                throw new BridgeException("A new bar formed or chart bar count changed during the read; retry.");
            if (wantCompleted)
                CheckValuesUnchanged(curSelected, [completedBar!], completedValues!, CheckBudget);
            CheckMapping();

            // Final observation window verification (single-attempt, fast-fail; no hidden retries).
            if (!ReferenceEquals(chartInfo, ChartInfo) || IsLoading || _recalculating || _disposed)
                throw new BridgeException("Chart detached, loading, or disposed during read; retry.");
            if (Interlocked.Read(ref _generation) != startGen)
                throw new BridgeException("Chart reloaded or recalculated during read; retry.");
            if (CurrentBar != loadedBars)
                throw new BridgeException("A new bar formed or chart bar count changed during the read; retry.");
            if (chartRevision != Revision(CheckBudget))
                throw new BridgeException("Chart revision changed during read; retry.");
            var afterCurrent = GetCandle(currentIdx);
            if (afterCurrent.Time != currentBarTime || afterCurrent.Time.Kind != currentBarTimeKind
                || FirstBarIdentity(loadedBars) != firstBarIdentity)
                throw new BridgeException("Observable bar identity changed during read (possible reload at equal count); retry.");
            // Last observation fence after the final platform reads, including optional comparison.
            CheckStructureUnchanged(curSelected, CheckBudget);
            if (!ReferenceEquals(chartInfo, ChartInfo) || IsLoading || _recalculating || _disposed)
                throw new BridgeException("Chart detached, loading, or disposed during read; retry.");
            if (Interlocked.Read(ref _generation) != startGen)
                throw new BridgeException("Chart reloaded or recalculated during read; retry.");
            if (Interlocked.Read(ref _mappingEpoch) != mappingEpoch)
                throw new BridgeException("Indicator settings or mapping changed during request. Call list_indicators again.");
            if (CurrentBar != loadedBars)
                throw new BridgeException("A new bar formed or chart bar count changed during the read; retry.");
            CheckBudget();

            string observationEndUtc = DateTime.UtcNow.ToString("O");
            _status = $"Read forming bar {currentIdx} at {DateTime.UtcNow:HH:mm:ss} UTC.";
            return new
            {
                chart,
                mappingRevision,
                observationStartUtc,
                observationEndUtc,
                capturedUtc = observationEndUtc,
                barState = "forming",
                loadedBars,
                currentBar = new
                {
                    index = currentCandle.Index,
                    time = currentCandle.Time,
                    timeKind = currentCandle.TimeKind,
                    open = currentCandle.Open,
                    high = currentCandle.High,
                    low = currentCandle.Low,
                    close = currentCandle.Close,
                    isForming = true
                },
                indicators = currentValues,
                lastCompleted = wantCompleted
                    ? new { index = completedBar!.Index, bar = completedBar, indicators = completedValues! }
                    : null,
                lastCompletedUnavailableReason = request.IncludeLastCompleted && !wantCompleted
                    ? "Only 1 bar is loaded on this chart; no completed bar exists yet."
                    : null,
                consistency = "Single-attempt provisional read of the currently forming bar (index loadedBars-1) with structural, mapping, generation, bar-count, and observable-time verification; no hidden retries. Optional lastCompleted row verified via two equal observational reads; entire combined call fails on disagreement. Not an atomic snapshot. Residual platform uncertainty: ATAS exposes no immutable per-bar object ID, so a same-count in-place replacement with identical bar-0/current timestamps, unchanged generation, and identical references cannot be ruled out.",
                valueSemantics = "Provisional currently stored ValueDataSeries decimals on the forming bar (may be stale or updated only at bar close by close-only indicators). Zero is a stored decimal string, not proof of initialization; missing/out-of-range values are never backfilled from lastCompleted. showZeroValue on SeriesListing is display metadata only. Multiple read_current_values calls are separate observations. Candle time kind is preserved; Unspecified is not assumed UTC."
            };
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
        int totalSeries = selected.Sum(t => t.Series.Length);
        long requestedCells = (long)totalSeries * request.Count;
        if (requestedCells > Wire.MaxCells)
        {
            int maxPage = totalSeries > 0 ? Math.Min(Wire.MaxBars, Wire.MaxCells / totalSeries) : Wire.MaxBars;
            throw new BridgeException(
                $"Single-page request exceeds the {Wire.MaxCells} series-cell page limit: " +
                $"{request.Count} bars x {selected.Length} indicator IDs ({totalSeries} total series) = {requestedCells} cells. " +
                (maxPage >= 1
                    ? $"Use page_size/count <= {maxPage} bars over the same frozen range, or split indicators into smaller batches."
                    : $"This selection has {totalSeries} total series (> {Wire.MaxCells} per-page limit); split indicators into smaller batches."));
        }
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
        var afterPanels = BuildLogicalPanels(ChartIndicatorAccess.GetChartPanels(chartInfo));
        var after = afterPanels.SelectMany(p => p.Members).ToArray();
        var afterLayout = BuildLayoutKeys(afterPanels);
        if (all.Length != after.Length || !new HashSet<Indicator>(all.Select(t => t.Indicator), ReferenceEqualityComparer.Instance).SetEquals(after) ||
            !LayoutsEqual(layoutKeys, afterLayout) ||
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
    private static void CheckStructureUnchanged(Target[] targets, Action check)
    {
        for (int i = 0; i < targets.Length; i++)
        {
            check();
            var t = targets[i];
            if (t.Indicator.IsLoading || t.Indicator.IsDisposed) throw new BridgeException("Indicator changed during read. Retry.");
            var series = t.Indicator.DataSeries.ToArray();
            if (series.Length != t.Series.Length || !series.Zip(t.Series).All(p => ReferenceEquals(p.First, p.Second)))
                throw new BridgeException("Indicator series were replaced. Retry with a fresh listing.");
        }
    }
    private void CheckValuesUnchanged(Target[] targets, CandleRow[] bars, IndicatorValues[] values, Action check)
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
            for (int s = 0; s < t.Series.Length; s++)
                for (int b = 0; b < bars.Length; b++)
                {
                    if (b % 32 == 0) check();
                    if (Read(t.Series[s], bars[b].Index) != values[i].Series[s].Values[b])
                        throw new BridgeException("Indicator values changed between reads. Retry after calculation settles.");
                }
        }
    }
    private void CheckUnchanged(Target[] targets, CandleRow[] bars, IndicatorValues[] values, Action check)
    {
        CheckStructureUnchanged(targets, check);
        CheckValuesUnchanged(targets, bars, values, check);
    }
}
