using LumeLite.Core.Models;

namespace LumeLite.TUI;

public enum TuiStatLineKind
{
    Summary,
    Header,
    Level,
    Source,
    Category,
    Message,
    Empty,
}

public sealed record TuiStatLine(
    TuiStatLineKind Kind,
    string Text,
    string Value = "",
    LogLevel? Level = null,
    string? ColorHex = null,
    bool IsActive = true,
    int LevelIndex = -1);

/// <summary>Baut die sichtbaren Statistikzeilen aus dem Arbeitsbereich.</summary>
public static class TuiStatsLines
{
    private static readonly LogLevel[] LevelOrder =
    [
        LogLevel.Critical, LogLevel.Error, LogLevel.Warning, LogLevel.Info,
        LogLevel.Debug, LogLevel.Trace, LogLevel.Unknown,
    ];

    public static List<TuiStatLine> Build(TuiWorkspace workspace)
    {
        var lines = new List<TuiStatLine>();
        LogStatistics? stats = workspace.Statistics;

        if (stats == null)
        {
            lines.Add(new TuiStatLine(TuiStatLineKind.Empty,
                workspace.IsStatsComputing ? "Statistik wird berechnet …" : "Noch keine Daten."));
            return lines;
        }

        lines.Add(new TuiStatLine(TuiStatLineKind.Summary, "Einträge", stats.TotalEntries.ToString("N0")));
        lines.Add(new TuiStatLine(TuiStatLineKind.Summary, "Gefiltert", workspace.FilteredCount.ToString("N0")));
        lines.Add(new TuiStatLine(TuiStatLineKind.Summary, "Fehler",
            (stats.CriticalCount + stats.ErrorCount).ToString("N0")));
        lines.Add(new TuiStatLine(TuiStatLineKind.Summary, "Warnungen", stats.WarningCount.ToString("N0")));
        lines.Add(new TuiStatLine(TuiStatLineKind.Summary, "Zeitraum", stats.LogDurationFormatted));

        lines.Add(new TuiStatLine(TuiStatLineKind.Header, "Level"));
        int[] counts =
        [
            stats.CriticalCount, stats.ErrorCount, stats.WarningCount, stats.InfoCount,
            stats.DebugCount, stats.TraceCount, stats.UnknownCount,
        ];
        for (int i = 0; i < LevelOrder.Length; i++)
        {
            LogLevel level = LevelOrder[i];
            lines.Add(new TuiStatLine(
                TuiStatLineKind.Level,
                LevelLabel(level),
                counts[i].ToString("N0"),
                level,
                IsActive: workspace.IsLevelVisible(level),
                LevelIndex: i));
        }

        if (stats.PerSourceStats.Count > 0)
        {
            lines.Add(new TuiStatLine(TuiStatLineKind.Header, "Quellen"));
            foreach (SourceStat source in stats.PerSourceStats)
            {
                string details = $"{source.TotalEntries:N0}";
                if (source.ErrorCount > 0 || source.WarningCount > 0)
                    details += $" · {source.ErrorCount} E · {source.WarningCount} W";
                lines.Add(new TuiStatLine(TuiStatLineKind.Source, source.FileName, details, ColorHex: source.ColorHex));
            }
        }

        if (stats.TopCategories.Count > 0)
        {
            lines.Add(new TuiStatLine(TuiStatLineKind.Header, "Kategorien"));
            foreach (CategoryStat category in stats.TopCategories.Take(5))
                lines.Add(new TuiStatLine(TuiStatLineKind.Category, category.Name, category.Count.ToString("N0")));
        }

        if (stats.TopErrors.Count > 0)
        {
            lines.Add(new TuiStatLine(TuiStatLineKind.Header, "Häufige Meldungen"));
            foreach (MessageStat message in stats.TopErrors.Take(5))
                lines.Add(new TuiStatLine(TuiStatLineKind.Message, message.Message,
                    message.Count.ToString("N0"), message.Level));
        }

        return lines;
    }

    public static string LevelLabel(LogLevel level) => level switch
    {
        LogLevel.Critical => "Critical",
        LogLevel.Error => "Error",
        LogLevel.Warning => "Warning",
        LogLevel.Info => "Info",
        LogLevel.Debug => "Debug",
        LogLevel.Trace => "Trace",
        _ => "Unknown",
    };
}
