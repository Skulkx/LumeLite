namespace LumeLite.WPF.Controls;

/// <summary>
/// Maps UTC ticks onto horizontal pixels and back for one plot rectangle.
/// <para>
/// Hit-testing, bar layout, selection overlays and axis labels all need the same
/// conversion. Keeping it in one place is what stops them from drifting apart when the
/// view window moves — the class of bug that made the old selection overlays, which held
/// raw pixel positions, slide out of place on every resize.
/// </para>
/// </summary>
public readonly struct TimeAxis
{
    public long   StartUtcTicks { get; }
    public long   EndUtcTicks   { get; }
    public double Left  { get; }
    public double Width { get; }

    public TimeAxis(long startUtcTicks, long endUtcTicks, double left, double width)
    {
        StartUtcTicks = startUtcTicks;
        EndUtcTicks   = Math.Max(endUtcTicks, startUtcTicks + 1);   // never a zero-width span
        Left          = left;
        Width         = Math.Max(width, 1);
    }

    public long SpanTicks => EndUtcTicks - StartUtcTicks;

    public double XOf(long utcTicks)
        => Left + (utcTicks - StartUtcTicks) / (double)SpanTicks * Width;

    /// <summary>
    /// Ticks at a pixel position. The ratio is clamped to one span either side so a stray
    /// coordinate — a drag released far outside the control — cannot overflow the result.
    /// </summary>
    public long TicksAt(double x)
    {
        double ratio = Math.Clamp((x - Left) / Width, -1.0, 2.0);
        return StartUtcTicks + (long)(ratio * SpanTicks);
    }

    /// <summary>Width in pixels of a duration.</summary>
    public double PixelsPer(long durationTicks)
        => durationTicks / (double)SpanTicks * Width;

    /// <summary>Duration covered by a pixel distance — used for panning.</summary>
    public long TicksPer(double pixels)
        => (long)(Math.Clamp(pixels / Width, -10.0, 10.0) * SpanTicks);
}
