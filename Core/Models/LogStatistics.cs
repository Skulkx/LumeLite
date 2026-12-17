namespace LumeLite.Core.Models;

/// <summary>
/// Aggregated statistics computed from the currently loaded log entries.
/// </summary>
public class LogStatistics
{
    // ── Counts ────────────────────────────────────────────────────────────
    public int TotalEntries { get; set; }
    public int CriticalCount { get; set; }
    public int ErrorCount { get; set; }
    public int WarningCount { get; set; }
    public int InfoCount { get; set; }
    public int DebugCount { get; set; }
    public int TraceCount { get; set; }
    public int UnknownCount { get; set; }
    public int EntriesWithTimestamp { get; set; }

    // ── Ratios (0-1) ──────────────────────────────────────────────────────
    public double ErrorRatio => TotalEntries == 0 ? 0 : (double)(CriticalCount + ErrorCount) / TotalEntries;
    public double WarningRatio => TotalEntries == 0 ? 0 : (double)WarningCount / TotalEntries;

    // ── Time span ─────────────────────────────────────────────────────────
    public DateTime? FirstEntry { get; set; }
    public DateTime? LastEntry { get; set; }
    public TimeSpan? LogDuration => FirstEntry.HasValue && LastEntry.HasValue
        ? LastEntry.Value - FirstEntry.Value : null;

    public string LogDurationFormatted
    {
        get
        {
            if (LogDuration is not TimeSpan d) return "—";
            if (d.TotalDays >= 2)    return $"{d.TotalDays:F1} days";
            if (d.TotalHours >= 1)   return $"{(int)d.TotalHours}h {d.Minutes}m";
            if (d.TotalMinutes >= 1) return $"{(int)d.TotalMinutes}m {d.Seconds}s";
            return $"{d.TotalSeconds:F1}s";
        }
    }

    // ── Rates ─────────────────────────────────────────────────────────────
    public double EntriesPerHour { get; set; }
    public double ErrorsPerHour { get; set; }
    public double EntriesPerMinute { get; set; }

    // ── Busiest period ────────────────────────────────────────────────────
    public DateTime? BusiestMinuteStart { get; set; }
    public int BusiestMinuteCount { get; set; }
    public DateTime? BusiestHourStart { get; set; }
    public int BusiestHourCount { get; set; }

    // ── Quietest period ───────────────────────────────────────────────────
    public TimeSpan? LongestSilence { get; set; }
    public string LongestSilenceFormatted
    {
        get
        {
            if (LongestSilence is not TimeSpan d || d.TotalSeconds < 1) return "—";
            if (d.TotalHours >= 1)   return $"{(int)d.TotalHours}h {d.Minutes}m {d.Seconds}s";
            if (d.TotalMinutes >= 1) return $"{(int)d.TotalMinutes}m {d.Seconds}s";
            return $"{d.TotalSeconds:F1}s";
        }
    }

    // ── Sources ───────────────────────────────────────────────────────────
    public List<SourceStat> PerSourceStats { get; set; } = new();

    // ── Top categories ────────────────────────────────────────────────────
    public List<CategoryStat> TopCategories { get; set; } = new();

    // ── Top error messages ────────────────────────────────────────────────
    public List<MessageStat> TopErrors { get; set; } = new();
}

public class SourceStat
{
    public string FileName { get; set; } = string.Empty;
    public string ColorHex { get; set; } = "#808080";
    public int TotalEntries { get; set; }
    public int ErrorCount { get; set; }
    public int WarningCount { get; set; }
    public double ErrorRatio => TotalEntries == 0 ? 0 : (double)ErrorCount / TotalEntries;
    public double WarningRatio => TotalEntries == 0 ? 0 : (double)WarningCount / TotalEntries;
    public string ParserName { get; set; } = string.Empty;
}

public class CategoryStat
{
    public string Name { get; set; } = string.Empty;
    public int Count { get; set; }
    public double Ratio { get; set; }
}

public class MessageStat
{
    public string Message { get; set; } = string.Empty;
    public int Count { get; set; }
    public LogLevel Level { get; set; }
}
