using System.Text.RegularExpressions;
using LumeLite.Core.Interfaces;
using LumeLite.Core.Models;

namespace LumeLite.Plugins.Parsers;

public class SyslogParser : ILogParser
{
    public string Name => "Syslog";
    public string Description => "Linux syslog / /var/log/syslog format";
    public IEnumerable<string> SupportedExtensions => new[] { ".log", "" };
    public int Priority => 450;

    private static readonly Regex SyslogPattern = new(
        @"^(?<month>[A-Za-z]{3})\s+(?<day>\d{1,2})\s+(?<time>\d{2}:\d{2}:\d{2})\s+(?<host>\S+)\s+(?<proc>[^\[:\s]+)(?:\[(?<pid>\d+)\])?:\s*(?<msg>.*)$",
        RegexOptions.Compiled);

    private static readonly Regex LevelInMsg = new(
        @"\b(error|warn(?:ing)?|crit(?:ical)?|emerg(?:ency)?|alert|notice|info|debug)\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public bool CanParse(string[] firstLines) => firstLines.Any(l => SyslogPattern.IsMatch(l));

    public IEnumerable<LogEntry> Parse(IEnumerable<string> lines, string sourceFile)
    {
        long id = 0; int lineNum = 0; int year = DateTime.Now.Year;
        foreach (var line in lines)
        {
            lineNum++;
            if (string.IsNullOrWhiteSpace(line)) continue;
            var m = SyslogPattern.Match(line);
            if (!m.Success) { yield return new LogEntry { Id = id++, RawLine = line, LineNumber = lineNum, SourceFile = sourceFile, Message = line }; continue; }
            DateTime? ts = null;
            if (DateTime.TryParse($"{m.Groups["month"].Value} {m.Groups["day"].Value} {year} {m.Groups["time"].Value}", out var dt)) ts = dt;
            var msg = m.Groups["msg"].Value;
            var level = LogLevel.Info;
            var lm = LevelInMsg.Match(msg);
            if (lm.Success) level = LogLevelText.Parse(lm.Value);
            yield return new LogEntry { Id = id++, RawLine = line, LineNumber = lineNum, SourceFile = sourceFile, Timestamp = ts, Level = level, Message = msg, Source = m.Groups["host"].Value, Category = m.Groups["proc"].Value, ProcessId = m.Groups["pid"].Value };
        }
    }
}

public class JournaldParser : ILogParser
{
    public string Name => "Journald";
    public string Description => "systemd journald / journalctl output";
    public IEnumerable<string> SupportedExtensions => new[] { ".log", ".journal", ".txt" };
    public int Priority => 400;

    private static readonly Regex JournaldPattern = new(
        @"^(?<ts>\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2})\s+(?<host>\S+)\s+(?<unit>[^\[:\s]+)(?:\[(?<pid>\d+)\])?:\s*(?<msg>.*)$",
        RegexOptions.Compiled);

    private static readonly Regex PriorityPattern = new(@"<(?<prio>[0-7])>", RegexOptions.Compiled);

    public bool CanParse(string[] firstLines) => firstLines.Any(l => JournaldPattern.IsMatch(l));

    public IEnumerable<LogEntry> Parse(IEnumerable<string> lines, string sourceFile)
    {
        long id = 0; int lineNum = 0;
        foreach (var line in lines)
        {
            lineNum++;
            if (string.IsNullOrWhiteSpace(line)) continue;
            var m = JournaldPattern.Match(line);
            if (!m.Success) { yield return new LogEntry { Id = id++, RawLine = line, LineNumber = lineNum, SourceFile = sourceFile, Message = line }; continue; }
            DateTime.TryParse(m.Groups["ts"].Value, out var dt);
            var msg = m.Groups["msg"].Value;
            var level = LogLevel.Info;
            var pm = PriorityPattern.Match(msg);
            if (pm.Success)
            {
                level = int.Parse(pm.Groups["prio"].Value) switch { 0 or 1 or 2 => LogLevel.Critical, 3 => LogLevel.Error, 4 => LogLevel.Warning, 5 or 6 => LogLevel.Info, 7 => LogLevel.Debug, _ => LogLevel.Unknown };
                msg = PriorityPattern.Replace(msg, "").Trim();
            }
            yield return new LogEntry { Id = id++, RawLine = line, LineNumber = lineNum, SourceFile = sourceFile, Timestamp = dt == default ? null : dt, Level = level, Message = msg, Source = m.Groups["host"].Value, Category = m.Groups["unit"].Value, ProcessId = m.Groups["pid"].Value };
        }
    }
}
