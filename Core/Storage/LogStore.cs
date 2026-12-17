using LumeLite.Core.Models;

namespace LumeLite.Core.Storage;

/// <summary>
/// All loaded files plus the global chronological order across them.
/// The order is an array of packed <see cref="RowRef"/> values (8 bytes each),
/// so merging files never touches the records themselves.
/// </summary>
public sealed class LogStore : IDisposable
{
    private readonly List<LogFileSlice?> _slices = new();
    private readonly object _sliceGate = new();
    private long[] _order = [];
    private int    _orderCount;

    /// <summary>Entries whose format carried no timestamp; they sort to the front.</summary>
    public int NoTimestampCount { get; private set; }

    public IReadOnlyList<LogFileSlice> Slices
        => _slices.Where(s => s != null).Select(s => s!).ToList();

    public int SliceCount => _slices.Count;

    public ReadOnlySpan<long> Order => _order.AsSpan(0, _orderCount);

    public int TotalCount => _orderCount;

    /// <summary>Per-level totals across every live slice, without touching the records.</summary>
    public int[] GetLevelCounts()
    {
        // Loads reserve/publish slices on a background thread; the counts are read from
        // the UI thread after a filter pass, so the list needs a stable snapshot.
        lock (_sliceGate)
        {
            var counts = new int[LogFileSlice.LevelCount];
            foreach (var slice in _slices)
            {
                if (slice is null) continue;
                for (int i = 0; i < counts.Length; i++)
                    counts[i] += slice.LevelCounts[i];
            }
            return counts;
        }
    }

    public int AddSlice(LogFileSlice slice)
    {
        lock (_sliceGate)
        {
            _slices.Add(slice);
            return _slices.Count - 1;
        }
    }

    /// <summary>Allocates the next slice index without publishing a slice yet.</summary>
    public int ReserveSliceIndex()
    {
        lock (_sliceGate)
        {
            _slices.Add(null);
            return _slices.Count - 1;
        }
    }

    public void PublishSlice(int index, LogFileSlice slice)
    {
        lock (_sliceGate) _slices[index] = slice;
    }

    public LogFileSlice? GetSlice(int index)
        => (uint)index < (uint)_slices.Count ? _slices[index] : null;

    public void RemoveSlice(int sliceIndex)
    {
        lock (_sliceGate)
        {
            if ((uint)sliceIndex >= (uint)_slices.Count) return;
            _slices[sliceIndex]?.Dispose();
            _slices[sliceIndex] = null;    // keep the index so surviving RowRefs stay valid
        }
        RebuildOrder();
    }

