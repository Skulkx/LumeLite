using System.Text;
using LumeLite.Core.Storage;

namespace LumeLite.Core.Analyzers;

/// <summary>
/// Ein gezähltes Signal: die Byte-Muster, die es belegen, seine Trefferzahl, die erste
/// Fundstelle und bis zu 50 verlinkbare Einträge.
/// <para>
/// Gezählt wird ungedeckelt, verlinkt werden nur die ersten 50 — dieselbe Aufteilung wie in
/// <see cref="KnownErrorPatternAnalyzer"/>: eine Zahl im Titel, die bei 50 stehen bleibt, wäre
/// eine Falschaussage.
/// </para>
/// <para>
/// Ohne Literale trifft <see cref="TryHit"/> nie. Das ist Absicht: Signale, die allein über den
/// Tag erkannt werden (<c>tombstoned</c>), nutzen den Zähler nur zum Zählen.
/// </para>
/// </summary>
public sealed class SignalCounter
{
    private const int MaxRelatedIds = 50;

    private readonly AsciiPattern[] _needles;
    private readonly List<long> _ids = new();

    public SignalCounter(string title, params string[] literals)
    {
        Title    = title;
        _needles = literals.Select(l => new AsciiPattern(Encoding.UTF8.GetBytes(l))).ToArray();
    }

    public string Title { get; }
    public int    Count { get; private set; }

    public DateTime? FirstTimestamp  { get; private set; }
    public int       FirstLineNumber { get; private set; }

    public IReadOnlyList<long> Ids => _ids;

    public bool Any => Count > 0;

    /// <summary>Ob eines der Muster in der Zeile steht. Zählt noch nicht.</summary>
    public bool TryHit(ReadOnlySpan<byte> raw)
    {
        for (int i = 0; i < _needles.Length; i++)
            if (_needles[i].ContainsIn(raw)) return true;
        return false;
    }

    public void Record(in LogRecord rec, long id)
    {
        if (Count == 0)
        {
            FirstTimestamp = rec.HasTimestamp
                ? new DateTime(rec.TimestampUtcTicks, DateTimeKind.Utc).ToLocalTime()
                : null;
            FirstLineNumber = rec.LineNumber;
        }
        Count++;
        if (_ids.Count < MaxRelatedIds) _ids.Add(id);
    }

    /// <summary>„ab 19:48:31" oder „ab Zeile 4711" — für den Beschreibungstext.</summary>
    public string FirstOccurrenceText =>
        FirstTimestamp?.ToString("HH:mm:ss") is { } t ? $"ab {t}" : $"ab Zeile {FirstLineNumber}";
}
