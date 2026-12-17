using LumeLite.Core.Models;
using LumeLite.Core.Storage;

namespace LumeLite.Core.Interfaces;

/// <summary>
/// Ein Analyzer, der auf <see cref="LogRecord"/>-Ebene arbeitet statt auf materialisierten
/// <see cref="LogEntry"/>-Objekten. Alle registrierten Analyzer teilen sich EINEN Scan über den
/// Store; das ersetzt „N Analyzer × volle Materialisierung".
/// <para>
/// Eine Instanz ist über genau einen Lauf zustandsbehaftet und darf nicht wiederverwendet
/// werden — deshalb kommen Analyzer als <c>Func&lt;IRecordAnalyzer&gt;</c>-Factories in die DI
/// und nicht als Singletons.
/// </para>
/// </summary>
public interface IRecordAnalyzer
{
    string Name { get; }

    /// <summary>
    /// Wird für jeden Eintrag in globaler Zeitordnung genau einmal gerufen.
    /// <paramref name="message"/> ist leer, wenn die Meldung im Overflow-Table liegt; dann
    /// hilft <see cref="LogScanContext.MessageString"/>.
    /// </summary>
    void OnRecord(in LogRecord rec, ReadOnlySpan<byte> raw, ReadOnlySpan<byte> message,
                  LogScanContext ctx, int orderIndex);

    /// <summary>Nach dem Scan: verdichtet den gesammelten Zustand zu Befunden.</summary>
    IEnumerable<AnalysisResult> Finish();
}
