using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using ATAS.Indicators;

namespace DataBridge.Atas.Bridge;

public sealed record ChartPanelSnapshot(
    object Panel,
    string? PlatformPanelId,
    bool? IsChart,
    bool? OverlayOnPrice,
    bool? IsEmpty,
    Indicator[] Indicators);

/// <summary>Undocumented ATAS implementation access for reading existing attached indicators and panel membership. No calculation or cloning of siblings.</summary>
public static class ChartIndicatorAccess
{
    private const string CoreType = "OFT.Platform.ViewModels.Charting.ChartCore";
    private const string PanelType = "Advanced_Time_And_Sales.Indicators.other.IPanel";
    public const string PanelMembershipChangedMessage = Wire.PanelMembershipChangedMessage;

    // Call on the platform GUI thread, outside OnCalculate. Returned references can
    // subsequently be detached/disposed; this is not an atomic market-data snapshot.
    // Preserves empty panels and raw panel order (ChartData.Panels collection order).
    // Throws a retryable BridgeException if the same Indicator reference appears in
    // more than one panel during capture.
    public static ChartPanelSnapshot[] GetChartPanels(IChart chart)
    {
        FieldInfo? coreField = null;
        for (Type? type = chart.GetType(); type != null; type = type.BaseType)
        {
            foreach (var field in type.GetFields(BindingFlags.Instance | BindingFlags.Public |
                         BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            {
                if (field.FieldType.FullName != CoreType) continue;
                if (coreField != null) throw new InvalidOperationException("Ambiguous ChartCore fields.");
                coreField = field;
            }
        }
        var core = coreField?.GetValue(chart)
            ?? throw new NotSupportedException("ChartInfo has no accessible ChartCore field in this build.");
        var data = core.GetType().GetProperty("Data")?.GetValue(core)
            ?? throw new NotSupportedException("ChartCore.Data was not found.");
        var panels = data.GetType().GetField("Panels")?.GetValue(data)
            ?? throw new NotSupportedException("ChartData.Panels was not found.");

        var rawPanels = Snapshot(panels, panels);
        var result = new List<ChartPanelSnapshot>(rawPanels.Length);
        var seen = new HashSet<Indicator>(ReferenceEqualityComparer.Instance);
        foreach (var panel in rawPanels)
        {
            var contract = FindPanelContract(panel);
            var indicators = GetPanelIndicators(panel, contract);
            foreach (var indicator in indicators)
            {
                if (!seen.Add(indicator))
                    throw new BridgeException(PanelMembershipChangedMessage);
            }
            string? platformId = TryReadString(contract, panel, "Id");
            bool? isChart = TryReadBool(contract, panel, "IsChart");
            bool? overlayOnPrice = TryReadBool(contract, panel, "OverlayOnPrice");
            bool? isEmpty = TryReadBool(contract, panel, "IsEmpty");
            result.Add(new ChartPanelSnapshot(panel, platformId, isChart, overlayOnPrice, isEmpty, indicators));
        }
        return result.ToArray();
    }

    public static Indicator[] GetChartIndicators(IChart chart)
        => GetChartPanels(chart).SelectMany(p => p.Indicators).ToArray();

    public static Indicator[] GetPanelIndicators(object panel)
        => GetPanelIndicators(panel, FindPanelContract(panel));

    private static Type FindPanelContract(object panel)
    {
        Type? contract = null;
        foreach (var type in panel.GetType().GetInterfaces())
            if (type.FullName == PanelType) contract = type;
        return contract ?? throw new NotSupportedException("Container does not implement internal IPanel.");
    }

    private static Indicator[] GetPanelIndicators(object panel, Type contract)
    {
        var sync = contract.GetProperty("SyncRoot")?.GetValue(panel)
            ?? throw new NotSupportedException("IPanel.SyncRoot is unavailable.");
        if (!Monitor.TryEnter(sync)) throw new InvalidOperationException("Panel busy; capture again.");
        try
        {
            var items = contract.GetProperty("Indicators")?.GetValue(panel) as IEnumerable
                ?? throw new NotSupportedException("IPanel.Indicators is unavailable.");
            var result = new List<Indicator>();
            foreach (var item in items)
            {
                if (item is not Indicator indicator)
                    throw new InvalidOperationException("Unexpected indicator element type.");
                result.Add(indicator);
            }
            return result.ToArray();
        }
        finally { Monitor.Exit(sync); }
    }

    private static string? TryReadString(Type contract, object panel, string propertyName)
    {
        try
        {
            var prop = contract.GetProperty(propertyName) ?? panel.GetType().GetProperty(propertyName);
            return prop?.GetValue(panel) as string;
        }
        catch { return null; }
    }

    private static bool? TryReadBool(Type contract, object panel, string propertyName)
    {
        try
        {
            // IPanel.IsChart is a default interface member on both ATAS Classic and ATAS X,
            // so look up on the IPanel contract first before falling back to concrete type.
            var prop = contract.GetProperty(propertyName) ?? panel.GetType().GetProperty(propertyName);
            return prop?.GetValue(panel) is bool value ? value : null;
        }
        catch { return null; }
    }

    private static object[] Snapshot(object items, object sync)
    {
        if (items is not IEnumerable sequence) throw new InvalidOperationException("Panels is not enumerable.");
        if (!Monitor.TryEnter(sync)) throw new InvalidOperationException("Panels busy; capture again.");
        try
        {
            var result = new List<object>();
            foreach (var item in sequence)
                result.Add(item ?? throw new InvalidOperationException("Null panel."));
            return result.ToArray();
        }
        finally { Monitor.Exit(sync); }
    }
}
