using System.Text.RegularExpressions;
using LumeLite.Core.Storage;

namespace LumeLite.Core.Services;

/// <summary>
/// One hit. A struct rather than a class: a common term across millions of entries
/// used to allocate one 40-byte object per hit.
/// </summary>
public readonly record struct SearchMatch(int OrderIndex, int CharStart, ushort CharLength);

public class SearchService
{
    /// <summary>
    /// Above this, hits are still counted but no longer collected. A one-letter search
    /// over a multi-GB store would otherwise exhaust memory on the match list alone.
    /// </summary>
    public const int MaxCollectedMatches = 100_000;

    private List<SearchMatch> _matches = new();
    private int _cursor = -1;

    public IReadOnlyList<SearchMatch> Matches => _matches;

    /// <summary>Number of collected hits; see <see cref="TotalMatchCount"/> for the true total.</summary>
    public int MatchCount => _matches.Count;

    /// <summary>Total hits found, which can exceed <see cref="MaxCollectedMatches"/>.</summary>
    public int TotalMatchCount { get; private set; }

    public bool MatchesTruncated => TotalMatchCount > _matches.Count;

    public int CurrentIndex => _cursor;

    public event Action? MatchesChanged;

    /// <summary>Searches the current filter result on a background thread.</summary>
    public Task SearchAsync(LogStore store, IReadOnlyList<int> orderIndices, string pattern,
                            bool useRegex, CancellationToken ct = default)
        => Task.Run(() => Search(store, orderIndices, pattern, useRegex, ct), ct);

    public void Search(LogStore store, IReadOnlyList<int> orderIndices, string pattern,
                       bool useRegex, CancellationToken ct = default)
    {
        var found = new List<SearchMatch>();
        int total = 0;

        if (string.IsNullOrWhiteSpace(pattern))
        {
            Publish(found, 0);
            return;
        }

        Regex? rx = null;
        if (useRegex)
        {
            try { rx = new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.Compiled, RegexTimeout.Default); }
            catch (ArgumentException) { Publish(found, 0); return; }   // invalid pattern: no matches, no throw
        }

        for (int i = 0; i < orderIndices.Count; i++)
        {
            if ((i & 0xFFF) == 0) ct.ThrowIfCancellationRequested();

            int orderIndex = orderIndices[i];
            var text = store.MaterializeAt(orderIndex).Message;

            if (rx != null)
            {
                try
                {
                    foreach (Match m in rx.Matches(text))
                    {
                        total++;
                        if (found.Count < MaxCollectedMatches)
                            found.Add(new SearchMatch(orderIndex, m.Index, (ushort)Math.Min(m.Length, ushort.MaxValue)));
                    }
                }
                catch (RegexMatchTimeoutException)
                {
                    // Catastrophic backtracking: clear everything so a partial result is not
                    // mistaken for the whole search, then let the caller surface the error.
                    Publish(found, 0);
                    throw;
                }
            }
            else
            {
                int pos = 0;
                while ((pos = text.IndexOf(pattern, pos, StringComparison.OrdinalIgnoreCase)) >= 0)
                {
                    total++;
                    if (found.Count < MaxCollectedMatches)
                        found.Add(new SearchMatch(orderIndex, pos, (ushort)Math.Min(pattern.Length, ushort.MaxValue)));
                    pos += pattern.Length;
                }
            }
        }

        Publish(found, total);
    }

    private void Publish(List<SearchMatch> found, int total)
    {
        _matches        = found;
        TotalMatchCount = total;
        _cursor         = found.Count > 0 ? 0 : -1;
        MatchesChanged?.Invoke();
    }

    public SearchMatch? Next()
    {
        if (_matches.Count == 0) return null;
        _cursor = (_cursor + 1) % _matches.Count;
        return _matches[_cursor];
    }

    public SearchMatch? Previous()
    {
        if (_matches.Count == 0) return null;
        _cursor = (_cursor - 1 + _matches.Count) % _matches.Count;
        return _matches[_cursor];
    }

    public SearchMatch? Current => _cursor >= 0 && _cursor < _matches.Count ? _matches[_cursor] : null;

    public IEnumerable<(int start, int length)> GetMatchRanges(int orderIndex)
        => _matches.Where(m => m.OrderIndex == orderIndex).Select(m => (m.CharStart, (int)m.CharLength));

    public void Clear()
    {
        _matches.Clear();
        TotalMatchCount = 0;
        _cursor = -1;
        MatchesChanged?.Invoke();
    }
}
