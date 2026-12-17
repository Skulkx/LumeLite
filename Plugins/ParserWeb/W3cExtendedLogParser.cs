using LumeLite.Core.Interfaces;
using LumeLite.Core.Models;

namespace LumeLite.Plugins.Parsers;

public class W3cExtendedLogParser : ILogParser
{
    public string Name => "W3C Extended";
    public string Description => "W3C Extended Log Format used by IIS, FTP, SMTP server logs.";
    public IEnumerable<string> SupportedExtensions => new[] { ".log", ".txt", ".w3c" };
    public int Priority => 800;

    public bool CanParse(string[] firstLines)
        => firstLines.Any(l => l.StartsWith("#Software:") || l.StartsWith("#Fields:") || l.StartsWith("#Version:"));

    public IEnumerable<LogEntry> Parse(IEnumerable<string> lines, string sourceFile)
    {
        long id = 0;
        int lineNum = 0;
        string[]? fields = null;

        foreach (var line in lines)
        {
            lineNum++;
            if (string.IsNullOrWhiteSpace(line)) continue;

            if (line.StartsWith("#Fields:"))
            {
                fields = line[8..].Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
                continue;
            }
            if (line.StartsWith("#")) continue;
            if (fields == null) continue;

            var parts = line.Split(' ');
            var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < fields.Length && i < parts.Length; i++)
                dict[fields[i]] = parts[i];

            DateTime? ts = null;
            if (dict.TryGetValue("date", out var d) && dict.TryGetValue("time", out var t)
                && DateTime.TryParse($"{d} {t}", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var dt))
                ts = dt;

            var status = dict.GetValueOrDefault("sc-status", "");
            var method = dict.GetValueOrDefault("cs-method", "");
            var uri    = dict.GetValueOrDefault("cs-uri-stem", "");

            if (string.IsNullOrEmpty(method) && string.IsNullOrEmpty(uri) && string.IsNullOrEmpty(status))
            {
                yield return new LogEntry { Id = id++, LineNumber = lineNum, SourceFile = sourceFile, RawLine = line, Message = line, Level = LogLevel.Unknown };
                continue;
            }

            var msg = $"{method} {uri} -> {status}".Trim();
            var level = status.StartsWith('5') ? LogLevel.Error
                      : status.StartsWith('4') ? LogLevel.Warning
                      : LogLevel.Info;

            yield return new LogEntry
            {
                Id = id++, LineNumber = lineNum, SourceFile = sourceFile, RawLine = line,
                Timestamp = ts, Level = level, Message = msg,
                Category  = method,
                Source    = dict.TryGetValue("c-ip", out var ip) ? ip : null,
            };
        }
    }
}
