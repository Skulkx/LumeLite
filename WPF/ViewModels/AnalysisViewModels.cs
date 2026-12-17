using System;
using System.Collections.ObjectModel;
using System.Collections.Generic;
using LumeLite.Core.Models;

namespace LumeLite.WPF.ViewModels;

public enum AnalysisSeverityFilter
{
    All,
    Critical,
    Warning,
}

/// <summary>One analysis finding with the display context resolved from its related entry.</summary>
public sealed class AnalysisFindingViewModel
{
    public AnalysisFindingViewModel(AnalysisResult result, string sourceName, DateTime? timestamp)
    {
        Result = result;
        SourceName = sourceName;
        Timestamp = timestamp;
    }

    public AnalysisResult Result { get; }
    public string Title => Result.Title;
    public string Description => Result.Description;
    public string? SuggestedFix => Result.SuggestedFix;
    public LogLevel Severity => Result.Severity;
    public string SourceName { get; }
    public DateTime? Timestamp { get; }
    public string TimestampText => Timestamp?.ToString("HH:mm:ss.fff") ?? "—";
    public bool HasRelatedEntries => Result.RelatedEntryIds.Count > 0;
}

/// <summary>Findings belonging to one source; "General" covers findings without related rows.</summary>
public sealed class AnalysisGroupViewModel
{
    public AnalysisGroupViewModel(string sourceName, IEnumerable<AnalysisFindingViewModel> findings)
    {
        SourceName = sourceName;
        Findings = new ObservableCollection<AnalysisFindingViewModel>(findings);
    }

    public string SourceName { get; }
    public ObservableCollection<AnalysisFindingViewModel> Findings { get; }
}
