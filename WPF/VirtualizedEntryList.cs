using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using LumeLite.Core.Models;
using LumeLite.Core.Storage;

namespace LumeLite.WPF;

/// <summary>
/// Read-only list the ListView binds to. Backed by a filter result plus the store,
/// it materialises a <see cref="LogEntry"/> only when an index is actually asked for —
/// which, with virtualization on, means the few dozen rows on screen.
/// Replaces the CollectionViewSource whose Refresh() walked every entry on the UI thread.
/// </summary>
public sealed class VirtualizedEntryList : IList<LogEntry>, IList, INotifyCollectionChanged, INotifyPropertyChanged
{
    /// <summary>
    /// Materialised rows are cached so repeated index access during virtualization
    /// returns the same instance — WPF compares SelectedItem by reference.
    /// </summary>
    private const int CacheSize = 4096;

    private readonly LogStore   _store;
    private readonly LogEntry?[] _cache      = new LogEntry?[CacheSize];
    private readonly int[]       _cachedIndex = new int[CacheSize];

    private int[] _indices = [];
    private int   _count;

    public event NotifyCollectionChangedEventHandler? CollectionChanged;
    public event PropertyChangedEventHandler?          PropertyChanged;

    public VirtualizedEntryList(LogStore store)
    {
        _store = store;
        Array.Fill(_cachedIndex, -1);
    }

    /// <summary>Swaps in a new filter result and raises exactly one Reset.</summary>
    public void SetResult(FilterResult result)
    {
        _indices = result.Indices;
        _count   = result.Count;
        ClearCache();

        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Count)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
        CollectionChanged?.Invoke(this, new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }

    /// <summary>
    /// Swaps in a result that matched the same rows as the current one — a focus change,
    /// for instance, alters how rows look but not which ones pass. The cache is deliberately
    /// kept, as in <see cref="Refresh"/>, so row instances stay reference-identical and the
    /// ListView's selection survives the Reset.
    /// </summary>
    public void SetEquivalentResult(FilterResult result)
    {
        _indices = result.Indices;
        _count   = result.Count;

        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Count)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
        CollectionChanged?.Invoke(this, new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }

    public void Clear() => SetResult(FilterResult.Empty);

    /// <summary>
    /// Forces the visible rows to be re-rendered without recomputing the filter — used when
    /// highlight rules change, which alters how rows look but not which rows match. The cache
    /// is deliberately kept so row instances stay reference-identical and the selection survives.
    /// </summary>
    public void Refresh()
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
        CollectionChanged?.Invoke(this, new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }

    private void ClearCache()
    {
        Array.Clear(_cache);
        Array.Fill(_cachedIndex, -1);
    }

    public int Count => _count;

    public LogEntry this[int index]
    {
        get
        {
            if ((uint)index >= (uint)_count) throw new ArgumentOutOfRangeException(nameof(index));

            int slot = index & (CacheSize - 1);
            if (_cachedIndex[slot] == index && _cache[slot] is { } cached) return cached;

            var entry = _store.MaterializeAt(_indices[index]);
            _cache[slot]       = entry;
            _cachedIndex[slot] = index;
            return entry;
        }
        set => throw new NotSupportedException("VirtualizedEntryList ist schreibgeschützt.");
    }

    /// <summary>Order-index behind a row, for callers that need to reach the record itself.</summary>
    public int OrderIndexAt(int index)
    {
        if ((uint)index >= (uint)_count) throw new ArgumentOutOfRangeException(nameof(index));
        return _indices[index];
    }

    /// <summary>
    /// Row showing a given order-index, or -1 when the filter hides it.
    /// Indices are ascending, so this is a binary search.
    /// </summary>
    public int RowOfOrderIndex(int orderIndex)
    {
        int lo = 0, hi = _count - 1;
        while (lo <= hi)
        {
            int mid = lo + (hi - lo) / 2;
            int v   = _indices[mid];
            if      (v == orderIndex) return mid;
            else if (v <  orderIndex) lo = mid + 1;
            else                      hi = mid - 1;
        }
        return -1;
    }

    /// <summary>
    /// Only the cache is searched: WPF asks about items it just materialised, so the
    /// hit rate is effectively total, and a miss must not turn into a scan of millions.
    /// </summary>
    public int IndexOf(LogEntry item)
    {
        if (item is null) return -1;
        for (int slot = 0; slot < CacheSize; slot++)
            if (ReferenceEquals(_cache[slot], item)) return _cachedIndex[slot];
        return -1;
    }

    public bool Contains(LogEntry item) => IndexOf(item) >= 0;

    public IEnumerator<LogEntry> GetEnumerator()
    {
        for (int i = 0; i < _count; i++) yield return this[i];
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    public void CopyTo(LogEntry[] array, int arrayIndex)
    {
        for (int i = 0; i < _count; i++) array[arrayIndex + i] = this[i];
    }

    // ── read-only contract ────────────────────────────────────────────────

    public bool IsReadOnly  => true;
    public bool IsFixedSize => true;
    public bool IsSynchronized => false;
    public object SyncRoot => this;

    public void Add(LogEntry item)          => throw new NotSupportedException("VirtualizedEntryList ist schreibgeschützt.");
    public void Insert(int index, LogEntry item) => throw new NotSupportedException("VirtualizedEntryList ist schreibgeschützt.");
    public bool Remove(LogEntry item)       => throw new NotSupportedException("VirtualizedEntryList ist schreibgeschützt.");
    public void RemoveAt(int index)         => throw new NotSupportedException("VirtualizedEntryList ist schreibgeschützt.");

    int  IList.Add(object? value)           => throw new NotSupportedException("VirtualizedEntryList ist schreibgeschützt.");
    void IList.Insert(int index, object? value) => throw new NotSupportedException("VirtualizedEntryList ist schreibgeschützt.");
    void IList.Remove(object? value)        => throw new NotSupportedException("VirtualizedEntryList ist schreibgeschützt.");

    object? IList.this[int index]
    {
        get => this[index];
        set => throw new NotSupportedException("VirtualizedEntryList ist schreibgeschützt.");
    }

    bool IList.Contains(object? value) => value is LogEntry e && Contains(e);
    int  IList.IndexOf(object? value)  => value is LogEntry e ? IndexOf(e) : -1;

    void ICollection.CopyTo(Array array, int index)
    {
        for (int i = 0; i < _count; i++) array.SetValue(this[i], index + i);
    }
}
