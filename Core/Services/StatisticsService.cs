using System.Text.RegularExpressions;
using LumeLite.Core.Models;
using LumeLite.Core.Storage;

namespace LumeLite.Core.Services;

public static class StatisticsService
{
    private static readonly Regex NormalizeRegex = new(
        @"\b(\d+|[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}|[a-zA-Z]:\\[^\s]+|/[^\s]{4,})\b",
        RegexOptions.Compiled);

    /// <summary>
    /// Statistik über den Store, ohne Materialisierung. Materialisiert werden nur die rund 20
    /// Zeilen, die die Panels anzeigen.
    /// </summary>
    public static LogStatistics Compute(LogScanContext ctx, IReadOnlyList<LogSource> sources)
    {
        var collector = new StatisticsCollector(sources);
        ctx.Run([collector]);
        return collector.Build(ctx);
    }

    /// <summary>
    /// Statistik über bereits materialisierte Einträge. Bleibt für <c>Get-LogStatistics</c>
    /// (PowerShell) bestehen, das eine Liste bekommt und keinen Store. Die WPF-Anwendung nutzt
    /// seit Etappe 2 die Überladung mit <see cref="LogScanContext"/>.
    /// </summary>
    public static LogStatistics Compute(IReadOnlyList<LogEntry> entries, IReadOnlyList<LogSource> sources)
    {
        if (entries.Count == 0) return new LogStatistics();

        var stats = new LogStatistics
        {
            TotalEntries  = entries.Count,
            CriticalCount = entries.Count(e => e.Level == LogLevel.Critical),
            ErrorCount    = entries.Count(e => e.Level == LogLevel.Error),
            WarningCount  = entries.Count(e => e.Level == LogLevel.Warning),
            InfoCount     = entries.Count(e => e.Level == LogLevel.Info),
            DebugCount    = entries.Count(e => e.Level == LogLevel.Debug),
            TraceCount    = entries.Count(e => e.Level == LogLevel.Trace),
            UnknownCount  = entries.Count(e => e.Level == LogLevel.Unknown),
        };

        var timed = entries.Where(e => e.Timestamp.HasValue).OrderBy(e => e.Timestamp).ToList();
        stats.EntriesWithTimestamp = timed.Count;

        if (timed.Count >= 2)
        {
            stats.FirstEntry = timed.First().Timestamp;
            stats.LastEntry  = timed.Last().Timestamp;
            var durationHours = stats.LogDuration!.Value.TotalHours;

            if (durationHours > 0)
            {
                stats.EntriesPerHour   = entries.Count / durationHours;
                stats.ErrorsPerHour    = (stats.ErrorCount + stats.CriticalCount) / durationHours;
                stats.EntriesPerMinute = entries.Count / (durationHours * 60);
            }

            var byMinute = timed
                .GroupBy(e => new DateTime(e.Timestamp!.Value.Year, e.Timestamp.Value.Month, e.Timestamp.Value.Day, e.Timestamp.Value.Hour, e.Timestamp.Value.Minute, 0))
                .OrderByDescending(g => g.Count()).FirstOrDefault();
            if (byMinute != null) { stats.BusiestMinuteStart = byMinute.Key; stats.BusiestMinuteCount = byMinute.Count(); }

            var byHour = timed
                .GroupBy(e => new DateTime(e.Timestamp!.Value.Year, e.Timestamp.Value.Month, e.Timestamp.Value.Day, e.Timestamp.Value.Hour, 0, 0))
                .OrderByDescending(g => g.Count()).FirstOrDefault();
            if (byHour != null) { stats.BusiestHourStart = byHour.Key; stats.BusiestHourCount = byHour.Count(); }

            var maxGap = TimeSpan.Zero;
            for (int i = 1; i < timed.Count; i++)
            {
                var gap = timed[i].Timestamp!.Value - timed[i - 1].Timestamp!.Value;
                if (gap > maxGap) maxGap = gap;
            }
            stats.LongestSilence = maxGap > TimeSpan.Zero ? maxGap : null;
        }
        else if (timed.Count == 1) { stats.FirstEntry = stats.LastEntry = timed[0].Timestamp; }

        stats.PerSourceStats = sources.Select(src =>
        {
            var srcEntries = entries.Where(e => e.SourceFile == src.FilePath).ToList();
            return new SourceStat
            {
                FileName     = System.IO.Path.GetFileName(src.FilePath),
                ColorHex     = src.ColorHex,
                TotalEntries = srcEntries.Count,
                ErrorCount   = srcEntries.Count(e => e.Level.IsAtLeastError()),
                WarningCount = srcEntries.Count(e => e.Level == LogLevel.Warning),
                ParserName   = src.ParserName,
            };
        }).ToList();

        stats.TopCategories = entries
            .Where(e => !string.IsNullOrWhiteSpace(e.Category))
            .GroupBy(e => e.Category!)
            .OrderByDescending(g => g.Count())
            .Take(8)
            .Select(g => new CategoryStat { Name = g.Key, Count = g.Count(), Ratio = (double)g.Count() / entries.Count })
            .ToList();

        stats.TopErrors = entries
            .Where(e => e.Level.IsAtLeastError())
            .GroupBy(e => NormalizeRegex.Replace(e.Message, "<N>").Trim().ToLowerInvariant())
            .OrderByDescending(g => g.Count())
            .Take(5)
            .Select(g =>
            {
                var sample = g.First();
                return new MessageStat
                {
                    Message = sample.Message.Length > 90 ? sample.Message[..90] + "…" : sample.Message,
                    Count   = g.Count(),
                    Level   = sample.Level,
                };
            })
            .ToList();

        return stats;
    }
}
