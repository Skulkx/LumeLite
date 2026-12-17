namespace LumeLite.Core.Storage;

/// <summary>
/// Picks a bucket width for the timeline and snaps buckets to wall-clock boundaries.
/// <para>
/// The timeline used to divide whatever span was loaded into a fixed 200 buckets, which
/// made every bucket boundary an arbitrary fraction of the data. Once the view can be
/// zoomed, that becomes unreadable: the axis labels change with every scroll and two
/// screenshots of the same log are not comparable. Snapping to a ladder of real time
/// units instead means a bucket is always "one minute" or "15 minutes", starting on the
/// minute — the same convention PerfMon and Grafana use.
/// </para>
/// </summary>
public static class TimeGrid
{
    private const long Second = TimeSpan.TicksPerSecond;
    private const long Minute = TimeSpan.TicksPerMinute;
    private const long Hour   = TimeSpan.TicksPerHour;
    private const long Day    = TimeSpan.TicksPerDay;

    /// <summary>Selectable bucket widths, ascending. Beyond the last step widths double.</summary>
    public static readonly long[] Ladder =
    [
        Second, 2 * Second, 5 * Second, 10 * Second, 15 * Second, 30 * Second,
        Minute, 2 * Minute, 5 * Minute, 15 * Minute, 30 * Minute,
        Hour, 3 * Hour, 6 * Hour, 12 * Hour,
        Day,
    ];

    /// <summary>
    /// The smallest ladder step for which <paramref name="spanTicks"/> needs no more than
    /// <paramref name="targetBuckets"/> buckets. Spans too long for a one-day bucket keep
    /// doubling, so a multi-year log still resolves to a finite grid.
    /// </summary>
    public static long ChooseWidth(long spanTicks, int targetBuckets)
    {
        if (targetBuckets < 1) targetBuckets = 1;
        if (spanTicks <= 0) return Second;

        foreach (long step in Ladder)
            if (CeilDiv(spanTicks, step) <= targetBuckets) return step;

        long width = Day;
        while (CeilDiv(spanTicks, width) > targetBuckets) width *= 2;
        return width;
    }

    /// <summary>
    /// Floors <paramref name="utcTicks"/> to the boundary below it, measured in the local
    /// frame given by <paramref name="offsetTicks"/> (the viewer's UTC offset).
    /// <para>
    /// Aligning in UTC would be wrong for zones whose offset is not a whole number of
    /// bucket widths: in India (+05:30) an hourly bucket would start at :30 on the local
    /// clock. Shifting into the local frame before flooring puts it on the hour.
    /// </para>
    /// </summary>
    public static long AlignDown(long utcTicks, long width, long offsetTicks)
    {
        if (width <= 0) return utcTicks;

        long local = utcTicks + offsetTicks;
        return FloorDiv(local, width) * width - offsetTicks;
    }

    private static long CeilDiv(long a, long b) => (a + b - 1) / b;

    /// <summary>
    /// Division that rounds towards negative infinity. A timestamp is never negative, but
    /// <c>utcTicks + offsetTicks</c> can be for a value near tick 0 in a western zone, and
    /// C#'s truncating division would round that one bucket too far forward.
    /// </summary>
    private static long FloorDiv(long a, long b)
    {
        long q = a / b;
        if (a % b != 0 && (a < 0) != (b < 0)) q--;
        return q;
    }
}
