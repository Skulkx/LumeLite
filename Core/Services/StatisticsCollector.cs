using System.Text.RegularExpressions;
using LumeLite.Core.Interfaces;
using LumeLite.Core.Models;
using LumeLite.Core.Storage;

namespace LumeLite.Core.Services;

/// <summary>
/// Sammelt sämtliche Statistikwerte in EINEM Scan. Ersetzt die sieben getrennten
/// <c>entries.Count(...)</c>-Durchläufe, die Sortierung und die zwei Gruppierungen der alten
/// <see cref="StatisticsService.Compute(IReadOnlyList{LogEntry}, IReadOnlyList{LogSource})"/>.
/// <para>
/// Reiht sich als <see cref="IRecordAnalyzer"/> in denselben Durchlauf ein wie die Analyzer;
/// <see cref="Finish"/> liefert deshalb nichts, das Ergebnis holt <see cref="Build"/>.
/// </para>
/// <para>
/// Drei Feinheiten sichern die Gleichheit mit der alten Implementierung: Gleichstände in den
/// „Top"-Listen gehen an die zuerst gesehene Gruppe (LINQs <c>OrderByDescending</c> ist stabil,
/// <c>GroupBy</c> liefert in Reihenfolge des ersten Auftretens), gruppiert und gemessen wird in
/// <b>Lokalzeit</b> — über eine Zeitumstellung hinweg ist die lokale Differenz nicht die
/// UTC-Differenz —, und Kategorien werden über <c>CategoryId</c> gezählt statt über Strings.
/// </para>
/// </summary>
public sealed class StatisticsCollector : IRecordAnalyzer
{
    private static readonly Regex NormalizeRegex = new(
        @"\b(\d+|[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}|[a-zA-Z]:\\[^\s]+|/[^\s]{4,})\b",
        RegexOptions.Compiled);

    private readonly IReadOnlyList<LogSource> _sources;

    private readonly int[] _levelCounts = new int[8];
    private int _total;
    private int _timedCount;

    private long _firstLocalTicks;
    private long _lastLocalTicks;
    private long _prevLocalTicks;
    private long _maxGapTicks;

    // Reihenfolge des ersten Auftretens ist Teil des Ergebnisses (Gleichstandsregel),
    // deshalb Liste plus Index statt der Enumerationsreihenfolge eines Dictionary.
    private readonly List<long> _minuteKeys   = new();
    private readonly List<int>  _minuteCounts = new();
    private readonly Dictionary<long, int> _minuteIndex = new();

    private readonly List<long> _hourKeys   = new();
    private readonly List<int>  _hourCounts = new();
    private readonly Dictionary<long, int> _hourIndex = new();

    // Je Slice: Trefferzahl und erster Ordnungsindex je interner Kategorie-Id.
    private readonly Dictionary<int, int[]> _catCounts = new();
    private readonly Dictionary<int, int[]> _catFirst  = new();

    private readonly Dictionary<int, int[]> _perSlice = new();   // [total, error, warning]

    private readonly List<string> _errorKeys   = new();
    private readonly List<int>    _errorCounts = new();
    private readonly List<int>    _errorFirst  = new();
    private readonly Dictionary<string, int> _errorIndex = new(StringComparer.Ordinal);

    public StatisticsCollector(IReadOnlyList<LogSource> sources) => _sources = sources;

    public string Name => "Statistics";

