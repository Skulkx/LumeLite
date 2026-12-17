using System.Collections;
using System.Collections.Specialized;
using System.Text;
using LumeLite.Core.Models;
using LumeLite.Core.Storage;
using LumeLite.WPF;
using Xunit;

namespace LumeLite.Tests.Storage;

public class VirtualizedEntryListTests : IDisposable
{
    private readonly List<string> _temp = new();
    private readonly LogStore _store = new();

    public VirtualizedEntryListTests() => BuildSlice(10_000);

    private void BuildSlice(int count)
    {
        var sb   = new StringBuilder();
        var meta = new List<(int Start, int Len)>();
        for (int i = 0; i < count; i++)
        {
            var text = $"entry {i}";
            meta.Add((sb.Length, text.Length));
            sb.Append(text).Append('\n');
        }

        var path = Path.Combine(Path.GetTempPath(), $"mlv2-{Guid.NewGuid():N}.log");
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
        _temp.Add(path);

        var mapped = MappedLogFile.Open(path);
        int idx    = _store.ReserveSliceIndex();
        var slice  = new LogFileSlice(idx, path, mapped, "Test");

        var baseTime = new DateTime(2026, 7, 30, 0, 0, 0, DateTimeKind.Utc);
        for (int i = 0; i < count; i++)
            slice.Add(new LogRecord
            {
                TimestampUtcTicks = baseTime.AddSeconds(i).Ticks,
                RawOffset = meta[i].Start, RawLength = meta[i].Len,
                MsgStart = 0, MsgLength = (ushort)meta[i].Len,
                LineNumber = i + 1,
                Level = (byte)LogLevel.Info,
            });

        _store.PublishSlice(idx, slice);
        _store.RebuildOrder();
    }

    private FilterResult AllEntries()
        => FilterEngine.Apply(_store, new FilterSpec());

    private VirtualizedEntryList NewList()
    {
        var list = new VirtualizedEntryList(_store);
        list.SetResult(AllEntries());
        return list;
    }

    public void Dispose()
    {
        _store.Dispose();
        foreach (var p in _temp) { try { File.Delete(p); } catch { /* best effort */ } }
    }

    [Fact]
    public void IndexerMaterializesFromStore()
    {
        var list = NewList();
        Assert.Equal("entry 0",    list[0].Message);
        Assert.Equal("entry 4999", list[4999].Message);
    }

    [Fact]
    public void CountReflectsFilterResult()
    {
        var list = NewList();
        Assert.Equal(10_000, list.Count);
    }

    /// <summary>WPF compares SelectedItem by reference, so repeated access must not re-materialise.</summary>
    [Fact]
    public void RepeatedIndexAccessReturnsSameInstance()
    {
        var list = NewList();
        Assert.Same(list[42], list[42]);
    }

    [Fact]
    public void SetResultRaisesExactlyOneResetNotification()
    {
        var list = new VirtualizedEntryList(_store);
        int resets = 0, others = 0;
        list.CollectionChanged += (_, e) =>
        {
            if (e.Action == NotifyCollectionChangedAction.Reset) resets++;
            else others++;
        };

        list.SetResult(AllEntries());

        Assert.Equal(1, resets);
        Assert.Equal(0, others);
    }

    [Fact]
    public void SetResultNotifiesCountAndIndexer()
    {
        var list = new VirtualizedEntryList(_store);
        var props = new List<string?>();
        list.PropertyChanged += (_, e) => props.Add(e.PropertyName);

        list.SetResult(AllEntries());

        Assert.Contains(nameof(VirtualizedEntryList.Count), props);
        Assert.Contains("Item[]", props);
    }

    [Fact]
    public void SecondSetResultInvalidatesStaleCache()
    {
        var list = NewList();
        var before = list[0];
        Assert.Equal("entry 0", before.Message);

        // Narrow to entries 5000+ so index 0 must now resolve to a different row
        var spec = new FilterSpec();
        spec.TimeRanges.Add(new TimeRange(
            new DateTime(2026, 7, 30, 0, 0, 0, DateTimeKind.Utc).AddSeconds(5000).Ticks,
            new DateTime(2026, 7, 30, 0, 0, 0, DateTimeKind.Utc).AddSeconds(9999).Ticks));
        list.SetResult(FilterEngine.Apply(_store, spec));

        Assert.Equal("entry 5000", list[0].Message);
        Assert.NotSame(before, list[0]);
    }

