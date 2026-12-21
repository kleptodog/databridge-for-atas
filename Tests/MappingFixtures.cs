using System.ComponentModel.DataAnnotations;

namespace ATAS.Indicators.Technical;

public sealed class SampleOscillator : Indicator
{
    [Display(Name = "Fast period")] public int FastPeriod { get; set; } = 14;
    [Display(Name = "Slow period")] public int SlowPeriod { get; set; } = 50;
    [Display(Name = "Signal period")] public int SignalPeriod { get; set; } = 3;
    [Display(Name = "Nested option")] public object Nested { get; set; } = new();
    [Display(Name = "API secret")] public string ApiSecret { get => throw new Exception("Must not invoke sensitive getter"); set { } }
    [Display(Name = "Broken setting")] public int Broken { get => throw new Exception("fixture"); set { } }
}
