using LumeLite.Core.Models;

namespace LumeLite.Core.Analyzers;

/// <summary>
/// Gemeinsamer Befund-Bau für Analyzer, damit Plugin-Analyzer Titel, Beschreibung und
/// Verknüpfung nicht jeweils neu buchstabieren.
/// </summary>
public static class AnalyzerFinding
{
    /// <summary>Befund aus einem gezählten Signal mit Anzahl im Titel und erstem Auftreten.</summary>
    public static AnalysisResult FromCounter(string analyzerName, string title, string description,
                                             string? fix, LogLevel severity, SignalCounter counter)
        => Create(analyzerName,
                  $"{title} ({counter.Count}x)",
                  $"{description} First seen {counter.FirstOccurrenceText}.",
                  fix, severity, counter.Ids);

    /// <summary>Befund mit frei formulierter Beschreibung und Verknüpfung.</summary>
    public static AnalysisResult Create(string analyzerName, string title, string description,
                                        string? fix, LogLevel severity,
                                        IEnumerable<long>? relatedIds = null) => new()
    {
        AnalyzerName    = analyzerName,
        Title           = title,
        Description     = description,
        SuggestedFix    = fix,
        Severity        = severity,
        RelatedEntryIds = relatedIds?.ToList() ?? [],
    };
}
