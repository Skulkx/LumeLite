using System.Text;
using LumeLite.Core.Models;
using LumeLite.Core.Storage;
using Xunit;

namespace LumeLite.Tests.Storage;

public class LogStoreTests : IDisposable
{
    private readonly List<string> _temp = new();
    private readonly LogStore _store = new();

    /// <summary>Builds a slice whose entries carry the given UTC ticks, in the given order.</summary>
    private LogFileSlice AddSlice(params long[] ticks)
    {
        var content = string.Concat(ticks.Select((_, i) => $"line{i}\n"));
        var path = Path.Combine(Path.GetTempPath(), $"mlv2-{Guid.NewGuid():N}.log");
        File.WriteAllText(path, content, new UTF8Encoding(false));
        _temp.Add(path);

        var mapped = MappedLogFile.Open(path);
        int index  = _store.ReserveSliceIndex();
        var slice  = new LogFileSlice(index, path, mapped, "Test");

        int offset = 0;
        for (int i = 0; i < ticks.Length; i++)
        {
            int len = $"line{i}".Length;
            slice.Add(new LogRecord
            {
                TimestampUtcTicks = ticks[i],
                RawOffset = offset, RawLength = len,
                MsgStart = 0, MsgLength = (ushort)len,
                LineNumber = i + 1,
            });
            offset += len + 1;
        }

        _store.PublishSlice(index, slice);
        return slice;
    }

    private static long T(int hour) => new DateTime(2026, 7, 30, hour, 0, 0, DateTimeKind.Utc).Ticks;

    private long[] OrderedTicks()
    {
        var result = new long[_store.TotalCount];
        for (int i = 0; i < result.Length; i++) result[i] = _store.RecordAt(i).TimestampUtcTicks;
        return result;
    }

    public void Dispose()
    {
        _store.Dispose();
        foreach (var p in _temp) { try { File.Delete(p); } catch { /* best effort */ } }
    }

    [Fact]
    public void MergesTwoSlicesInTimestampOrder()
    {
        AddSlice(T(8), T(12), T(16));
        AddSlice(T(9), T(13));
        _store.RebuildOrder();

        Assert.Equal(5, _store.TotalCount);
        Assert.Equal(new[] { T(8), T(9), T(12), T(13), T(16) }, OrderedTicks());
    }

    [Fact]
    public void MergesThreeSlices()
    {
        AddSlice(T(1), T(10));
        AddSlice(T(2), T(11));
        AddSlice(T(3), T(12));
        _store.RebuildOrder();
        Assert.Equal(new[] { T(1), T(2), T(3), T(10), T(11), T(12) }, OrderedTicks());
    }

    [Fact]
    public void EntriesWithoutTimestampSortFirst()
    {
        AddSlice(T(12), LogRecord.NoTimestamp, T(8));
        _store.RebuildOrder();

        Assert.Equal(LogRecord.NoTimestamp, _store.RecordAt(0).TimestampUtcTicks);
        Assert.Equal(1, _store.NoTimestampCount);
        Assert.Equal(new[] { LogRecord.NoTimestamp, T(8), T(12) }, OrderedTicks());
    }

    [Fact]
    public void NoTimestampCountMatchesLeadingBlock()
    {
        AddSlice(LogRecord.NoTimestamp, T(8));
        AddSlice(LogRecord.NoTimestamp, LogRecord.NoTimestamp, T(9));
        _store.RebuildOrder();
        Assert.Equal(3, _store.NoTimestampCount);
    }

    [Fact]
    public void SortsSliceThatIsNotChronological()
    {
        AddSlice(T(16), T(8), T(12));
        _store.RebuildOrder();
        Assert.Equal(new[] { T(8), T(12), T(16) }, OrderedTicks());
    }

    /// <summary>
    /// RebuildOrder skips sorting for slices that are already ascending. Both paths
    /// must produce byte-identical order, or the optimisation is a correctness bug.
    /// </summary>
    [Fact]
    public void AscendingFastPathMatchesTheSortingPath()
    {
        // Ascending input takes the fast path
        AddSlice(T(6), T(8), T(10), T(12), T(14));
        _store.RebuildOrder();
        var viaFastPath = OrderedTicks();

        // Same timestamps, shuffled, forces the sort
        using var shuffled = new LogStore();
        var path = Path.Combine(Path.GetTempPath(), $"mlv2-{Guid.NewGuid():N}.log");
        File.WriteAllText(path, "aaaaa\n", new UTF8Encoding(false));
        _temp.Add(path);
        var mapped = MappedLogFile.Open(path);
        int idx    = shuffled.ReserveSliceIndex();
        var slice  = new LogFileSlice(idx, path, mapped, "Test");
        foreach (var t in new[] { T(12), T(6), T(14), T(8), T(10) })
            slice.Add(new LogRecord { TimestampUtcTicks = t, RawOffset = 0, RawLength = 1 });
        shuffled.PublishSlice(idx, slice);
        shuffled.RebuildOrder();

        var viaSort = new long[shuffled.TotalCount];
        for (int i = 0; i < viaSort.Length; i++) viaSort[i] = shuffled.RecordAt(i).TimestampUtcTicks;

        Assert.Equal(viaFastPath, viaSort);
    }

