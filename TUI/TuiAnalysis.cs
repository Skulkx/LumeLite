using LumeLite.Core.Models;

namespace LumeLite.TUI;

/// <summary>Severity filter of the TUI analysis pane, mirroring the WPF analysis filter.</summary>
public enum TuiAnalysisSeverityFilter
{
    All,
    Critical,
    Warning,
}

/// <summary>One analyser finding with the source and timestamp resolved from its related entries.</summary>
public sealed record TuiAnalysisFinding(AnalysisResult Result, string SourceName, DateTime? Timestamp);
