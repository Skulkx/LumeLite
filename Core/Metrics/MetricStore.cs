namespace LumeLite.Core.Metrics;

/// <summary>
/// Holds every metric source. Kept apart from <see cref="Storage.LogStore"/> on purpose:
/// metrics are dense, numeric and evenly clocked, and they have to work with no log file
/// open at all, which anything hanging off the filter run could not do.
/// </summary>
public sealed class MetricStore
{
    private readonly List<MetricSource> _sources = new();

    /// <summary>Raised after any change to the set of sources.</summary>
    public event Action? Changed;

    public IReadOnlyList<MetricSource> Sources => _sources;

    public void Add(MetricSource source)
    {
        _sources.Add(source);
        Changed?.Invoke();
    }

    public bool Remove(string filePath)
    {
        int i = _sources.FindIndex(s => string.Equals(s.FilePath, filePath, StringComparison.OrdinalIgnoreCase));
        if (i < 0) return false;

        _sources.RemoveAt(i);
        Changed?.Invoke();
        return true;
    }

    public void Clear()
    {
        if (_sources.Count == 0) return;      // silence is not a change

        _sources.Clear();
        Changed?.Invoke();
    }

    public bool HasData => MaxUtcTicks > MinUtcTicks || (MaxUtcTicks > 0 && MinUtcTicks > 0);

    public long MinUtcTicks
    {
        get
        {
            long min = long.MaxValue;
            foreach (var s in _sources) if (s.HasData && s.StartUtcTicks < min) min = s.StartUtcTicks;
            return min == long.MaxValue ? 0 : min;
        }
    }

    public long MaxUtcTicks
    {
        get
        {
            long max = 0;
            foreach (var s in _sources) if (s.HasData && s.EndUtcTicks > max) max = s.EndUtcTicks;
            return max;
        }
    }

    public MetricSource? Find(string filePath)
        => _sources.FirstOrDefault(s => string.Equals(s.FilePath, filePath, StringComparison.OrdinalIgnoreCase));
}
