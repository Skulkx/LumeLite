using System.Diagnostics;

using LumeLite.Core.Metrics;

namespace LumeLite.Plugins.PerfCounterRecorder;

/// <summary>One counter to read, described in the English names this code is written against.</summary>
public sealed record CounterSpec(
    string Object, string Counter, string Instance, MetricUnit Unit,
    bool IsDelta = false, bool SumOverInstances = false, float Scale = 1f);

/// <summary>
/// Reads the eight counters of the design from the running machine.
/// <para>
/// Counter names go through <see cref="PerfCounterNames"/> first: PerformanceCounter only
/// accepts the names of the installed language, and this code is written against the English
/// ones. Where a name has several candidates, the first that actually opens wins.
/// </para>
/// </summary>
public sealed class WindowsCounterSource : ICounterSource, IDisposable
{
    /// <summary>
    /// How long an enumerated instance list is trusted. GPU Engine has hundreds of instances,
    /// one per process and engine; enumerating that every second costs more than the
    /// measurement itself.
    /// </summary>
    private static readonly TimeSpan InstanceRefresh = TimeSpan.FromSeconds(30);

    private const float MegabytesToBytes = 1024f * 1024f;

    public static IReadOnlyList<CounterSpec> Specs { get; } =
    [
        new("Processor Information", "% Processor Time",       "_Total", MetricUnit.Percent),
        new("Memory",                "Committed Bytes",        "",       MetricUnit.Bytes),
        // PDH reports this one in megabytes; the series is in bytes, as it is for files.
        new("Memory",                "Available MBytes",       "",       MetricUnit.Bytes, Scale: MegabytesToBytes),
        new("Paging File",           "% Usage",                "_Total", MetricUnit.Percent),
        new("PhysicalDisk",          "Avg. Disk sec/Transfer", "_Total", MetricUnit.Seconds),
        new("PhysicalDisk",          "Disk Bytes/sec",         "_Total", MetricUnit.BytesPerSecond, IsDelta: true),
        new("GPU Engine",            "Utilization Percentage", "*",      MetricUnit.Percent, SumOverInstances: true),
        new("GPU Adapter Memory",    "Dedicated Usage",        "*",      MetricUnit.Bytes,   SumOverInstances: true),
    ];

    private readonly PerfCounterNames _names;
    private readonly List<string>     _unavailable = new();

    /// <summary>Opened counters per spec; empty where the spec could not be resolved.</summary>
    private readonly Dictionary<CounterSpec, List<PerformanceCounter>> _counters = new();

    private DateTime _instancesRefreshedUtc = DateTime.MinValue;

    public WindowsCounterSource(PerfCounterNames names)
    {
        _names = names;
        RefreshCounters();
    }

    /// <summary>English names of counters that could not be opened — shown on the source card.</summary>
    public IReadOnlyList<string> Unavailable => _unavailable;

    public int CounterCount => Specs.Count;

    public IReadOnlyList<CounterSample> ReadAll()
    {
        if (DateTime.UtcNow - _instancesRefreshedUtc > InstanceRefresh) RefreshCounters();

        var samples = new List<CounterSample>();

        foreach (var (spec, counters) in _counters)
        {
            if (counters.Count == 0) continue;

            if (spec.SumOverInstances)
            {
                var readings = new List<(string Instance, float Value)>();
                foreach (var c in counters)
                {
                    // An instance that vanished between two enumerations throws here. Swallow
                    // it one at a time — one dead process must not end the whole tick.
                    try { readings.Add((c.InstanceName, c.NextValue())); }
                    catch (Exception) { }
                }
                samples.AddRange(SumByEngineType(readings, SeriesNameOf(spec), spec.Unit));
                continue;
            }

            try { samples.Add(new CounterSample(SeriesNameOf(spec), spec.Instance, spec.Unit,
                                                counters[0].NextValue() * spec.Scale, spec.IsDelta)); }
            catch (Exception) { }
        }

        return samples;
    }

