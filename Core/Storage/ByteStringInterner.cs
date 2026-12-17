using System.Text;

namespace LumeLite.Core.Storage;

/// <summary>
/// Maps byte spans to small integer ids without allocating on lookup hits.
/// Log fields such as CMTrace's component/thread/file are highly repetitive —
/// a few hundred distinct values across millions of entries — so interning
/// replaces one string allocation per entry with an int.
/// Not thread-safe: each <see cref="LogFileSlice"/> owns one, and parallel
/// indexing workers each build a private instance that is merged afterwards.
/// </summary>
public sealed class ByteStringInterner
{
    private readonly Encoding _encoding;

    private byte[] _arena = new byte[8192];
    private int    _arenaUsed;

    private int[]     _offsets = new int[128];
    private int[]     _lengths = new int[128];
    private string?[] _decoded = new string?[128];
    private int       _count;

    // Open hashing: _buckets holds a 1-based entry index (0 = empty), _next chains collisions.
    private int[] _buckets = new int[256];
    private int[] _next    = new int[128];

    public ByteStringInterner(Encoding encoding)
    {
        _encoding = encoding;
        Intern(ReadOnlySpan<byte>.Empty);   // id 0 == empty string, so default(LogRecord) is coherent
    }

    public int Count => _count;

    public int Intern(ReadOnlySpan<byte> value)
    {
        uint hash = Fnv1a(value);
        int  slot = (int)(hash & (uint)(_buckets.Length - 1));

        for (int i = _buckets[slot] - 1; i >= 0; i = _next[i] - 1)
        {
            if (_lengths[i] == value.Length &&
                _arena.AsSpan(_offsets[i], _lengths[i]).SequenceEqual(value))
                return i;
        }

        if (_count == _offsets.Length) GrowEntries();
        if (_arenaUsed + value.Length > _arena.Length) GrowArena(value.Length);

        int id = _count++;
        value.CopyTo(_arena.AsSpan(_arenaUsed));
        _offsets[id] = _arenaUsed;
        _lengths[id] = value.Length;
        _arenaUsed  += value.Length;

        _next[id]      = _buckets[slot];
        _buckets[slot] = id + 1;

        // Must come after the insert: Rehash rebuilds the whole table from
        // _count entries, which already includes this one.
        if (_count > _buckets.Length * 3 / 4) Rehash();

        return id;
    }

    public string GetString(int id)
    {
        if ((uint)id >= (uint)_count) throw new ArgumentOutOfRangeException(nameof(id));
        return _decoded[id] ??= _encoding.GetString(_arena, _offsets[id], _lengths[id]);
    }

    /// <summary>Raw bytes behind an id, used to re-intern a worker's table into the slice's.</summary>
    public ReadOnlySpan<byte> GetBytes(int id)
    {
        if ((uint)id >= (uint)_count) throw new ArgumentOutOfRangeException(nameof(id));
        return _arena.AsSpan(_offsets[id], _lengths[id]);
    }

    /// <summary>
    /// Resolves every interned value containing <paramref name="needle"/>.
    /// Used once per filter run so the per-entry category test is an int comparison.
    /// </summary>
    public List<int> FindIdsContaining(string needle, StringComparison comparison)
    {
        var hits = new List<int>();
        for (int i = 0; i < _count; i++)
            if (GetString(i).Contains(needle, comparison))
                hits.Add(i);
        return hits;
    }

    private static uint Fnv1a(ReadOnlySpan<byte> data)
    {
        uint h = 2166136261u;
        foreach (byte b in data) { h ^= b; h *= 16777619u; }
        return h;
    }

    private void GrowEntries()
    {
        int n = _offsets.Length * 2;
        Array.Resize(ref _offsets, n);
        Array.Resize(ref _lengths, n);
        Array.Resize(ref _decoded, n);
        Array.Resize(ref _next,    n);
    }

    private void GrowArena(int needed)
    {
        int n = _arena.Length;
        while (n < _arenaUsed + needed) n *= 2;
        Array.Resize(ref _arena, n);
    }

    private void Rehash()
    {
        _buckets = new int[_buckets.Length * 2];
        for (int i = 0; i < _count; i++)
        {
            int slot = (int)(Fnv1a(_arena.AsSpan(_offsets[i], _lengths[i])) & (uint)(_buckets.Length - 1));
            _next[i]       = _buckets[slot];
            _buckets[slot] = i + 1;
        }
    }
}
