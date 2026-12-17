namespace LumeLite.Core.Models;

public class LogSource
{
    public string FilePath { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string ColorHex { get; set; } = "#4FC3F7";
    public string ParserName { get; set; } = string.Empty;
    public bool IsLiveMode { get; set; }
    public bool IsActive { get; set; } = true;
    public long LastFileSize { get; set; }
    public int EntryCount { get; set; }
}

public class AnalysisResult
{
    public string AnalyzerName { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string? SuggestedFix { get; set; }
    public LogLevel Severity { get; set; }
    public List<long> RelatedEntryIds { get; set; } = new();
    public DateTime DetectedAt { get; set; } = DateTime.Now;
}

public class Bookmark
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public long EntryId { get; set; }
    public string Note { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public string SourceFile { get; set; } = string.Empty;
    public DateTime? EntryTimestamp { get; set; }
    public string EntryMessage { get; set; } = string.Empty;
}

public class LogTrigger
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = string.Empty;
    public bool IsEnabled { get; set; } = true;
    public TriggerMatchMode MatchMode { get; set; } = TriggerMatchMode.Contains;
    public string Pattern { get; set; } = string.Empty;
    public LogLevel? MinLevel { get; set; }
    public string ProgramPath { get; set; } = string.Empty;
    public string Arguments { get; set; } = string.Empty;
    public bool ShowNotification { get; set; } = true;
    public int CooldownSeconds { get; set; } = 30;
    public DateTime? LastFired { get; set; }
}

public enum TriggerMatchMode { Contains, Regex, Exact }

/// <summary>
/// One bar of the timeline. <see cref="StartTime"/>/<see cref="EndTime"/> are local time —
/// they exist to be labelled and hit-tested; the filter itself works in UTC ticks.
/// </summary>
public class TimelineSegment
{
    public int Index { get; set; }
    public DateTime StartTime { get; set; }
    public DateTime EndTime { get; set; }
    public int Count { get; set; }
    public int ErrorCount { get; set; }
    public int WarningCount { get; set; }
    public double HeightRatio { get; set; }

    /// <summary>Share of this bucket contributed by the focused source; zero without focus.</summary>
    public int FocusCount { get; set; }
    public int FocusErrorCount { get; set; }
    public int FocusWarningCount { get; set; }

    /// <summary>Scaled against the same maximum as <see cref="HeightRatio"/>, so both bars line up.</summary>
    public double FocusHeightRatio { get; set; }

    /// <summary>
    /// Anteil dieses Buckets, den die Zeitauswahl ausschließt; ohne Auswahl null. Er wird
    /// gedimmt auf den gewählten Anteil gestapelt, damit die Timeline außerhalb der Auswahl
    /// sichtbar bleibt statt leer zu laufen.
    /// </summary>
    public int OutsideCount { get; set; }
    public int OutsideErrorCount { get; set; }
    public int OutsideWarningCount { get; set; }

    /// <summary>Gegen dasselbe Maximum skaliert wie <see cref="HeightRatio"/>, damit sich beide stapeln lassen.</summary>
    public double OutsideHeightRatio { get; set; }
}
