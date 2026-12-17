using System.Globalization;
using System.Text.RegularExpressions;
using LumeLite.Core.Interfaces;
using LumeLite.Core.Models;

namespace LumeLite.Plugins.Parsers;

public class CombinedLogFormatParser : ILogParser
{
    public string Name => "Apache/Nginx Combined";
    public string Description => "Apache / Nginx Combined Log Format (CLF). Parses access logs with IP, timestamp, request, status, referer, and user-agent.";
    public IEnumerable<string> SupportedExtensions => new[] { ".log", ".access", ".txt" };
    public int Priority => 750;

    private static readonly Regex Pattern = new(
        @"^(?<host>\S+)\s+\S+\s+(?<user>\S+)\s+\[(?<time>[^\]]+)\]\s+""(?<request>[^""]*)""\s+(?<status>\d{3})\s+(?<bytes>\S+)(?:\s+""(?<referer>[^""]*)""\s+""(?<agent>[^""]*)"")?\s*$",
        RegexOptions.Compiled);

    private static readonly string[] DateFormats = new[]
        { "dd/MMM/yyyy:HH:mm:ss zzz", "dd/MMM/yyyy:HH:mm:ss" };

    public bool CanParse(string[] firstLines)
        => firstLines.Any(l => Pattern.IsMatch(l));

    public IEnumerable<LogEntry> Parse(IEnumerable<string> lines, string sourceFile)
    {
        long id = 0;
        int lineNum = 0;
        foreach (var line in lines)
        {
            lineNum++;
            if (string.IsNullOrWhiteSpace(line)) continue;
            var m = Pattern.Match(line);
            if (!m.Success)
            {
                yield return new LogEntry { Id = id++, LineNumber = lineNum, SourceFile = sourceFile, RawLine = line, Message = line };
                continue;
            }

            DateTime? ts = null;
            if (DateTime.TryParseExact(m.Groups["time"].Value, DateFormats,
                    CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out var dt))
                ts = dt;

            var status  = m.Groups["status"].Value;
            var request = m.Groups["request"].Value;
            var method  = request.Split(' ').FirstOrDefault() ?? "";
            var level   = status[0] == '5' ? LogLevel.Error
                        : status[0] == '4' ? LogLevel.Warning
                        : LogLevel.Info;

            yield return new LogEntry
            {
                Id = id++, LineNumber = lineNum, SourceFile = sourceFile, RawLine = line,
                Timestamp = ts, Level = level,
                Message   = $"{request} -> {status}",
                Source    = m.Groups["host"].Value,
                Category  = method,
            };
        }
    }
}