    public void OnRecord(in LogRecord rec, ReadOnlySpan<byte> raw, ReadOnlySpan<byte> message,
                         LogScanContext ctx, int orderIndex)
    {
        _total++;

        var level = (LogLevel)rec.Level;
        if ((uint)rec.Level < (uint)_levelCounts.Length) _levelCounts[rec.Level]++;

        var slice = ctx.SliceAt(orderIndex);

        if (!_perSlice.TryGetValue(slice.SliceIndex, out var counts))
            _perSlice[slice.SliceIndex] = counts = new int[3];
        counts[0]++;
        if (level.IsAtLeastError())         counts[1]++;
        else if (level == LogLevel.Warning) counts[2]++;

        // Kategorien: int-Schlüssel, kein String im Scan.
        if (!_catCounts.TryGetValue(slice.SliceIndex, out var cc))
        {
            int n = slice.Strings.Count;
            _catCounts[slice.SliceIndex] = cc = new int[n];
            var newFirst = new int[n];
            Array.Fill(newFirst, -1);
            _catFirst[slice.SliceIndex] = newFirst;
        }
        if ((uint)rec.CategoryId < (uint)cc.Length)
        {
            cc[rec.CategoryId]++;
            var cf = _catFirst[slice.SliceIndex];
            if (cf[rec.CategoryId] < 0) cf[rec.CategoryId] = orderIndex;
        }

        if (rec.HasTimestamp)
        {
            // Lokalzeit, weil die alte Implementierung ueber e.Timestamp gruppiert hat und das
            // ueber eine Zeitumstellung hinweg nicht dieselbe Differenz ist wie UTC.
            long lt = new DateTime(rec.TimestampUtcTicks, DateTimeKind.Utc).ToLocalTime().Ticks;

            if (_timedCount == 0) _firstLocalTicks = lt;
            else
            {
                long gap = lt - _prevLocalTicks;
                if (gap > _maxGapTicks) _maxGapTicks = gap;
            }
            _lastLocalTicks = lt;
            _prevLocalTicks = lt;
            _timedCount++;

            Bump(_minuteIndex, _minuteKeys, _minuteCounts, lt - lt % TimeSpan.TicksPerMinute);
            Bump(_hourIndex,   _hourKeys,   _hourCounts,   lt - lt % TimeSpan.TicksPerHour);
        }

        if (level.IsAtLeastError())
        {
            string key = NormalizeRegex.Replace(ctx.MessageString(orderIndex), "<N>")
                                       .Trim().ToLowerInvariant();
            if (_errorIndex.TryGetValue(key, out int at)) _errorCounts[at]++;
            else
            {
                _errorIndex[key] = _errorKeys.Count;
                _errorKeys.Add(key);
                _errorCounts.Add(1);
                _errorFirst.Add(orderIndex);
            }
        }
    }

    private static void Bump(Dictionary<long, int> index, List<long> keys, List<int> counts, long key)
    {
        if (index.TryGetValue(key, out int at)) counts[at]++;
        else { index[key] = keys.Count; keys.Add(key); counts.Add(1); }
    }

    /// <summary>Der Collector meldet keine Befunde; das Ergebnis holt <see cref="Build"/>.</summary>
    public IEnumerable<AnalysisResult> Finish() => [];

    public LogStatistics Build(LogScanContext ctx)
    {
        if (_total == 0) return new LogStatistics();

        var stats = new LogStatistics
        {
            TotalEntries  = _total,
            CriticalCount = _levelCounts[(int)LogLevel.Critical],
            ErrorCount    = _levelCounts[(int)LogLevel.Error],
            WarningCount  = _levelCounts[(int)LogLevel.Warning],
            InfoCount     = _levelCounts[(int)LogLevel.Info],
            DebugCount    = _levelCounts[(int)LogLevel.Debug],
            TraceCount    = _levelCounts[(int)LogLevel.Trace],
            UnknownCount  = _levelCounts[(int)LogLevel.Unknown],
            EntriesWithTimestamp = _timedCount,
        };

        if (_timedCount >= 2)
        {
            stats.FirstEntry = new DateTime(_firstLocalTicks);
            stats.LastEntry  = new DateTime(_lastLocalTicks);

            double durationHours = stats.LogDuration!.Value.TotalHours;
            if (durationHours > 0)
            {
                stats.EntriesPerHour   = _total / durationHours;
                stats.ErrorsPerHour    = (stats.ErrorCount + stats.CriticalCount) / durationHours;
                stats.EntriesPerMinute = _total / (durationHours * 60);
            }

            int m = ArgMax(_minuteCounts);
            if (m >= 0)
            {
                stats.BusiestMinuteStart = new DateTime(_minuteKeys[m]);
                stats.BusiestMinuteCount = _minuteCounts[m];
            }

            int h = ArgMax(_hourCounts);
            if (h >= 0)
            {
                stats.BusiestHourStart = new DateTime(_hourKeys[h]);
                stats.BusiestHourCount = _hourCounts[h];
            }

            stats.LongestSilence = _maxGapTicks > 0 ? TimeSpan.FromTicks(_maxGapTicks) : null;
        }
        else if (_timedCount == 1)
        {
            stats.FirstEntry = stats.LastEntry = new DateTime(_firstLocalTicks);
        }

        stats.PerSourceStats = BuildSourceStats(ctx);
        stats.TopCategories  = BuildTopCategories(ctx);
        stats.TopErrors      = BuildTopErrors(ctx);
        return stats;
    }

