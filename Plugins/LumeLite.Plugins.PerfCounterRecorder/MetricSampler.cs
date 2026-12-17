using LumeLite.Core.Metrics;

namespace LumeLite.Plugins.PerfCounterRecorder;

/// <summary>
/// Drives a recording: reads every counter once per tick and appends the values to one series
/// each, inside a single live <see cref="MetricSource"/>.
/// <para>
/// It brings no timer of its own. Who drives it — a DispatcherTimer in the application, a test
/// with chosen timestamps — is the caller's business; otherwise the cadence could only be
/// checked by really waiting, which makes for slow and flaky tests.
/// </para>
/// </summary>
public sealed class MetricSampler : IDisposable
{
    /// <summary>Eight hours at one second. Beyond that the ring drops the oldest sample.</summary>
    public const int DefaultCapacity = 28_800;

    private readonly ICounterSource _source;
    private readonly MetricStore    _store;
    private readonly int            _capacity;

    /// <summary>Series by counter identity, so a counter always lands in the same curve.</summary>
    private readonly Dictionary<(string Name, string Instance), MetricSeries> _series = new();

    /// <summary>Delta counters whose first — meaningless — reading has not been dropped yet.</summary>
    private readonly HashSet<(string Name, string Instance)> _awaitingSecondReading = new();

    /// <summary>
    /// Keys the previous tick reported. A key already in <see cref="_series"/> that is missing
    /// here counts as a fresh start when it reappears: Task 3 recreates a counter's handle when
    /// the GPU instance list is refreshed, and a freshly opened handle for a delta counter has
    /// no baseline, so its first reading after the gap is exactly as worthless as its very
    /// first reading ever.
    /// </summary>
    private HashSet<(string Name, string Instance)> _presentLastTick = new();

    public MetricSampler(ICounterSource source, MetricStore store, int capacity = DefaultCapacity)
    {
        _source   = source;
        _store    = store;
        _capacity = capacity;
    }

    public bool          IsRecording { get; private set; }
    public MetricSource? Current     { get; private set; }

    /// <summary>Raised after every tick that wrote something, so the chart can redraw.</summary>
    public event Action? Sampled;

    public void Start(string displayName, string colorHex)
    {
        if (IsRecording) return;

        // A synthetic path: the source has no file, but everything downstream — the store's
        // lookup, closing a source, the sidebar card — keys on FilePath.
        string path = $"live://{Guid.NewGuid():N}";

        Current = new MetricSource(path, displayName, colorHex, isLive: true);
        _series.Clear();
        _awaitingSecondReading.Clear();
        _presentLastTick.Clear();

        _store.Add(Current);
        IsRecording = true;
    }

    /// <summary>Freezes the recording. The source stays in the store and remains readable.</summary>
    public void Stop()
    {
        IsRecording = false;
        Current     = null;
    }

    public void Tick(long utcTicks)
    {
        if (!IsRecording || Current is null) return;

        IReadOnlyList<CounterSample> readings;
        try
        {
            readings = _source.ReadAll();
        }
        catch (Exception)
        {
            // ICounterSource promises not to throw. If one does anyway, end the recording
            // rather than let the exception reach the timer that drives us.
            Stop();
            return;
        }

        var presentThisTick = new HashSet<(string Name, string Instance)>();

        foreach (var sample in readings)
        {
            var key = (sample.Name, sample.Instance);
            presentThisTick.Add(key);

            if (!_series.TryGetValue(key, out var series))
            {
                series = new MetricSeries(sample.Name, sample.Instance, sample.Unit, _capacity);
                _series[key] = series;
                Current.Add(series);

                // Only a delta counter's *first* reading is worthless; a gauge reading zero is
                // a fact worth recording.
                if (sample.IsDelta) _awaitingSecondReading.Add(key);
            }
            else if (sample.IsDelta && !_presentLastTick.Contains(key))
            {
                // The counter was missing at least one tick and is back now, reusing the same
                // series rather than a new one. It has no memory of what came before the gap,
                // so this reading is as baseline-less as a first reading ever is.
                _awaitingSecondReading.Add(key);
            }

            if (_awaitingSecondReading.Remove(key)) continue;

            series.Append(utcTicks, sample.Value);
        }

        _presentLastTick = presentThisTick;

        Sampled?.Invoke();
    }

    public void Dispose() => Stop();
}
