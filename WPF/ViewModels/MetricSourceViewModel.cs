using LumeLite.Core.Metrics;

namespace LumeLite.WPF.ViewModels;

/// <summary>
/// One card in the sidebar's performance-log section — a <see cref="MetricSource"/> dressed for
/// display, the same role <see cref="FileSourceViewModel"/> plays for a log file. Plain rather
/// than an ObservableObject: every property here is a straight read of the underlying source,
/// which never changes shape once loaded (colour is assigned once, before the source is added
/// to the store — see MainViewModel.TryLoadAsMetricSource), so there is nothing for a bound
/// control to be notified about.
/// </summary>
public sealed class MetricSourceViewModel
{
    public MetricSourceViewModel(MetricSource source) => Source = source;

    public MetricSource Source { get; }

    public string  FilePath     => Source.FilePath;
    public string  DisplayName  => Source.DisplayName;
    public string  ColorHex     => Source.ColorHex;
    public int     CounterCount => Source.Series.Count;

    /// <summary>"2 of 8 counters unavailable" when the recording started with a gap; null
    /// otherwise, so the card's extra line only appears when there is something to say.</summary>
    public string? Note => Source.Note;

    /// <summary>
    /// Local-time span of the recording. A source can be open with zero usable rows (every
    /// counter unavailable, <see cref="MetricSource.Note"/> then explains why), so this falls
    /// back to a placeholder rather than printing the tick-0 sentinel as a date.
    /// </summary>
    public string TimeSpanText => Source.HasData
        ? $"{ToLocal(Source.StartUtcTicks):g} – {ToLocal(Source.EndUtcTicks):t}"
        : "no data";

    private static DateTime ToLocal(long utcTicks)
        => new DateTime(utcTicks, DateTimeKind.Utc).ToLocalTime();
}
