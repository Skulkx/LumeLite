using LumeLite.Core.Interfaces;
using LumeLite.Core.Models;
using LumeLite.Core.Storage;

namespace LumeLite.Core.Analyzers;

/// <summary>
/// Gemeinsame Basis der formatgebundenen Android-Analyzer.
/// <para>
/// <b>Warum je Record gefiltert wird und nicht einmal global:</b> Spec Abschnitt 6 lässt die
/// Pakete sich abmelden, wenn kein Slice „Android Logcat" trägt. Bei gemischten Sitzungen — ein
/// Logcat neben einem CMTrace-Log — wäre ein globales Gate zu grob: die Analyzer liefen dann
/// auch über die CMTrace-Zeilen und träfen dort auf Wörter, die im Android-Kontext etwas anderes
/// heissen. Der Slice-Vergleich kostet einen Referenzvergleich je Record, weil die globale
/// Ordnung in Läufen desselben Slice kommt.
/// </para>
/// </summary>
public abstract class AndroidAnalyzerBase : IRecordAnalyzer
{
    public const string LogcatParserName = "Android Logcat";

    private LogFileSlice? _lastSlice;
    private bool          _lastVerdict;

    // Je Slice die Kategorie-Id eines gesuchten Tags. Aufgeloest wird beim ersten Bedarf, nicht
    // je Record — der Interner waechst nach dem Laden nicht mehr, die Id bleibt gueltig.
    private readonly Dictionary<int, Dictionary<string, int>> _tagIdsBySlice = new();

    public abstract string Name { get; }

    public abstract void OnRecord(in LogRecord rec, ReadOnlySpan<byte> raw,
                                  ReadOnlySpan<byte> message, LogScanContext ctx, int orderIndex);

    public abstract IEnumerable<AnalysisResult> Finish();

    /// <summary>Ob dieser Eintrag aus einer Logcat-Quelle stammt.</summary>
    protected bool IsAndroid(LogScanContext ctx, int orderIndex)
    {
        var slice = ctx.SliceAt(orderIndex);
        if (!ReferenceEquals(slice, _lastSlice))
        {
            _lastSlice   = slice;
            _lastVerdict = string.Equals(slice.ParserName, LogcatParserName, StringComparison.Ordinal);
        }
        return _lastVerdict;
    }

    /// <summary>
    /// Ob der Tag des Eintrags <b>exakt</b> <paramref name="tag"/> ist — ohne je Record einen
    /// String zu erzeugen. Exakt ist hier wesentlich: „PackageWatchdog" enthält „Watchdog" und
    /// hat mit dem system_server-Watchdog nichts zu tun.
    /// </summary>
    protected bool TagIs(LogScanContext ctx, int orderIndex, in LogRecord rec, string tag)
    {
        var slice = ctx.SliceAt(orderIndex);
        if (!_tagIdsBySlice.TryGetValue(slice.SliceIndex, out var byName))
            _tagIdsBySlice[slice.SliceIndex] = byName = new Dictionary<string, int>(StringComparer.Ordinal);

        if (!byName.TryGetValue(tag, out int id))
        {
            id = -1;
            for (int i = 0; i < slice.Strings.Count; i++)
                if (string.Equals(slice.Strings.GetString(i), tag, StringComparison.Ordinal)) { id = i; break; }
            byName[tag] = id;
        }

        return id >= 0 && rec.CategoryId == id;
    }

    /// <summary>
    /// Wie <see cref="TagIs"/>, aber für Tag-Familien (<c>bt_stack</c>, <c>bt_btm</c>, …).
    /// Aufgelöst wird einmal je Slice und Präfix in eine Id-Menge.
    /// <para>
    /// Das Präfix muss so gewählt sein, dass es die Familie eindeutig trifft: <c>bt_</c> statt
    /// <c>bt</c>, sonst zählen <c>btime</c> und <c>BtrfsWorker</c> mit.
    /// </para>
    /// </summary>
    protected bool TagStartsWith(LogScanContext ctx, int orderIndex, in LogRecord rec, string prefix)
    {
        var slice = ctx.SliceAt(orderIndex);
        if (!_prefixIdsBySlice.TryGetValue(slice.SliceIndex, out var byPrefix))
            _prefixIdsBySlice[slice.SliceIndex] = byPrefix = new Dictionary<string, HashSet<int>>(StringComparer.Ordinal);

        if (!byPrefix.TryGetValue(prefix, out var ids))
        {
            ids = new HashSet<int>();
            for (int i = 0; i < slice.Strings.Count; i++)
                if (slice.Strings.GetString(i).StartsWith(prefix, StringComparison.Ordinal)) ids.Add(i);
            byPrefix[prefix] = ids;
        }

        return ids.Contains(rec.CategoryId);
    }

    private readonly Dictionary<int, Dictionary<string, HashSet<int>>> _prefixIdsBySlice = new();

    /// <summary>Der immer gleiche Befund-Bau, damit ihn fünf Analyzer nicht fünfmal buchstabieren.</summary>
    protected AnalysisResult Finding(string title, string description, string fix,
                                     LogLevel severity, SignalCounter counter) => new()
    {
        AnalyzerName    = Name,
        Title           = $"{title} ({counter.Count}x)",
        Description     = $"{description} First seen {counter.FirstOccurrenceText}.",
        SuggestedFix    = fix,
        Severity        = severity,
        RelatedEntryIds = counter.Ids.ToList(),
    };
}
