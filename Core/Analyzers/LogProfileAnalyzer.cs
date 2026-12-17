using System.Text;
using LumeLite.Core.Interfaces;
using LumeLite.Core.Models;
using LumeLite.Core.Storage;

namespace LumeLite.Core.Analyzers;

/// <summary>
/// Das Profil eines Logs, unabhängig vom Format: wer schreibt am meisten, wo bricht die
/// Zeitachse. Läuft für jede geladene Quelle, nicht nur für Logcat — deshalb erbt er bewusst
/// nicht von <see cref="AndroidAnalyzerBase"/>.
/// </summary>
public sealed class LogProfileAnalyzer : IRecordAnalyzer
{
    /// <summary>Ab diesem Vielfachen des Medianabstands gilt eine Pause als Lücke.</summary>
    private const int GapFactor = 20;

    /// <summary>Stichprobe für den Medianabstand — alle 2,2 Mio. zu sortieren wäre Verschwendung.</summary>
    private const int IntervalSample = 4096;

    /// <summary>
    /// Ab diesem Rückschritt gilt die Uhr als gesprungen.
    /// <para>
    /// <c>logcat -b all</c> hängt mehrere Ringpuffer aneinander, und innerhalb derselben Sekunde
    /// kommen deren Zeilen leicht unsortiert an. Am Referenzdump sind <b>alle</b> 183
    /// Rückschritte kleiner als eine Sekunde — normale Verschränkung, kein Uhrensprung. Ein echter
    /// Sprung (ungestellte RTC, Zeitkorrektur) liegt bei Minuten bis Monaten. Zwei Sekunden
    /// liegen bequem über dem Rauschen und weit unter jedem echten Fall.
    /// </para>
    /// </summary>
    private static readonly long BackwardsThresholdTicks = TimeSpan.TicksPerSecond * 2;

    private static readonly AsciiPattern BufferMarker =
        new(Encoding.UTF8.GetBytes("--------- beginning of "));

    public string Name => "Log-Profil";

    private int _total;

    private readonly Dictionary<int, int[]> _tagCounts = new();
    private readonly Dictionary<int, int[]> _pidCounts = new();

    private readonly SignalCounter _bufferRestarts = new("Puffer-Neustarts");

    // Rueckwaertsspruenge werden NICHT im Scan gezaehlt, sondern in Finish() ueber die Records
    // in Dateireihenfolge. Grund siehe CountBackwardsJumps.
    private int _backwardsJumps;
    private int _firstBackwardsLine;

    private long _prevTicks = long.MinValue;
    private readonly List<long> _deltas = new();
    private long _largestGap;
    private DateTime? _largestGapAt;

    private Func<int, LogFileSlice?>? _sliceLookup;

    public void OnRecord(in LogRecord rec, ReadOnlySpan<byte> raw, ReadOnlySpan<byte> message,
                         LogScanContext ctx, int orderIndex)
    {
        _total++;
        var slice = ctx.SliceAt(orderIndex);

        // Finish() hat keinen LogScanContext mehr, braucht die Slices aber, um Kategorie-Ids
        // zu Namen aufzuloesen. Einmal hier festhalten statt den Kontext als Feld zu halten.
        _sliceLookup ??= ctx.Store.GetSlice;

        Bump(_tagCounts, slice, rec.CategoryId);
        Bump(_pidCounts, slice, rec.SourceId);

        if (BufferMarker.IndexIn(raw) == 0)
            _bufferRestarts.Record(in rec, ctx.RowRefAt(orderIndex));

        if (!rec.HasTimestamp) return;

        if (_prevTicks != long.MinValue)
        {
            long delta = rec.TimestampUtcTicks - _prevTicks;
            if (_deltas.Count < IntervalSample) _deltas.Add(delta);
            if (delta > _largestGap)
            {
                _largestGap   = delta;
                _largestGapAt = new DateTime(_prevTicks, DateTimeKind.Utc).ToLocalTime();
            }
        }
        _prevTicks = rec.TimestampUtcTicks;
    }

    private static void Bump(Dictionary<int, int[]> counts, LogFileSlice slice, int id)
    {
        if (!counts.TryGetValue(slice.SliceIndex, out var arr))
            counts[slice.SliceIndex] = arr = new int[slice.Strings.Count];
        if ((uint)id < (uint)arr.Length) arr[id]++;
    }

