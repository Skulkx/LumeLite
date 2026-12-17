namespace LumeLite.Core.Metrics;

/// <summary>
/// One curve: timestamps and values in two parallel ring buffers, strictly ascending.
/// <para>
/// Two arrays rather than an array of structs because the whole point is scanning a
/// window of timestamps to find where to start drawing — that walk stays in one cache
/// line per eight samples, and the values are only touched for the samples that survive.
/// </para>
/// <para>
/// The buffer is a ring so a live recording cannot grow without bound. Eight hours at one
/// second is 28.800 samples, at 12 bytes each roughly 346 KB per series. Series read from
/// a file are given their line count as capacity and never wrap.
/// </para>
/// </summary>
public sealed class MetricSeries
{
    private readonly long[]  _ticks;
    private readonly float[] _values;
    private int _head;            // next write position
    private int _count;

    public MetricSeries(string name, string instance, MetricUnit unit, int capacity)
    {
        if (capacity < 1) throw new ArgumentOutOfRangeException(nameof(capacity));

        Name     = name;
        Instance = instance;
        Unit     = unit;
        _ticks   = new long[capacity];
        _values  = new float[capacity];
    }

    public string     Name     { get; }
    public string     Instance { get; }
    public MetricUnit Unit     { get; }

    public int Capacity => _ticks.Length;
    public int Count    => _count;

    /// <summary>Name as it belongs in a legend — the instance only when there is one.</summary>
    public string DisplayName => string.IsNullOrEmpty(Instance) ? Name : $"{Name} ({Instance})";

    public long StartUtcTicks => _count == 0 ? 0 : TickAt(0);
    public long EndUtcTicks   => _count == 0 ? 0 : TickAt(_count - 1);

    public long TickAt(int i)   => _ticks[Index(i)];
    public float ValueAt(int i) => _values[Index(i)];

    private int Index(int i)
    {
        if ((uint)i >= (uint)_count) throw new ArgumentOutOfRangeException(nameof(i));
        int first = _count == Capacity ? _head : 0;
        return (first + i) % Capacity;
    }

    /// <summary>
    /// Appends a sample. Anything not newer than the last one is dropped: the binary search
    /// over the window depends on the order, and a file with a stray row must not cost every
    /// later read a sort.
    /// </summary>
    public void Append(long utcTicks, float value)
    {
        if (_count > 0 && utcTicks <= EndUtcTicks) return;

        _ticks[_head]  = utcTicks;
        _values[_head] = value;
        _head          = (_head + 1) % Capacity;
        if (_count < Capacity) _count++;

        _intervalDirty = true;
    }

    /// <summary>
    /// Half-open index range `[Start, End)` covering the window, reaching one sample past
    /// each edge so the drawn line enters and leaves the view instead of beginning at its
    /// border. A sample sitting exactly on an edge already is that sample — extending there
    /// too would drag in a value the window does not contain.
    /// </summary>
    public (int Start, int End) WindowRange(long fromUtcTicks, long toUtcTicks)
    {
        if (_count == 0) return (0, 0);

        // No overlap at all: nothing to draw. Without this the extension below would still
        // hand out the single nearest sample, and a curve would appear at the edge of a
        // window that its recording never reached.
        if (toUtcTicks < StartUtcTicks || fromUtcTicks > EndUtcTicks) return (0, 0);

        int start = LowerBound(fromUtcTicks);
        if (start > 0 && (start == _count || TickAt(start) > fromUtcTicks)) start--;

        int end = UpperBound(toUtcTicks);
        if (end < _count && (end == 0 || TickAt(end - 1) < toUtcTicks)) end++;

        return start >= end ? (start, start) : (start, end);
    }

    /// <summary>First index whose timestamp is at or after <paramref name="utcTicks"/>.</summary>
    private int LowerBound(long utcTicks)
    {
        int lo = 0, hi = _count;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (TickAt(mid) < utcTicks) lo = mid + 1; else hi = mid;
        }
        return lo;
    }

    /// <summary>First index whose timestamp is strictly after <paramref name="utcTicks"/>.</summary>
    private int UpperBound(long utcTicks)
    {
        int lo = 0, hi = _count;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (TickAt(mid) <= utcTicks) lo = mid + 1; else hi = mid;
        }
        return lo;
    }

    private long _interval;
    private bool _intervalDirty = true;

    /// <summary>
    /// Typical distance between two samples, used as the yardstick for what counts as a
    /// recording gap. The median rather than the mean: a single pause of an hour would drag
    /// a mean far enough that no gap is ever detected again.
    /// </summary>
    public long EstimatedIntervalTicks
    {
        get
        {
            if (!_intervalDirty) return _interval;
            _intervalDirty = false;

            if (_count < 2) return _interval = 0;

            int take = Math.Min(_count - 1, 64);
            var deltas = new long[take];
            for (int i = 0; i < take; i++) deltas[i] = TickAt(i + 1) - TickAt(i);
            Array.Sort(deltas);

            return _interval = deltas[take / 2];
        }
    }
}
