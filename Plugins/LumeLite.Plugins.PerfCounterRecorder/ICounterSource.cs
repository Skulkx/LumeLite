using LumeLite.Core.Metrics;

namespace LumeLite.Plugins.PerfCounterRecorder;

/// <summary>
/// One reading. <paramref name="IsDelta"/> marks counters whose first reading is meaningless
/// because they report a change since the previous sample — the sampler drops that one.
/// </summary>
public readonly record struct CounterSample(
    string Name, string Instance, MetricUnit Unit, float Value, bool IsDelta);

/// <summary>
/// Where readings come from. An interface, because the alternative — reading
/// <c>PerformanceCounter</c> straight from the sampler — makes the sampler untestable on any
/// machine that lacks the counters, which includes every build agent and any Windows whose
/// GPU counters predate 1709.
/// </summary>
public interface ICounterSource
{
    /// <summary>Reads every counter once. Never throws: a counter that fails is left out.</summary>
    IReadOnlyList<CounterSample> ReadAll();

    /// <summary>English names of counters that could not be opened — shown on the source card
    /// and used to decide whether a recording can start at all.</summary>
    IReadOnlyList<string> Unavailable { get; }

    /// <summary>
    /// Total number of counters this source knows about. Needed alongside <see cref="Unavailable"/>
    /// for the "N of M counters unavailable" message — <c>Unavailable.Count</c> alone cannot tell
    /// "one of one missing" from "one of eight missing".
    /// </summary>
    int CounterCount { get; }
}