    public LogFileSlice? FindSliceByPath(string filePath)
        => _slices.FirstOrDefault(s => s != null &&
               string.Equals(s.FilePath, filePath, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Rebuilds the global order. Slices already in ascending time — the normal case
    /// for CMTrace — are detected with an O(n) scan and merged as-is; only out-of-order
    /// slices pay for a sort, and then only over their own keys.
    /// </summary>
    public void RebuildOrder()
    {
        var live = new List<LogFileSlice>();
        foreach (var s in _slices) if (s != null && s.Count > 0) live.Add(s);

        int total = live.Sum(s => s.Count);
        if (_order.Length < total) _order = new long[Math.Max(total, 1024)];
        _orderCount = total;

        if (total == 0) { NoTimestampCount = 0; return; }

        // Per-slice row order, sorted only where necessary.
        var perSlice = new int[live.Count][];
        for (int si = 0; si < live.Count; si++)
        {
            var slice = live[si];
            var rows  = new int[slice.Count];
            for (int i = 0; i < rows.Length; i++) rows[i] = i;

            if (!IsAscending(slice))
            {
                var keys = new long[slice.Count];
                for (int i = 0; i < keys.Length; i++) keys[i] = slice[i].TimestampUtcTicks;
                Array.Sort(keys, rows);
            }
            perSlice[si] = rows;
        }

        // k-way merge; k is the number of open files, in practice well under 20.
        var cursor = new int[live.Count];
        int outIdx = 0;
        int noTs   = 0;

        while (outIdx < total)
        {
            int  best     = -1;
            long bestKey  = long.MaxValue;

            for (int si = 0; si < live.Count; si++)
            {
                if (cursor[si] >= perSlice[si].Length) continue;
                long key = live[si][perSlice[si][cursor[si]]].TimestampUtcTicks;
                if (best < 0 || key < bestKey) { best = si; bestKey = key; }
            }

            if (best < 0) break;

            int row = perSlice[best][cursor[best]++];
            _order[outIdx++] = RowRef.Pack(live[best].SliceIndex, row);
            if (bestKey == LogRecord.NoTimestamp) noTs++;
        }

        NoTimestampCount = noTs;
    }

    private static bool IsAscending(LogFileSlice slice)
    {
        for (int i = 1; i < slice.Count; i++)
            if (slice[i].TimestampUtcTicks < slice[i - 1].TimestampUtcTicks) return false;
        return true;
    }

    public ref readonly LogRecord RecordAt(int orderIndex)
    {
        long r = _order[orderIndex];
        return ref _slices[RowRef.Slice(r)]![RowRef.Row(r)];
    }

    public LogFileSlice SliceAt(int orderIndex) => _slices[RowRef.Slice(_order[orderIndex])]!;

    public LogEntry MaterializeAt(int orderIndex) => Materialize(_order[orderIndex]);

    public LogEntry Materialize(long rowRef)
    {
        var slice = _slices[RowRef.Slice(rowRef)]
                    ?? throw new InvalidOperationException("Slice wurde bereits geschlossen.");
        return slice.Materialize(RowRef.Row(rowRef));
    }

    /// <summary>Lazily materialises a selection — used by export and by the console front-ends.</summary>
    public IEnumerable<LogEntry> MaterializeRange(IEnumerable<int> orderIndices)
    {
        foreach (int i in orderIndices) yield return MaterializeAt(i);
    }

    public IEnumerable<LogEntry> MaterializeAll()
    {
        for (int i = 0; i < _orderCount; i++) yield return MaterializeAt(i);
    }

    /// <summary>Index of the first entry at or after <paramref name="utcTicks"/>, ignoring the untimed prefix.</summary>
    public int LowerBound(long utcTicks)
    {
        int lo = NoTimestampCount, hi = _orderCount;
        while (lo < hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (RecordAt(mid).TimestampUtcTicks < utcTicks) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }

    /// <summary>Index one past the last entry at or before <paramref name="utcTicks"/>.</summary>
    public int UpperBound(long utcTicks)
    {
        int lo = NoTimestampCount, hi = _orderCount;
        while (lo < hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (RecordAt(mid).TimestampUtcTicks <= utcTicks) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }

    /// <summary>
    /// Position of a row in the global order, or -1. Narrows by timestamp first, so
    /// jumping to a bookmark costs a binary search plus a short local scan rather than
    /// a walk over every entry.
    /// </summary>
    public int FindOrderIndex(long rowRef)
    {
        int sliceIndex = RowRef.Slice(rowRef);
        int row        = RowRef.Row(rowRef);
        var slice      = GetSlice(sliceIndex);
        if (slice == null || (uint)row >= (uint)slice.Count) return -1;

        long ticks = slice[row].TimestampUtcTicks;

        if (ticks == LogRecord.NoTimestamp)
        {
            for (int i = 0; i < NoTimestampCount; i++)
                if (_order[i] == rowRef) return i;
            return -1;
        }

        for (int i = LowerBound(ticks); i < _orderCount && RecordAt(i).TimestampUtcTicks == ticks; i++)
            if (_order[i] == rowRef) return i;
        return -1;
    }

    public long MinTimestampUtcTicks
        => Slices.Where(s => s.Count > 0 && s.MinTimestampUtcTicks <= s.MaxTimestampUtcTicks)
                 .Select(s => s.MinTimestampUtcTicks)
                 .DefaultIfEmpty(long.MaxValue).Min();

    public long MaxTimestampUtcTicks
        => Slices.Where(s => s.Count > 0 && s.MinTimestampUtcTicks <= s.MaxTimestampUtcTicks)
                 .Select(s => s.MaxTimestampUtcTicks)
                 .DefaultIfEmpty(long.MinValue).Max();

    public void Dispose()
    {
        foreach (var s in _slices) s?.Dispose();
        _slices.Clear();
        _order = [];
        _orderCount = 0;
    }
}