    /// <summary>The series keeps the English name, so legends read the same on every machine.</summary>
    private static string SeriesNameOf(CounterSpec spec) => spec.Counter;

    /// <summary>
    /// Engine type out of an instance name like
    /// <c>pid_1234_luid_0x…_phys_0_eng_0_engtype_3D</c>. Names without the marker are their own
    /// bucket — GPU Adapter Memory instances look nothing like this and must not be merged.
    /// </summary>
    public static string EngineTypeOf(string instanceName)
    {
        const string marker = "engtype_";
        int at = instanceName.LastIndexOf(marker, StringComparison.Ordinal);
        return at < 0 ? instanceName : instanceName[(at + marker.Length)..];
    }

    /// <summary>
    /// One figure per engine type across all processes, the way the Task Manager shows it. The
    /// sum is deliberately not clamped: several engines busy at once legitimately exceed 100 %,
    /// and the Y scale is built to let a percent series break its pin.
    /// </summary>
    public static IReadOnlyList<CounterSample> SumByEngineType(
        IEnumerable<(string Instance, float Value)> readings, string seriesName, MetricUnit unit)
    {
        var byType = new Dictionary<string, float>(StringComparer.Ordinal);

        foreach (var (instance, value) in readings)
        {
            string type = EngineTypeOf(instance);
            byType[type] = byType.TryGetValue(type, out float sum) ? sum + value : value;
        }

        return byType.Select(kv => new CounterSample(seriesName, kv.Key, unit, kv.Value, false))
                     .ToList();
    }

    /// <summary>
    /// Re-enumerates the wildcard specs only. The fixed ones keep the handles they were opened
    /// with, because a rate counter measures against its own previous reading: a fresh handle
    /// has no baseline and answers the next read with zero. Re-opening "Disk Bytes/sec" every
    /// half minute would therefore stamp a dip into the curve every half minute.
    /// </summary>
    private void RefreshCounters()
    {
        foreach (var spec in Specs)
        {
            bool alreadyOpen = _counters.TryGetValue(spec, out var existing) && existing.Count > 0;

            // Only the wildcard specs need re-enumerating — that is what the 30-second budget
            // is for. A fixed counter that opened once stays open.
            if (alreadyOpen && spec.Instance != "*") continue;

            if (existing is not null)
                foreach (var c in existing) c.Dispose();

            var opened = TryOpen(spec);
            _counters[spec] = opened;
        }

        _unavailable.Clear();
        foreach (var (spec, opened) in _counters)
            if (opened.Count == 0) _unavailable.Add($"{spec.Object}\\{spec.Counter}");

        _instancesRefreshedUtc = DateTime.UtcNow;
    }

    /// <summary>
    /// Opens a spec's counters, trying every translation candidate. Returns an empty list when
    /// none works — a missing counter is an ordinary outcome (no GPU counters before Windows 10
    /// 1709, none in many VMs and RDP sessions), never a reason to fail.
    /// </summary>
    private List<PerformanceCounter> TryOpen(CounterSpec spec)
    {
        foreach (string categoryName in _names.Translate(spec.Object))
        {
            foreach (string counterName in _names.Translate(spec.Counter))
            {
                try
                {
                    if (!PerformanceCounterCategory.Exists(categoryName)) continue;
                    var category = new PerformanceCounterCategory(categoryName);

                    if (spec.Instance == "*")
                    {
                        var list = new List<PerformanceCounter>();
                        foreach (string instance in category.GetInstanceNames())
                        {
                            try { list.Add(new PerformanceCounter(categoryName, counterName, instance, readOnly: true)); }
                            catch (Exception) { }
                        }
                        if (list.Count > 0) return list;
                        continue;
                    }

                    return [new PerformanceCounter(categoryName, counterName, spec.Instance, readOnly: true)];
                }
                catch (Exception) { }
            }
        }

        return [];
    }

    public void Dispose()
    {
        foreach (var list in _counters.Values)
            foreach (var c in list) c.Dispose();

        _counters.Clear();
    }
}