    [Fact]
    public void StableForEqualTimestamps()
    {
        var a = AddSlice(T(8), T(8), T(8));
        _store.RebuildOrder();
        // Equal keys must keep original row order within the slice
        for (int i = 0; i < 3; i++)
            Assert.Equal(i + 1, _store.RecordAt(i).LineNumber);
    }

    [Fact]
    public void MaterializeResolvesAcrossSlices()
    {
        var a = AddSlice(T(8));
        var b = AddSlice(T(9));
        _store.RebuildOrder();

        Assert.Equal(a.FilePath, _store.MaterializeAt(0).SourceFile);
        Assert.Equal(b.FilePath, _store.MaterializeAt(1).SourceFile);
        Assert.Equal("line0",    _store.MaterializeAt(0).Message);
    }

    [Fact]
    public void MaterializeByRowRefWorks()
    {
        var a = AddSlice(T(8), T(9));
        _store.RebuildOrder();
        var e = _store.Materialize(RowRef.Pack(a.SliceIndex, 1));
        Assert.Equal(2, e.LineNumber);
    }

    [Fact]
    public void RemoveSliceDropsItsEntriesFromOrder()
    {
        var a = AddSlice(T(8), T(12));
        var b = AddSlice(T(9));
        _store.RebuildOrder();
        Assert.Equal(3, _store.TotalCount);

        _store.RemoveSlice(a.SliceIndex);

        Assert.Equal(1, _store.TotalCount);
        Assert.Equal(T(9), _store.RecordAt(0).TimestampUtcTicks);
    }

    [Fact]
    public void RemainingRowRefsStayValidAfterRemoval()
    {
        var a = AddSlice(T(8));
        var b = AddSlice(T(9));
        _store.RebuildOrder();

        var bRef = RowRef.Pack(b.SliceIndex, 0);
        _store.RemoveSlice(a.SliceIndex);

        // b's index must not shift when a is removed, or bookmarks would point elsewhere
        Assert.Equal(b.FilePath, _store.Materialize(bRef).SourceFile);
    }

    [Fact]
    public void EmptyStoreIsSafe()
    {
        _store.RebuildOrder();
        Assert.Equal(0, _store.TotalCount);
        Assert.Equal(0, _store.NoTimestampCount);
        Assert.Empty(_store.MaterializeAll());
    }

    [Fact]
    public void SliceWithNoRecordsIsIgnored()
    {
        AddSlice();
        AddSlice(T(8));
        _store.RebuildOrder();
        Assert.Equal(1, _store.TotalCount);
    }

    [Fact]
    public void LowerBoundFindsFirstEntryAtOrAfter()
    {
        AddSlice(T(8), T(10), T(12), T(14));
        _store.RebuildOrder();

        Assert.Equal(0, _store.LowerBound(T(8)));
        Assert.Equal(1, _store.LowerBound(T(9)));
        Assert.Equal(1, _store.LowerBound(T(10)));
        Assert.Equal(4, _store.LowerBound(T(20)));
    }

    [Fact]
    public void UpperBoundFindsIndexPastLastMatch()
    {
        AddSlice(T(8), T(10), T(10), T(14));
        _store.RebuildOrder();

        Assert.Equal(1, _store.UpperBound(T(8)));
        Assert.Equal(3, _store.UpperBound(T(10)));
        Assert.Equal(4, _store.UpperBound(T(23)));
    }

    [Fact]
    public void BoundsSkipTheUntimedPrefix()
    {
        AddSlice(LogRecord.NoTimestamp, LogRecord.NoTimestamp, T(10));
        _store.RebuildOrder();

        Assert.Equal(2, _store.NoTimestampCount);
        Assert.Equal(2, _store.LowerBound(T(0)));    // never returns into the untimed block
        Assert.Equal(3, _store.UpperBound(T(23)));
    }

    [Fact]
    public void ExposesGlobalTimeBounds()
    {
        AddSlice(T(8), T(12));
        AddSlice(T(6), T(20));
        _store.RebuildOrder();

        Assert.Equal(T(6),  _store.MinTimestampUtcTicks);
        Assert.Equal(T(20), _store.MaxTimestampUtcTicks);
    }

    [Fact]
    public void FindSliceByPathIsCaseInsensitive()
    {
        var a = AddSlice(T(8));
        Assert.Same(a, _store.FindSliceByPath(a.FilePath.ToUpperInvariant()));
        Assert.Null(_store.FindSliceByPath(@"C:\nope.log"));
    }

    [Fact]
    public void MaterializeRangeIsLazy()
    {
        AddSlice(T(8), T(9), T(10));
        _store.RebuildOrder();

        int produced = 0;
        IEnumerable<int> Indices()
        {
            for (int i = 0; i < 3; i++) { produced++; yield return i; }
        }

        var seq = _store.MaterializeRange(Indices());
        Assert.Equal(0, produced);          // nothing pulled yet
        var first = seq.First();
        Assert.Equal(1, produced);          // only the first index consumed
    }

    [Fact]
    public void RebuildOrderIsIdempotent()
    {
        AddSlice(T(8), T(12));
        AddSlice(T(9));
        _store.RebuildOrder();
        var once = OrderedTicks();
        _store.RebuildOrder();
        Assert.Equal(once, OrderedTicks());
    }
}
