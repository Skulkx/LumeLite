namespace LumeLite.Core.Metrics;

/// <summary>
/// Where a set of curves came from — one file, or one live recording. Mirrors what
/// <see cref="Models.LogSource"/> is for log files, deliberately down to the colour, so the
/// sidebar can show both kinds of source in the same list.
/// </summary>
public sealed class MetricSource
{
    private readonly List<MetricSeries> _series = new();

    public MetricSource(string filePath, string displayName, string colorHex, bool isLive = false)
    {
        FilePath    = filePath;
        DisplayName = displayName;
        ColorHex    = colorHex;
        IsLive      = isLive;
    }

    public string FilePath    { get; }
    public string DisplayName { get; }

    /// <summary>
    /// Settable, unlike FilePath/DisplayName: a reader has no way to know how many metric
    /// sources are already open when it constructs this, so it cannot pick a colour that will
    /// not repeat one already on screen. MainViewModel.TryLoadAsMetricSource assigns the real
    /// colour right after TryRead returns, before the source is ever added to the store — no
    /// consumer sees the reader's placeholder.
    /// </summary>
    public string ColorHex    { get; set; }

    public bool   IsLive      { get; }

    /// <summary>
    /// Set when the source loaded but not completely — "2 of 8 counters unavailable". Shown
    /// on the card, because a curve that is simply absent is otherwise indistinguishable
    /// from one that is flat.
    /// </summary>
    public string? Note { get; set; }

    public IReadOnlyList<MetricSeries> Series => _series;

    public void Add(MetricSeries series) => _series.Add(series);

    public long StartUtcTicks
    {
        get
        {
            long min = long.MaxValue;
            foreach (var s in _series) if (s.Count > 0 && s.StartUtcTicks < min) min = s.StartUtcTicks;
            return min == long.MaxValue ? 0 : min;
        }
    }

    public long EndUtcTicks
    {
        get
        {
            long max = 0;
            foreach (var s in _series) if (s.Count > 0 && s.EndUtcTicks > max) max = s.EndUtcTicks;
            return max;
        }
    }

    public bool HasData => EndUtcTicks > 0;
}
