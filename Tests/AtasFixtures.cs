// Simulated ATAS contract ONLY for exercising production reader source. These
// fixtures are never deployed and are not evidence of live ATAS thread behavior.
namespace ATAS.Indicators
{
    public interface IChart { string TimeFrame { get; } }
    public interface IDataSeries
    {
        string Id { get; } string Name { get; } bool IsHidden { get; set; }
        bool IsVisible { get; } int Count { get; }
    }
    public enum VisualMode { Hide }
    public class ValueDataSeries(string name = "test", params decimal[] values) : IDataSeries
    {
        public string Id => name; public string Name => name;
        public bool IsHidden { get; set; } public bool IsVisible => true;
        public bool ShowZeroValue { get; set; } = true;
        public int ExtraCount { get; set; }
        public int Count => values.Length + ExtraCount;
        public VisualMode VisualType { get; set; }
        public Func<int, decimal, decimal>? OnRead { get; set; }
        public decimal this[int i] => OnRead?.Invoke(i, values[i]) ?? values[i];
    }
    public sealed class UnsupportedSeries : IDataSeries
    {
        public string Id => "range"; public string Name => "Range";
        public bool IsHidden { get; set; } public bool IsVisible => true; public int Count => 4;
    }
    public sealed record Candle(DateTime Time, decimal Open, decimal High, decimal Low, decimal Close);
    public sealed record InstrumentInfo(string Instrument)
    {
        public string Exchange { get; set; } = "CME";
        public decimal TickSize { get; set; } = 0.25m;
        public int TimeZone { get; set; }
        public TimeSpan TimeZoneOffset { get; set; }
    }
    public sealed class IndicatorDataProvider
    {
        public const string CandlesPanel = "Chart";
        public required IChart ChartInfo { get; set; }
        public required List<Candle> Candles { get; init; }
        public void DoActionInGuiThread(Action action) => action();
    }
    public class Indicator : System.ComponentModel.INotifyPropertyChanged
    {
        public Indicator(bool useCandles = true) { DataSeries.Add(new ValueDataSeries()); }
        public List<IDataSeries> DataSeries { get; } = [];
        public string Name { get; set; } = "RSI";
        public string? CustomName { get; set; }
        public string Panel { get; set; } = "Chart";
        public object? SourceDataSeries { get; set; }
        [System.ComponentModel.DataAnnotations.Display(Name = "Period")]
        public int Period { get; set; } = 14;
        public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
        public void Notify(string? property) => PropertyChanged?.Invoke(this, new(property));
        public bool IsDisposed { get; set; }
        public bool IsLoading { get; set; }
        public bool Visible { get; set; } = true;
        public IndicatorDataProvider? DataProvider { get; set; }
        public IChart? ChartInfo => DataProvider?.ChartInfo;
        public InstrumentInfo? InstrumentInfo { get; set; } = new("FIXTURE");
        public int CurrentBar => DataProvider?.Candles.Count ?? 0;
        public static Action<int>? OnGetCandle { get; set; }
        protected Candle GetCandle(int i) { OnGetCandle?.Invoke(i); return DataProvider!.Candles[i]; }
        protected virtual void OnInitialize() { }
        protected virtual void OnRecalculate() { }
        protected virtual void OnFinishRecalculate() { }
        protected virtual void OnCalculate(int bar, decimal value) { }
        protected virtual void OnDispose() { }
        public void Attach() { OnInitialize(); OnRecalculate(); OnFinishRecalculate(); }
        public void Recalculate() { OnRecalculate(); OnFinishRecalculate(); }
        public void Detach() { OnDispose(); IsDisposed = true; }
    }
}
namespace Advanced_Time_And_Sales.Indicators.other
{
    public interface IPanel
    {
        object SyncRoot { get; }
        IEnumerable<ATAS.Indicators.Indicator> Indicators { get; }
        string Id { get; set; }
        bool IsChart { get; }
        bool OverlayOnPrice { get; set; }
        bool IsEmpty { get; }
        bool IsHidden { get; set; }
        bool Collapsed { get; set; }
    }
    public sealed class FixturePanel : IPanel
    {
        public object SyncRoot { get; } = new();
        public List<ATAS.Indicators.Indicator> Items { get; } = [];
        public IEnumerable<ATAS.Indicators.Indicator> Indicators => Items;
        public string Id { get; set; } = "1";
        public bool? IsChartOverride { get; set; }
        public bool? OverlayOnPriceOverride { get; set; }
        public bool ThrowOnIsChart { get; set; }
        public bool ThrowOnOverlayOnPrice { get; set; }
        public bool IsChart => ThrowOnIsChart
            ? throw new NotSupportedException("IsChart unavailable in fixture")
            : IsChartOverride ?? Id == "Chart";
        public bool OverlayOnPrice
        {
            get => ThrowOnOverlayOnPrice
                ? throw new NotSupportedException("OverlayOnPrice unavailable in fixture")
                : OverlayOnPriceOverride ?? Id == "Chart";
            set => OverlayOnPriceOverride = value;
        }
        public bool IsEmpty => Items.Count == 0;
        public bool IsHidden { get; set; }
        public bool Collapsed { get; set; }
    }
}
namespace OFT.Platform.ViewModels.Charting
{
    public sealed class ChartData
    {
        public List<Advanced_Time_And_Sales.Indicators.other.IPanel> Panels = [];
        public FixtureInstrument Instrument { get; } = new();
        public FixtureSession TradingSession { get; } = new();
        public OFT.Platform.CandleCreators.RenkoCandleCreator CandleCreator { get; } = new();
        public bool IsContinuous = true;
    }
    public sealed class ChartCore
    {
        public ChartData Data { get; } = new();
        public FixtureParameters Parameters { get; } = new();
        public FixtureViewModel ParentViewModel { get; } = new();
    }
    public sealed class FixtureParameters
    {
        public FixtureTimeFrame TimeFrame { get; } = new();
        public string BarsType { get; set; } = "Candles";
        public int ChartScale { get; set; } = 1;
        public bool ScaleByLowerValue { get; set; }
        public bool IsReplayActive { get; set; }
    }
    public sealed class FixtureTimeFrame
    {
        public string Period { get; set; } = "Renko";
        public FixturePeriod PeriodParameters { get; } = new();
        public int CustomDaysCount { get; set; } = 100;
        public DateTime CustomStartDate { get; set; } = new(2026, 9, 16);
    }
    public sealed class FixturePeriod
    {
        public int Period { get; set; } = 12;
        public int DefaultDaysToLoad { get; set; } = 100;
        public string Label { get; set; } = "12 REN";
        public bool IsFavorite { get; set; }
        public string VisualName => Label;
        public string SecretToken => throw new Exception("Sensitive getter must never run");
    }
    public sealed class FixtureViewModel
    {
        public Guid Id { get; } = Guid.NewGuid();
        public string DisplayTitle { get; set; } = "ES 12REN";
    }
    public sealed class FixtureInstrument
    {
        public string UniqueName { get; set; } = "ES.CME";
        public string NameCode { get; set; } = "ES";
        public string Expiration { get; set; } = "202612";
        public bool Continuous { get; set; } = true;
        public decimal TickSize { get; set; } = 0.25m;
        public decimal TickCost { get; set; } = 12.5m;
        public decimal PointValue { get; set; } = 50;
        public FixtureSource MarketDataSource { get; } = new();
        public object ContractDescription { get; } = new { Id = 1, Code = "ESZ6", Name = "E-mini S&P", Currency = "USD" };
    }
    public sealed class FixtureSource
    {
        public FixtureConnector Connector { get; } = new();
        public string ConnectorSettings => throw new Exception("Connector settings must never be read");
    }
    public sealed class FixtureConnector { public Guid Id { get; set; } = Guid.NewGuid(); }
    public sealed class FixtureSession
    {
        public string Code { get; set; } = "CME";
        public string Name { get; set; } = "CME session";
        public string TimeZone { get; set; } = "Central Standard Time";
        public TimeZoneInfo TimeZoneInfo => TimeZoneInfo.Utc;
        public bool IsMarketDataTimeInUtc { get; set; } = true;
        public List<FixtureWorkingTime> WorkingTimes { get; } = [new()];
    }
    public sealed class FixtureWorkingTime
    {
        public DayOfWeek DayOfWeek { get; set; } = DayOfWeek.Monday;
        public TimeSpan Start { get; set; } = TimeSpan.FromHours(17);
        public TimeSpan End { get; set; } = TimeSpan.FromHours(16);
    }
    public sealed class FixtureChart(ChartCore core) : ATAS.Indicators.IChart
    {
        private readonly ChartCore _core = core;
        public string TimeFrame => _core.Parameters.TimeFrame.PeriodParameters.Period.ToString(System.Globalization.CultureInfo.InvariantCulture);
        public string ChartType => _core.Parameters.TimeFrame.Period;
        public ChartCore KeepAlive => _core;
    }
}
namespace OFT.Platform.CandleCreators
{
    public sealed class RenkoCandleCreator { public int Period = 12; }
}
