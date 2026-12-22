using System.Collections.Concurrent;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Reflection;

namespace DataBridge.Atas.Bridge;

// Cache property descriptors only. Values are always read from the current
// instance; arbitrary object serialization/ToString and non-UI getters avoided.
public static class IndicatorSettings
{
    private static readonly ConcurrentDictionary<Type, PropertyInfo[]> Cache = new();
    private static readonly HashSet<string> Common = new(StringComparer.Ordinal)
    { "Period", "FastPeriod", "SlowPeriod", "SignalPeriod", "CalculationTimeFrame", "CalculationTimeFrameSmoothing" };
    private static bool Scalar(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        return type.IsEnum || type == typeof(string) || type == typeof(bool) || type == typeof(decimal)
            || type == typeof(int) || type == typeof(long) || type == typeof(short) || type == typeof(byte)
            || type == typeof(uint) || type == typeof(ulong) || type == typeof(ushort) || type == typeof(sbyte)
            || type == typeof(double) || type == typeof(float) || type == typeof(TimeSpan) || type == typeof(DateTime);
    }
    private static bool Sensitive(string name) => new[] { "password", "secret", "token", "apikey", "api_key", "credential", "license", "account" }
        .Any(part => name.Contains(part, StringComparison.OrdinalIgnoreCase));
    public static SettingsSnapshot Read(object instance, Action check)
    {
        var properties = Cache.GetOrAdd(instance.GetType(), type => type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.GetIndexParameters().Length == 0 && p.GetMethod?.IsPublic == true && p.SetMethod?.IsPublic == true
                && p.GetCustomAttribute<BrowsableAttribute>()?.Browsable != false
                && p.GetCustomAttribute<ReadOnlyAttribute>()?.IsReadOnly != true
                && (Common.Contains(p.Name) || p.GetCustomAttribute<DisplayAttribute>() != null || p.GetCustomAttribute<CategoryAttribute>() != null))
            .OrderBy(p => p.Name, StringComparer.Ordinal).ToArray());
        var values = new SortedDictionary<string, string?>(StringComparer.Ordinal);
        var unavailable = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var p in properties)
        {
            check();
            if (Sensitive(p.Name)) { unavailable[p.Name] = "redacted"; continue; }
            if (!Scalar(p.PropertyType)) { unavailable[p.Name] = "non-scalar-setting"; continue; }
            try
            {
                object? value = p.GetValue(instance);
                values[p.Name] = value switch
                {
                    null => null,
                    decimal d => d.ToString("G29", CultureInfo.InvariantCulture),
                    double d => d.ToString("R", CultureInfo.InvariantCulture),
                    float f => f.ToString("R", CultureInfo.InvariantCulture),
                    bool b => b ? "true" : "false",
                    DateTime d => d.ToString("O", CultureInfo.InvariantCulture),
                    string s when s.Length > 1024 => throw new InvalidOperationException("Oversized setting"),
                    _ => Convert.ToString(value, CultureInfo.InvariantCulture)
                };
            }
            catch { unavailable[p.Name] = "getter-failed"; }
        }
        return new(values, unavailable, "Public editable scalar UI settings plus common period properties. Non-scalar, hidden and private settings are not fully covered; source identity is separate.");
    }
    public static IndicatorListing[] FilterByPanel(IEnumerable<IndicatorListing> items, BridgeRequest query)
        => items.Where(i =>
            (query.Panel == null || i.Panel == query.Panel)
            && (query.PanelId == null || i.PanelId == query.PanelId)
            && (query.PanelIndex == null || i.PanelIndex == query.PanelIndex)
            && (query.IsPricePanel == null || (i.IsPricePanel.HasValue && i.IsPricePanel.Value == query.IsPricePanel.Value))
            && (query.Visible == null || (i.Visible.HasValue && i.Visible.Value == query.Visible.Value)))
            .ToArray();

    public static IndicatorListing[] Resolve(IEnumerable<IndicatorListing> items, BridgeRequest query)
    {
        if (string.IsNullOrWhiteSpace(query.TypeName) && string.IsNullOrWhiteSpace(query.Name))
            throw new BridgeException("Specify type_name or name; optionally refine by settings, panel, panel_id, panel_index, is_price_panel, visible and series_id.");
        return FilterByPanel(items, query).Where(i => !i.Loading && !i.Disposed
            && (query.TypeName == null || i.Type == query.TypeName || i.Type.Split('.').Last() == query.TypeName)
            && (query.Name == null || string.Equals(i.Name, query.Name, StringComparison.OrdinalIgnoreCase)
                || string.Equals(i.CustomName, query.Name, StringComparison.OrdinalIgnoreCase))
            && (query.SeriesId == null || i.Series.Any(s => s.Id == query.SeriesId))
            && (query.Settings == null || query.Settings.All(p => i.Settings.Values.TryGetValue(p.Key, out var v) && v == p.Value)))
            .ToArray();
    }
}