    /// <summary>
    /// The ListView keeps its selection only while the selected row is still the very same
    /// object, which is the whole point of feeding an unchanged result this way.
    /// </summary>
    [Fact]
    public void SetEquivalentResultKeepsRowInstances()
    {
        var list   = NewList();
        var before = list[42];

        list.SetEquivalentResult(AllEntries());

        Assert.Same(before, list[42]);
    }

    [Fact]
    public void SetEquivalentResultNotifiesLikeSetResult()
    {
        var list = NewList();
        int resets = 0, others = 0;
        var props  = new List<string?>();
        list.CollectionChanged += (_, e) =>
        {
            if (e.Action == NotifyCollectionChangedAction.Reset) resets++;
            else others++;
        };
        list.PropertyChanged += (_, e) => props.Add(e.PropertyName);

        list.SetEquivalentResult(AllEntries());

        Assert.Equal(1, resets);
        Assert.Equal(0, others);
        Assert.Contains(nameof(VirtualizedEntryList.Count), props);
        Assert.Contains("Item[]", props);
    }

    [Fact]
    public void IndexOfFindsCachedItem()
    {
        var list = NewList();
        var item = list[77];
        Assert.Equal(77, list.IndexOf(item));

        // Deliberately exercising the Contains implementation, not enumeration
        bool contains = list.Contains(item);
        Assert.True(contains);
    }

    [Fact]
    public void IndexOfReturnsMinusOneForUncachedItem()
    {
        var list = NewList();
        var stranger = new LogEntry { Message = "not from this list" };
        Assert.Equal(-1, list.IndexOf(stranger));

        bool contains = list.Contains(stranger);
        Assert.False(contains);
    }

    [Fact]
    public void IndexOfHandlesNull() => Assert.Equal(-1, NewList().IndexOf(null!));

    [Fact]
    public void CacheEvictionDoesNotCorruptLaterReads()
    {
        var list = NewList();
        // Walk far past the 4096-entry cache, then re-check scattered positions
        for (int i = 0; i < 10_000; i++) _ = list[i];

        Assert.Equal("entry 0",    list[0].Message);
        Assert.Equal("entry 5000", list[5000].Message);
        Assert.Equal("entry 9999", list[9999].Message);
    }

    [Fact]
    public void OutOfRangeIndexThrows()
    {
        var list = NewList();
        Assert.Throws<ArgumentOutOfRangeException>(() => list[-1]);
        Assert.Throws<ArgumentOutOfRangeException>(() => list[10_000]);
    }

    [Fact]
    public void OrderIndexAtExposesTheUnderlyingRow()
    {
        var list = NewList();
        Assert.Equal(0,   list.OrderIndexAt(0));
        Assert.Equal(123, list.OrderIndexAt(123));
        Assert.Throws<ArgumentOutOfRangeException>(() => list.OrderIndexAt(10_000));
    }

    [Fact]
    public void EnumerationYieldsEveryEntryInOrder()
    {
        var list = NewList();
        int i = 0;
        foreach (var e in list)
        {
            Assert.Equal($"entry {i}", e.Message);
            i++;
            if (i >= 100) break;
        }
        Assert.Equal(100, i);
    }

    [Fact]
    public void MutatorsThrowNotSupported()
    {
        var list = NewList();
        var entry = list[0];

        Assert.Throws<NotSupportedException>(() => list.Add(entry));
        Assert.Throws<NotSupportedException>(() => list.Insert(0, entry));
        Assert.Throws<NotSupportedException>(() => list.Remove(entry));
        Assert.Throws<NotSupportedException>(() => list.RemoveAt(0));
        Assert.Throws<NotSupportedException>(() => list[0] = entry);
        Assert.Throws<NotSupportedException>(() => ((IList)list).Add(entry));
    }

    [Fact]
    public void ReportsItselfAsReadOnlyAndFixedSize()
    {
        var list = NewList();
        Assert.True(list.IsReadOnly);
        Assert.True(((IList)list).IsFixedSize);
    }

    [Fact]
    public void NonGenericIListIndexerWorks()
    {
        var list = (IList)NewList();
        Assert.Equal("entry 5", ((LogEntry)list[5]!).Message);
        Assert.Equal(5, list.IndexOf(list[5]));
    }

    [Fact]
    public void ClearEmptiesTheList()
    {
        var list = NewList();
        list.Clear();
        Assert.Empty(list);
    }

    [Fact]
    public void EmptyResultIsSafe()
    {
        var list = new VirtualizedEntryList(_store);
        list.SetResult(FilterResult.Empty);
        Assert.Empty(list);
    }
}
