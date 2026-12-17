using System.Globalization;
using System.Text;
using LumeLite.Core.Models;
using LumeLite.PowerShell.Models;

namespace LumeLite.PowerShell.Infrastructure;

/// <summary>
/// ANSI renderer for terminal-friendly <c>Get-LogEntries -Color</c> output. Objects are replaced
/// by formatted strings on purpose: colored output is a rendering path and must not be piped
/// into object-based cmdlets such as <c>Export-Log</c>.
/// </summary>
internal sealed class EntryColorFormatter
{
    private const string Reset = "\u001b[0m";
    private const string Highlight = "\u001b[1;30;43m";
    private const int MaxHighlights = 256;

    private readonly string[] _highlights;

    public EntryColorFormatter(string? filterPattern, string[]? extraHighlights)
    {
        var terms = new List<string>();
        var (patternText, negated) = LogQuery.ParseTextFilter(filterPattern);
        if (patternText is not null && !negated) terms.Add(patternText);
        if (extraHighlights is not null)
        {
            foreach (string value in extraHighlights)
                if (!string.IsNullOrWhiteSpace(value)) terms.Add(value);
        }

        _highlights = terms
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(term => term.Length)
            .ToArray();
    }

    public string Format(LogEntry entry)
    {
        string style = LevelStyle(entry.Level);
        string timestamp = entry.Timestamp?.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
                           ?? new string(' ', 19);
        string level = entry.Level.ToString().PadRight(8);
        string category = entry.Category ?? string.Empty;
        if (category.Length > 18) category = category[..18];
        category = category.PadRight(18);

        string message = CollapseNewlines(entry.Message);
        message = ApplyHighlights(message, style);

        var line = new StringBuilder();
        line.Append(style)
            .Append(timestamp).Append("  ")
            .Append(level).Append("  ")
            .Append(category).Append("  ")
            .Append(message);
        if (!string.IsNullOrEmpty(entry.SourceFileName))
            line.Append("  [").Append(entry.SourceFileName).Append(']');
        line.Append(Reset);
        return line.ToString();
    }

    private string ApplyHighlights(string message, string style)
    {
        if (_highlights.Length == 0 || message.Length == 0) return message;

        var spans = new List<(int Start, int Length)>();
        foreach (string term in _highlights)
        {
            int position = 0;
            while ((position = message.IndexOf(term, position, StringComparison.OrdinalIgnoreCase)) >= 0)
            {
                spans.Add((position, term.Length));
                position += term.Length;
                if (spans.Count >= MaxHighlights) break;
            }
            if (spans.Count >= MaxHighlights) break;
        }
        if (spans.Count == 0) return message;

        spans.Sort((a, b) => a.Start != b.Start
            ? a.Start.CompareTo(b.Start)
            : b.Length.CompareTo(a.Length));

        var rendered = new StringBuilder(message.Length + spans.Count * 24);
        int at = 0;
        foreach ((int start, int length) in spans)
        {
            if (start < at) continue; // overlapping match from a shorter term

            rendered.Append(message, at, start - at);
            rendered.Append(Reset).Append(Highlight)
                    .Append(message, start, length)
                    .Append(Reset).Append(style);
            at = start + length;
        }
        if (at < message.Length) rendered.Append(message, at, message.Length - at);
        return rendered.ToString();
    }

    private static string CollapseNewlines(string message)
        => message.Replace("\r\n", " | ").Replace('\r', ' ').Replace('\n', ' ');

    private static string LevelStyle(LogLevel level) => level switch
    {
        LogLevel.Critical => "\u001b[1;91m", // bold bright red
        LogLevel.Error    => "\u001b[31m",    // red
        LogLevel.Warning  => "\u001b[33m",    // yellow
        LogLevel.Info     => "\u001b[36m",    // cyan
        LogLevel.Debug    => "\u001b[32m",    // green
        LogLevel.Trace    => "\u001b[90m",    // bright black
        LogLevel.Unknown  => "\u001b[35m",    // magenta
        _                 => string.Empty,
    };
}

/// <summary>Renders timeline buckets as bars for <c>Get-LogTimeline</c>.</summary>
internal static class TimelineColorRenderer
{
    private const string Reset = "\u001b[0m";
    private const string NormalColor = "\u001b[36m";
    private const string ErrorColor = "\u001b[31m";
    private const string WarningColor = "\u001b[33m";
    private const string LabelColor = "\u001b[90m";

    private readonly record struct FillPalette(char Error, char Warning, char Normal);

