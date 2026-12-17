using System.Globalization;
using System.Text.RegularExpressions;
using LumeLite.Core.Interfaces;
using LumeLite.Core.Models;

namespace LumeLite.Plugins.Parsers;

public class Log4NetParser : ILogParser
{
    public string Name => "Log4j/Log4net/NLog";
    public string Description => "Strict parser for Log4j, Log4net, and NLog standard layouts. "
        + "Extracts timestamp, level, category (logger name), thread ID, and message.";
    public IEnumerable<string> SupportedExtensions => new[] { ".log", ".txt", ".out" };
    public int Priority => 700;

    // Log4j/Log4net: 2024-01-15 10:30:45,123 [LEVEL] [Category] [Thread] - Message
    private static readonly Regex Log4NetPattern = new(
        @"^(?<ts>\d{4}-\d{2}-\d{2}[\s]\d{2}:\d{2}:\d{2}[,\.]\d{1,4})\s+\[?\s*(?<level>TRACE|DEBUG|INFO(?:RMATION)?|WARN(?:ING)?|ERROR|FATAL|CRITICAL)\s*\]?\s+\[(?<cat>[^\]]+)\](?:\s+\[(?<thread>[^\]]+)\])?\s*[-:]\s*(?<msg>.+)$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    // NLog: 2024-01-15 10:30:45.1234 Level Category - Message
    private static readonly Regex NLogPattern = new(
        @"^(?<ts>\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}\.\d{1,6})\s+(?<level>Trace|Debug|Info(?:rmation)?|Warn(?:ing)?|Error|Fatal|Critical)\s+(?<cat>\S+)\s+-\s+(?<msg>.+)$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly string[] TimestampFormats = new[]
    {
        "yyyy-MM-dd HH:mm:ss,fff", "yyyy-MM-dd HH:mm:ss.fff",
        "yyyy-MM-dd HH:mm:ss,ff",  "yyyy-MM-dd HH:mm:ss.ffff",
        "yyyy-MM-dd HH:mm:ss,f",   "yyyy-MM-dd HH:mm:ss.f",
        "yyyy-MM-dd HH:mm:ss.fffff", "yyyy-MM-dd HH:mm:ss.ffffff",
    };

    public bool CanParse(string[] firstLines)
        => firstLines.Any(l => Log4NetPattern.IsMatch(l) || NLogPattern.IsMatch(l));

    public IEnumerable<LogEntry> Parse(IEnumerable<string> lines, string sourceFile)
    {
        long id = 0;
        int lineNum = 0;
        foreach (var line in lines)
        {
            lineNum++;
            if (string.IsNullOrWhiteSpace(line)) continue;

            var m = Log4NetPattern.Match(line);
            if (!m.Success) m = NLogPattern.Match(line);

            if (!m.Success)
            {
                yield return new LogEntry { Id = id++, LineNumber = lineNum, SourceFile = sourceFile, RawLine = line, Message = line };
                continue;
            }

            DateTime? ts = null;
            var tsStr = m.Groups["ts"].Value.Replace(',', '.');
            if (DateTime.TryParseExact(tsStr, TimestampFormats,
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
                ts = dt;

            yield return new LogEntry
            {
                Id        = id++, LineNumber = lineNum, SourceFile = sourceFile, RawLine = line,
                Timestamp = ts,
                Level     = LogLevelText.Parse(m.Groups["level"].Value),
                Message   = m.Groups["msg"].Value.Trim(),
                Category  = m.Groups["cat"].Value.Trim(),
                ThreadId  = m.Groups["thread"].Success ? m.Groups["thread"].Value.Trim() : null,
            };
        }
    }
}
