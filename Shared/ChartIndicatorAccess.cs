using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using ATAS.Indicators;

namespace DataBridge.Atas.Bridge;

/// <summary>Undocumented ATAS implementation access for reading existing attached indicators. No calculation or cloning of siblings.</summary>
public static class ChartIndicatorAccess
{
    private const string CoreType = "OFT.Platform.ViewModels.Charting.ChartCore";
    private const string PanelType = "Advanced_Time_And_Sales.Indicators.other.IPanel";

    // Call on the platform GUI thread, outside OnCalculate. Returned references can
    // subsequently be detached/disposed; this is not an atomic market-data snapshot.
    public static Indicator[] GetChartIndicators(IChart chart)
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

        var result = new List<Indicator>();
        var seen = new HashSet<Indicator>(ReferenceEqualityComparer.Instance);
        foreach (var panel in Snapshot(panels, panels))
            foreach (var indicator in GetPanelIndicators(panel))
                if (seen.Add(indicator)) result.Add(indicator);
        return result.ToArray();
    }

    public static Indicator[] GetPanelIndicators(object panel)
    {
        Type? contract = null;
        foreach (var type in panel.GetType().GetInterfaces())
            if (type.FullName == PanelType) contract = type;
        if (contract == null) throw new NotSupportedException("Container does not implement internal IPanel.");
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