    // Five distinguishable fill densities (dense to light). The source buckets only need
    // error/warning/normal today; the unused levels stay available for focus/outside bars.
    private static readonly char[] UnicodeLevels = ['█', '▓', '▒', '░', '·'];
    private static readonly char[] AsciiLevels   = ['*', 'x', 'o', '+', '-'];

    public static bool SupportsBlockCharacters()
    {
        try
        {
            System.Text.Encoding encoding = Console.OutputEncoding;
            const string probe = "█▓▒░·";
            return encoding.GetString(encoding.GetBytes(probe)) == probe;
        }
        catch
        {
            return false;
        }
    }

    public static List<string> Render(IReadOnlyList<LogTimelineBucket> buckets, int barWidth,
                                      bool useColor, bool ascii)
    {
        var lines = new List<string>(buckets.Count);
        if (buckets.Count == 0) return lines;

        int maxCount = buckets.Max(bucket => bucket.Count);
        if (maxCount <= 0) maxCount = 1;

        TimeSpan bucketSpan = buckets[0].End - buckets[0].Start;
        (string labelFormat, int labelWidth) = LabelFormat(bucketSpan);
        FillPalette fills = Palette(ascii);

        foreach (LogTimelineBucket bucket in buckets)
        {
            int totalWidth = bucket.Count <= 0
                ? 0
                : Math.Max(1, (int)Math.Round((double)bucket.Count * barWidth / maxCount,
                                               MidpointRounding.AwayFromZero));

            int errorWidth = bucket.ErrorCount <= 0
                ? 0
                : Math.Max(1, (int)Math.Round((double)bucket.ErrorCount * barWidth / maxCount,
                                              MidpointRounding.AwayFromZero));
            errorWidth = Math.Min(errorWidth, totalWidth);

            int warningWidth = bucket.WarningCount <= 0
                ? 0
                : Math.Max(1, (int)Math.Round((double)bucket.WarningCount * barWidth / maxCount,
                                              MidpointRounding.AwayFromZero));
            warningWidth = Math.Min(warningWidth, totalWidth - errorWidth);

            int normalWidth = Math.Max(0, totalWidth - errorWidth - warningWidth);

            var line = new StringBuilder();
            if (useColor) line.Append(LabelColor);
            line.Append(bucket.Start.ToString(labelFormat, CultureInfo.InvariantCulture).PadRight(labelWidth));
            if (useColor) line.Append(Reset);
            line.Append("  ");

            int filled = 0;
            if (errorWidth > 0)
            {
                if (useColor) line.Append(ErrorColor);
                line.Append(fills.Error, errorWidth);
                filled += errorWidth;
            }
            if (warningWidth > 0)
            {
                if (useColor) line.Append(WarningColor);
                line.Append(fills.Warning, warningWidth);
                filled += warningWidth;
            }
            if (normalWidth > 0)
            {
                if (useColor) line.Append(NormalColor);
                line.Append(fills.Normal, normalWidth);
                filled += normalWidth;
            }
            if (useColor) line.Append(Reset);

            int padding = barWidth - filled;
            if (padding > 0) line.Append(' ', padding);

            line.Append(' ')
                .Append(bucket.Count.ToString("N0", CultureInfo.InvariantCulture).PadLeft(9));

            if (bucket.ErrorCount > 0)
            {
                line.Append(' ');
                if (useColor) line.Append(ErrorColor);
                line.Append("E:").Append(bucket.ErrorCount.ToString("N0", CultureInfo.InvariantCulture));
            }
            if (bucket.WarningCount > 0)
            {
                line.Append(' ');
                if (useColor) line.Append(WarningColor);
                line.Append("W:").Append(bucket.WarningCount.ToString("N0", CultureInfo.InvariantCulture));
            }
            if (useColor) line.Append(Reset);

            lines.Add(line.ToString());
        }

        return lines;
    }

    private static FillPalette Palette(bool ascii)
    {
        char[] levels = ascii ? AsciiLevels : UnicodeLevels;
        return new FillPalette(levels[0], levels[1], levels[2]);
    }

    private static (string Format, int Width) LabelFormat(TimeSpan bucketSpan)
    {
        if (bucketSpan >= TimeSpan.FromDays(1)) return ("MM-dd", 5);
        if (bucketSpan >= TimeSpan.FromHours(1)) return ("MM-dd HH:mm", 11);
        if (bucketSpan >= TimeSpan.FromMinutes(1)) return ("HH:mm", 5);
        return ("HH:mm:ss", 8);
    }
}