    /// <summary>
    /// Zählt die Stellen, an denen die Uhr <b>in Dateireihenfolge</b> zurückspringt.
    /// <para>
    /// Das geht nur hier und nicht im Scan: <see cref="LogScanContext.Run"/> läuft in globaler
    /// <b>Zeit</b>ordnung, und <see cref="LogStore.RebuildOrder"/> hat nicht aufsteigende Slices
    /// bereits sortiert. Im Scan sind die Zeitstempel also immer monoton, und die Zeilennummern
    /// springen bei einer unsortierten Datei bei fast jedem Eintrag — am Referenzdump ergäbe das
    /// 72.861 „Rückwärtssprünge" statt der wenigen echten Bruchstellen.
    /// </para>
    /// </summary>
    private void CountBackwardsJumps()
    {
        if (_sliceLookup is null) return;

        foreach (int sliceIndex in _tagCounts.Keys)
        {
            var slice = _sliceLookup(sliceIndex);
            if (slice is null) continue;

            long previous = long.MinValue;
            for (int row = 0; row < slice.Count; row++)
            {
                long ticks = slice[row].TimestampUtcTicks;
                if (ticks == LogRecord.NoTimestamp) continue;

                if (previous != long.MinValue && previous - ticks > BackwardsThresholdTicks)
                {
                    if (_backwardsJumps == 0) _firstBackwardsLine = slice[row].LineNumber;
                    _backwardsJumps++;
                }
                previous = ticks;
            }
        }
    }

    public IEnumerable<AnalysisResult> Finish()
    {
        if (_total == 0) yield break;

        CountBackwardsJumps();

        // Die Ids werden erst hier zu Strings — im Scan bleibt alles int.
        if (TopNames(_tagCounts) is { Length: > 0 } tags)
            yield return new AnalysisResult
            {
                AnalyzerName = Name,
                Title        = "Haeufigste Tags",
                Description  = string.Join(" · ", tags),
                Severity     = LogLevel.Info,
            };

        if (TopNames(_pidCounts) is { Length: > 0 } pids)
            yield return new AnalysisResult
            {
                AnalyzerName = Name,
                Title        = "Haeufigste PIDs",
                Description  = string.Join(" · ", pids),
                Severity     = LogLevel.Info,
            };

        if (_bufferRestarts.Any)
            yield return new AnalysisResult
            {
                AnalyzerName = Name,
                Title        = $"Puffer-Neustarts ({_bufferRestarts.Count}x)",
                Description  = "Der Dump haengt mehrere Ringpuffer hintereinander; jeder bringt " +
                               $"seine eigene Zeitachse mit. Erstmals {_bufferRestarts.FirstOccurrenceText}.",
                SuggestedFix = "Zeitlich benachbarte Zeilen aus verschiedenen Puffern gehoeren " +
                               "nicht zwingend zum selben Vorgang.",
                Severity     = LogLevel.Info,
                RelatedEntryIds = _bufferRestarts.Ids.ToList(),
            };

        if (_backwardsJumps > 0)
            yield return new AnalysisResult
            {
                AnalyzerName = Name,
                Title        = $"Uhr springt rueckwaerts ({_backwardsJumps}x)",
                Description  = "Spaetere Zeilen der Datei tragen fruehere Zeitstempel — typisch, " +
                               "wenn die Geraeteuhr beim Start noch nicht gestellt war oder mehrere " +
                               "Puffer aneinanderhaengen. Die Anzeige ist nach Zeit sortiert, die " +
                               $"Datei nicht. Erstmals in Zeile {_firstBackwardsLine}.",
                SuggestedFix = "Vor dieser Stelle liegende Zeitstempel mit Vorsicht lesen.",
                Severity     = LogLevel.Warning,
            };

        long median = MedianDelta();
        if (median > 0 && _largestGap > median * GapFactor && _largestGapAt is { } gapAt)
            yield return new AnalysisResult
            {
                AnalyzerName = Name,
                Title        = "Zeitluecke im Log",
                Description  = $"Groesste Pause {TimeSpan.FromTicks(_largestGap).TotalSeconds:N1} s " +
                               $"ab {gapAt:HH:mm:ss}, bei einem typischen Abstand von " +
                               $"{TimeSpan.FromTicks(median).TotalMilliseconds:N0} ms.",
                SuggestedFix = "Pruefen, ob das Geraet geschlafen hat oder die Aufzeichnung unterbrochen war.",
                Severity     = LogLevel.Info,
            };
    }

    /// <summary>
    /// Median statt Mittelwert, aus demselben Grund wie in
    /// <see cref="Metrics.MetricSeries.EstimatedIntervalTicks"/>: eine einzelne Pause von einer
    /// Stunde zieht einen Mittelwert so weit hoch, dass danach keine Luecke mehr auffaellt.
    /// </summary>
    private long MedianDelta()
    {
        if (_deltas.Count == 0) return 0;
        var copy = _deltas.ToArray();
        Array.Sort(copy);
        return copy[copy.Length / 2];
    }

    private string[] TopNames(Dictionary<int, int[]> counts)
    {
        var merged = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (sliceIndex, arr) in counts)
        {
            var slice = _sliceLookup?.Invoke(sliceIndex);
            if (slice is null) continue;

            for (int id = 0; id < arr.Length; id++)
            {
                if (arr[id] == 0) continue;
                string name = slice.Strings.GetString(id);
                if (string.IsNullOrWhiteSpace(name)) continue;
                merged[name] = merged.TryGetValue(name, out int c) ? c + arr[id] : arr[id];
            }
        }

        return merged
            .OrderByDescending(kv => kv.Value)
            .Take(5)
            .Select(kv => $"{kv.Key} {kv.Value:N0} ({(double)kv.Value / _total:P1})")
            .ToArray();
    }
}
