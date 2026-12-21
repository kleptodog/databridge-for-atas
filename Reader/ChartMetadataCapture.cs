using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using DataBridge.Atas.Bridge;

namespace DataBridge.Atas.Reader;

// Bounded read-only reflection over named chart-configuration objects only.
// No arbitrary traversal of connectors, accounts, orders or application settings.
public static class ChartMetadataCapture
{
    private const BindingFlags Public = BindingFlags.Public | BindingFlags.Instance;
    private const string CoreName = "OFT.Platform.ViewModels.Charting.ChartCore";
    public static ChartMetadata Capture(object? chart, object? instrumentInfo, Action budget)
    {
        var values = new SortedDictionary<string, string?>(StringComparer.Ordinal);
        var missing = new SortedDictionary<string, string>(StringComparer.Ordinal);
        object? Get(object? obj, string member, string path, bool optional = false)
        {
            budget();
            if (obj == null) { if (!optional) missing[path] = "parent unavailable"; return null; }
            try
            {
                var prop = obj.GetType().GetProperty(member, Public);
                if (prop?.GetMethod?.IsPublic == true && prop.GetIndexParameters().Length == 0) return prop.GetValue(obj);
                var field = obj.GetType().GetField(member, Public);
                if (field != null) return field.GetValue(obj);
                if (!optional) missing[path] = "member unavailable in this build";
            }
            catch (Exception e) when (e is TargetInvocationException or AmbiguousMatchException or MemberAccessException)
            { missing[path] = "getter unavailable: " + e.GetType().Name; }
            return null;
        }
        string? Scalar(object? value, string path)
        {
            if (value == null) return null;
            switch (value)
            {
                case string s: return s;
                case bool b: return b ? "true" : "false";
                case DateTime d: return d.ToString("O", CultureInfo.InvariantCulture);
                case DateTimeOffset d: return d.ToString("O", CultureInfo.InvariantCulture);
                case TimeSpan t: return t.ToString("c", CultureInfo.InvariantCulture);
                case Guid g: return g.ToString("D");
                case Enum e: return e.ToString();
            }
            if (value is decimal or double or float or byte or sbyte or short or ushort or int or uint or long or ulong)
                return Convert.ToString(value, CultureInfo.InvariantCulture);
            missing[path] = "non-scalar type: " + value.GetType().FullName;
            return null;
        }
        void Named(object? obj, string prefix, params string[] names)
        {
            foreach (string name in names)
            {
                string key = prefix + "." + name;
                values[key] = Scalar(Get(obj, name, key), key);
            }
        }
        void Scalars(object? obj, string prefix, params string[] exclude)
        {
            if (obj == null) { missing[prefix] = "object unavailable"; return; }
            values[prefix + ".$type"] = obj.GetType().FullName;
            var props = obj.GetType().GetProperties(Public).Where(p => p.GetMethod?.IsPublic == true && p.GetIndexParameters().Length == 0 && !exclude.Contains(p.Name)).OrderBy(p => p.Name, StringComparer.Ordinal).ToArray();
            if (props.Length > 64) { missing[prefix] = "property bound exceeded; not read"; return; }
            foreach (var p in props)
            {
                // Never invoke sensitive-named getters even on a configuration object.
                if (new[] { "password", "token", "secret", "account", "apikey", "credential" }.Any(s => p.Name.Contains(s, StringComparison.OrdinalIgnoreCase)))
                { missing[prefix + "." + p.Name] = "sensitive property not read"; continue; }
                string key = prefix + "." + p.Name;
                values[key] = Scalar(Get(obj, p.Name, key), key);
            }
        }
        object? core = null;
        if (chart != null)
        {
            var fields = new List<FieldInfo>();
            for (Type? t = chart.GetType(); t != null; t = t.BaseType)
                fields.AddRange(t.GetFields(Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly).Where(f => f.FieldType.FullName == CoreName));
            if (fields.Count == 1) core = fields[0].GetValue(chart);
            else missing["ChartCore"] = fields.Count == 0 ? "unavailable" : "ambiguous";
        }
        var parameters = Get(core, "Parameters", "ChartCore.Parameters");
        var data = Get(core, "Data", "ChartCore.Data");
        var timeframe = Get(parameters, "TimeFrame", "TimeFrame");
        var period = Get(timeframe, "PeriodParameters", "PeriodParameters");
        var instrument = Get(data, "Instrument", "Instrument");
        var parent = Get(core, "ParentViewModel", "PlatformModule");
        string? moduleId = Scalar(Get(parent, "Id", "PlatformModule.Id"), "PlatformModule.Id");
        string? title = Scalar(Get(parent, "DisplayTitle", "PlatformModule.DisplayTitle"), "PlatformModule.DisplayTitle");
        // Titles and module IDs aid discovery but do not define calculation settings.
        Named(chart, "ChartInfo", "ChartType", "TimeFrame");
        Named(instrumentInfo, "InstrumentInfo", "Instrument", "Exchange", "TickSize", "TimeZone", "TimeZoneOffset");
        Scalars(timeframe, "TimeFrame", "PeriodParameters");
        Scalars(period, "PeriodParameters", "Label", "IsFavorite", "VisualName");
        Named(parameters, "Parameters", "BarsType", "ChartScale", "ScaleByLowerValue", "IsReplayActive");
        Named(data, "Data", "IsContinuous");
        Named(instrument, "Instrument", "Id", "Name", "UniqueName", "NameCode", "InitialName", "Description", "ExchangeName",
            "DefaultExchangeCode", "Class", "UniqueClass", "SecurityType", "Type", "Expiration", "ExpirationTime", "Continuous",
            "TickSize", "TickCost", "PointValue", "VolumeMultiplier", "Digits", "IsLocalSource");
        var contract = Get(instrument, "ContractDescription", "Contract");
        Named(contract, "Contract", "Id", "Code", "Name", "Currency");
        var source = Get(instrument, "MarketDataSource", "MarketDataSource");
        var connector = Get(source, "Connector", "MarketDataSource.Connector");
        values["MarketDataSource.ConnectorType"] = connector?.GetType().FullName;
        Named(connector, "MarketDataSource.Connector", "Id");
        // Do not read ConnectorSettings: it may contain credentials or account names.
        values["MarketDataSource.Provenance"] = "Current live connector identity only; not proof of the vendor for every historical candle.";
        var session = Get(data, "TradingSession", "Session");
        values["Session.$type"] = session?.GetType().FullName;
        Named(session, "Session", "Id", "Code", "Name", "FirstDayOfWeek", "TimeZone", "IsMarketDataTimeInUtc", "StartTime", "EndTime");
        var timezone = Get(session, "TimeZoneInfo", "Session.TimeZoneInfo");
        Named(timezone, "Session.TimeZoneInfo", "Id", "BaseUtcOffset", "SupportsDaylightSavingTime");
        var working = Get(session, "WorkingTimes", "Session.WorkingTimes");
        if (working is IEnumerable days)
        {
            int n = 0;
            foreach (var day in days)
            {
                budget();
                if (n >= 32) { missing["Session.WorkingTimes"] = "more than 32 entries; truncated"; break; }
                Scalars(day, $"Session.WorkingTimes[{n++}]");
            }
            values["Session.WorkingTimes.Count"] = n.ToString(CultureInfo.InvariantCulture);
        }
        var settings = Get(parent, "Settings", "ChartSettings", true);
        if (settings != null) Scalars(Get(settings, "TradingSession", "ChartSettings.TradingSession"), "ChartSettings.TradingSession");
        var offset = Get(core, "PriceOffset", "PriceOffset", true);
        if (offset != null) Scalars(offset, "PriceOffset");
        var creator = Get(data, "CandleCreator", "CandleCreator");
        values["CandleCreator.$type"] = creator?.GetType().FullName;
        values["Platform.CoreVersion"] = core?.GetType().Assembly.GetName().Version?.ToString();
        string? kind = values.GetValueOrDefault("ChartInfo.ChartType") ?? values.GetValueOrDefault("TimeFrame.Period");
        string? size = values.GetValueOrDefault("PeriodParameters.Period") ?? values.GetValueOrDefault("ChartInfo.TimeFrame");
        string? unit = kind switch
        {
            "Renko" => "ticks (ATAS nominal setting)", "Seconds" => "seconds", "TimeFrame" => "minutes",
            "Tick" => "trades/ticks", "Volume" => "volume units", "Delta" => "delta units", _ => null
        };
        if (unit == null) missing["SizeUnit"] = "No verified unit mapping for this chart type; use typed PeriodParameters and inspect its constructor.";
        string? tick = values.GetValueOrDefault("InstrumentInfo.TickSize"), cost = values.GetValueOrDefault("Instrument.TickCost"), body = null;
        if (kind == "Renko" && creator?.GetType().FullName == "OFT.Platform.CandleCreators.RenkoCandleCreator")
        {
            Named(creator, "CandleCreator", "Period");
            if (int.TryParse(values.GetValueOrDefault("CandleCreator.Period"), out int actual) &&
                decimal.TryParse(tick, NumberStyles.Float, CultureInfo.InvariantCulture, out decimal step) && step > 0)
            {
                body = ((Math.Max(actual, 2) - 1) * step).ToString("G29", CultureInfo.InvariantCulture);
                values["Construction.RenkoBodyPriceSpan"] = body;
                values["Construction.RenkoBodyPriceSpanBasis"] = "Classic RenkoCandleCreator (max(Period,2)-1)*TickSize; derived from inspected implementation, not an observed universal body guarantee.";
            }
        }
        bool essential = core != null && timeframe != null && period != null && !string.IsNullOrEmpty(kind) && !string.IsNullOrEmpty(size)
            && decimal.TryParse(tick, NumberStyles.Float, CultureInfo.InvariantCulture, out decimal ts) && ts > 0;
        if (!essential) missing["EssentialFields"] = "Chart type, construction parameters or tick size could not be read.";
        // Only stable configuration and its availability enter the fingerprint.
        var hashMissing = new SortedDictionary<string, string>(missing.Where(p => !p.Key.StartsWith("PlatformModule.", StringComparison.Ordinal))
            .ToDictionary(p => p.Key, p => p.Value), StringComparer.Ordinal);
        string hash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { values, missing = hashMissing }, Wire.Json)));
        return new(1, hash, essential, moduleId, title, kind, size, unit, tick, cost, body, values, missing,
            "Named live chart/instrument/session/connector identity fields and public scalar construction/history parameters. Unavailable/nested fields are explicit. No exhaustive hidden settings, historical feed provenance, full holiday calendar or timezone conversion guarantee. Module IDs/titles are descriptive and excluded from configuration hash.");
    }
}
