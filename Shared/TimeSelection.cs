using System.Diagnostics;
using System.Globalization;

namespace DataBridge.Atas.Bridge;

public sealed record TimePage(int[] Indices, int ScanEndExclusive);

public static class TimeSelection
{
    // Native candle timestamps can be Unspecified. Accept only explicit raw
    // candle-clock input; never infer UTC, computer time zone or display offset.
    public static DateTime Parse(string? value)
    {
        string[] formats = ["yyyy-MM-dd'T'HH:mm:ss", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF"];
        if (!DateTime.TryParseExact(value, formats, CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var time))
            throw new BridgeException("Use ISO candle time yyyy-MM-ddTHH:mm:ss[.fffffff], without Z or an offset. No timezone conversion is performed.");
        return time;
    }

    public static TimePage Select(Func<int, DateTime> timestamp, int completedCount,
        int scanStart, int limit, DateTime from, DateTime to, Action check)
    {
        if (from > to) throw new BridgeException("from_time must be <= to_time (both endpoints inclusive).");
        if (scanStart < 0 || scanStart > completedCount || limit < 1 || limit > Wire.MaxBars)
            throw new BridgeException("Use a valid start_index cursor and page_size between 1 and 500.");
        var timer = Stopwatch.StartNew();
        var indices = new List<int>();
        int end = scanStart;
        // Do not assume chronological ordering, drop duplicate timestamps, or
        // force a full-history scan onto the GUI in one request. An empty page
        // may still have a continuation cursor.
        while (end < completedCount && end - scanStart < 10000)
        {
            check();
            var time = timestamp(end);
            if (time.Ticks >= from.Ticks && time.Ticks <= to.Ticks) indices.Add(end);
            end++;
            if (indices.Count >= limit || timer.ElapsedMilliseconds >= 40) break;
        }
        return new(indices.ToArray(), end);
    }

    public static void CheckMatches(Func<int, DateTime> timestamp, int scanStart,
        TimePage page, DateTime from, DateTime to, Action check)
    {
        int match = 0;
        for (int i = scanStart; i < page.ScanEndExclusive; i++)
        {
            check();
            var time = timestamp(i);
            if (time.Ticks < from.Ticks || time.Ticks > to.Ticks) continue;
            if (match >= page.Indices.Length || page.Indices[match++] != i)
                throw new BridgeException("Candle time matches changed during the read. Retry.");
        }
        if (match != page.Indices.Length) throw new BridgeException("Candle time matches changed during the read. Retry.");
    }
}
