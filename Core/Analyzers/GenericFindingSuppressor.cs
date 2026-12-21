using LumeLite.Core.Interfaces;
using LumeLite.Core.Models;

namespace LumeLite.Core.Analyzers;

/// <summary>
/// Entfernt generische Muster- und Wiederholungsbefunde, deren verknüpfte Einträge bereits
/// vollständig von einem fachspezifischen Analyzer abgedeckt sind. Befunde mit nicht
/// abgedeckten Einträgen bleiben unverändert bestehen; es wird kein Eintrag doppelt geglättet,
/// weil die Zuordnung nur über die von den Analyzern selbst verlinkten Einträge läuft.
/// </summary>
public static class GenericFindingSuppressor
{
    public static List<AnalysisResult> Filter(IReadOnlyList<IRecordAnalyzer> analyzers,
                                              List<AnalysisResult> results)
    {
        var specificNames = new HashSet<string>(StringComparer.Ordinal);
        var genericNames  = new HashSet<string>(StringComparer.Ordinal);

        foreach (IRecordAnalyzer analyzer in analyzers)
        {
            if (analyzer is ISpecificRecordAnalyzer) specificNames.Add(analyzer.Name);
            else if (analyzer is IGenericRecordAnalyzer) genericNames.Add(analyzer.Name);
        }

        if (specificNames.Count == 0 || genericNames.Count == 0) return results;

        var covered = new HashSet<long>();
        foreach (AnalysisResult result in results)
        {
            if (!specificNames.Contains(result.AnalyzerName)) continue;
            foreach (long id in result.RelatedEntryIds) covered.Add(id);
        }
        if (covered.Count == 0) return results;

        var kept = new List<AnalysisResult>(results.Count);
        foreach (AnalysisResult result in results)
        {
            if (genericNames.Contains(result.AnalyzerName)
                && result.RelatedEntryIds.Count > 0
                && result.RelatedEntryIds.TrueForAll(covered.Contains))
                continue;

            kept.Add(result);
        }
        return kept;
    }
}
