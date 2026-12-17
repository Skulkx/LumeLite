using System.Globalization;
using LumeLite.Core.Interfaces;
using LumeLite.Core.Models;

namespace LumeLite.Plugins.Parsers;

public class CsvAutoParser : ILogParser
{
    public string Name => "CSV Auto-Detect";
    public string Description => "Generic CSV parser with automatic timestamp, level, and message column detection. "
        + "Handles HWInfo64 sensor exports, generic tool CSV output.";
    public IEnumerable<string> SupportedExtensions => new[] { ".csv" };
    public int Priority => 650;

    private static readonly string[] TimestampHeaders = new[] { "timestamp", "time", "date", "datetime", "created", "logged", "when" };
    private static readonly string[] LevelHeaders     = new[] { "level", "severity", "type", "kind", "priority" };
    private static readonly string[] MessageHeaders   = new[] { "message", "msg", "description", "text", "details", "event" };
    private static readonly string[] CategoryHeaders  = new[] { "source", "category", "component", "module", "logger", "app" };

    public bool CanParse(string[] firstLines)
    {
        if (firstLines.Length == 0) return false;
        // Reject formats handled by higher-priority parsers
        if (firstLines.Any(l => l.StartsWith("#") || l.StartsWith("\"(PDH-CSV"))) return false;
        if (firstLines.Any(l => l.StartsWith("EventName,Type,TID"))) return false;
        var header = firstLines[0];
        if (!header.Contains(',')) return false;
        var cols = SplitLine(header);
        return cols.Any(c => TimestampHeaders.Any(h => c.ToLowerInvariant().Contains(h)));
    }

    public IEnumerable<LogEntry> Parse(IEnumerable<string> lines, string sourceFile)
    {
        long id = 0;
        int lineNum = 0;
        string[]? headers = null;
        int tsCol = -1, lvlCol = -1, msgCol = -1, catCol = -1;
        int dateCol = -1, timeCol = -1;

        foreach (var line in lines)
        {
            lineNum++;
            if (string.IsNullOrWhiteSpace(line)) continue;

            var parts = SplitLine(line);

            if (headers == null)
            {
                headers = parts;
                for (int i = 0; i < headers.Length; i++)
                {
                    var h = headers[i].ToLowerInvariant().Trim('"');
                    if (tsCol < 0 && (h == "timestamp" || h.Contains("timestamp") || h.Contains("datetime"))) tsCol = i;
                    else if (dateCol < 0 && h == "date") dateCol = i;
                    else if (timeCol < 0 && h == "time") timeCol = i;
                    if (lvlCol < 0 && LevelHeaders.Any(k => h == k)) lvlCol = i;
                    if (msgCol < 0 && MessageHeaders.Any(k => h == k)) msgCol = i;
                    if (catCol < 0 && CategoryHeaders.Any(k => h == k)) catCol = i;
                }
                // When date and time are separate columns but no single timestamp column found
                if (tsCol < 0 && dateCol >= 0 && timeCol >= 0)
                    tsCol = dateCol; // will combine date+time below
                continue;
            }

            DateTime? ts = null;
            if (tsCol >= 0 && tsCol < parts.Length)
            {
                var tsStr = parts[tsCol];
                if (dateCol >= 0 && timeCol >= 0 && tsCol == dateCol && timeCol < parts.Length)
                    tsStr = $"{parts[dateCol]} {parts[timeCol]}";
                if (DateTime.TryParse(tsStr, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt) && dt != default)
                    ts = dt;
            }

            var msg      = msgCol >= 0 && msgCol < parts.Length ? parts[msgCol] : string.Join(", ", parts);
            var levelStr = lvlCol >= 0 && lvlCol < parts.Length ? parts[lvlCol] : "";
            var cat      = catCol >= 0 && catCol < parts.Length ? parts[catCol] : null;

            yield return new LogEntry
            {
                Id = id++, LineNumber = lineNum, SourceFile = sourceFile, RawLine = line,
                Timestamp = ts,
                Level     = string.IsNullOrEmpty(levelStr) ? LogLevel.Info : LogLevelText.Parse(levelStr),
                Message   = msg.Trim('"'),
                Category  = cat?.Trim('"'),
            };
        }
    }

    private static string[] SplitLine(string line) => CsvLine.Split(line);
}
