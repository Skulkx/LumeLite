namespace LumeLite.Core.Metrics;

/// <summary>
/// What a series measures. Drives both the Y scaling and how a value is written out —
/// a percentage and a byte count cannot share an axis or a format.
/// </summary>
public enum MetricUnit
{
    Percent,
    Bytes,
    BytesPerSecond,
    Seconds,
    Count,

    // Seit Etappe 3: der Akku-Analyzer liest sie aus Logcat-Zeilen (Spec 6.5).
    Celsius,
    Millivolt,
    Milliampere,
}

public static class MetricUnitFormatter
{
    private static readonly string[] ByteUnits = ["B", "KB", "MB", "GB", "TB"];

    /// <summary>
    /// Formats for the legend and the crosshair. Invariant-free on purpose: this is display
    /// text, so it follows the viewer's culture, unlike everything parsed out of a file.
    /// </summary>
    public static string Format(double value, MetricUnit unit) => unit switch
    {
        MetricUnit.Percent        => $"{value:N1} %",
        MetricUnit.Bytes          => FormatBytes(value),
        MetricUnit.BytesPerSecond => FormatBytes(value) + "/s",
        // Disk latency lives in the millisecond range; seconds would print 0,00 all day.
        MetricUnit.Seconds        => $"{value * 1000:N2} ms",
        MetricUnit.Celsius        => $"{value:N1} °C",
        MetricUnit.Millivolt      => $"{value:N0} mV",
        MetricUnit.Milliampere    => $"{value:N0} mA",
        _                         => $"{value:N0}",
    };

    private static string FormatBytes(double value)
    {
        double v = Math.Abs(value);
        int unit = 0;
        while (v >= 1024 && unit < ByteUnits.Length - 1) { v /= 1024; unit++; }
        if (value < 0) v = -v;
        return unit == 0 ? $"{v:N0} {ByteUnits[unit]}" : $"{v:N2} {ByteUnits[unit]}";
    }
}