    /// <summary>Erster Index mit dem größten Wert — Gleichstand geht an das frühere Auftreten.</summary>
    private static int ArgMax(List<int> counts)
    {
        int best = -1, bestValue = 0;
        for (int i = 0; i < counts.Count; i++)
            if (counts[i] > bestValue) { best = i; bestValue = counts[i]; }
        return best;
    }

    private List<SourceStat> BuildSourceStats(LogScanContext ctx)
    {
        var bySlicePath = new Dictionary<string, int[]>(StringComparer.Ordinal);
        foreach (var slice in ctx.Store.Slices)
            if (_perSlice.TryGetValue(slice.SliceIndex, out var c))
                bySlicePath[slice.FilePath] = c;

        return _sources.Select(src =>
        {
            bySlicePath.TryGetValue(src.FilePath, out var c);
            c ??= new int[3];
            return new SourceStat
            {
                FileName     = Path.GetFileName(src.FilePath),
                ColorHex     = src.ColorHex,
                TotalEntries = c[0],
                ErrorCount   = c[1],
                WarningCount = c[2],
                ParserName   = src.ParserName,
            };
        }).ToList();
    }

    private List<CategoryStat> BuildTopCategories(LogScanContext ctx)
    {
        // Erst je Slice die Ids aufloesen, dann ueber Slices hinweg nach Namen zusammenfassen.
        var merged = new Dictionary<string, (int Count, int First)>(StringComparer.Ordinal);

        foreach (var (sliceIndex, counts) in _catCounts)
        {
            var slice = ctx.Store.GetSlice(sliceIndex);
            if (slice is null) continue;
            var first = _catFirst[sliceIndex];

            for (int id = 0; id < counts.Length; id++)
            {
                if (counts[id] == 0) continue;
                string name = slice.Strings.GetString(id);
                if (string.IsNullOrWhiteSpace(name)) continue;

                if (merged.TryGetValue(name, out var cur))
                    merged[name] = (cur.Count + counts[id], Math.Min(cur.First, first[id]));
                else
                    merged[name] = (counts[id], first[id]);
            }
        }

        return merged
            .OrderBy(kv => kv.Value.First)              // Reihenfolge des ersten Auftretens…
            .OrderByDescending(kv => kv.Value.Count)    // …und stabil danach nach Häufigkeit
            .Take(8)
            .Select(kv => new CategoryStat
            {
                Name  = kv.Key,
                Count = kv.Value.Count,
                Ratio = (double)kv.Value.Count / _total,
            })
            .ToList();
    }

    private List<MessageStat> BuildTopErrors(LogScanContext ctx)
    {
        return Enumerable.Range(0, _errorKeys.Count)
            .OrderByDescending(i => _errorCounts[i])   // stabil: Gleichstand nach Ersteintritt
            .Take(5)
            .Select(i =>
            {
                var sample = ctx.Materialize(_errorFirst[i]);
                return new MessageStat
                {
                    Message = sample.Message.Length > 90 ? sample.Message[..90] + "…" : sample.Message,
                    Count   = _errorCounts[i],
                    Level   = sample.Level,
                };
            })
            .ToList();
    }
}
