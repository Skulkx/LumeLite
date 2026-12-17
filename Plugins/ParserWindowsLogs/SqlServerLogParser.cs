using System.Globalization;
using System.Text.RegularExpressions;
using LumeLite.Core.Interfaces;
using LumeLite.Core.Models;

namespace LumeLite.Plugins.Parsers;

/// <summary>
/// Parses Microsoft SQL Server ERRORLOG format.
/// Located at: C:\Program Files\Microsoft SQL Server\MSSQL??\MSSQL\Log\ERRORLOG
/// </summary>
public class SqlServerLogParser : ILogParser
{
    public string Name => "SQL Server Error Log";
    public string Description => "Microsoft SQL Server ERRORLOG format. "
        + "Located at: C:\\Program Files\\Microsoft SQL Server\\MSSQL??.MSSQL\\Log\\ERRORLOG";
    public IEnumerable<string> SupportedExtensions => new[] { ".log", ".txt", "" };
    public int Priority => 550;

    // 2024-01-15 10:30:45.12 spid51      Message text
    private static readonly Regex Pattern = new(
        @"^(?<ts>\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}\.\d{1,3})\s+(?<spid>\S+)\s{2,}(?<msg>.+)$",
        RegexOptions.Compiled);

    private static readonly Regex ErrorInMsg = new(
        @"\b(error|fail(?:ed|ure)?|denied|corrupt|fatal|deadlock|timeout)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex WarnInMsg = new(
        @"\b(warn(?:ing)?|deprecated|low|expir(?:ed|ing))\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly string[] TimestampFormats =
        new[] { "yyyy-MM-dd HH:mm:ss.ff", "yyyy-MM-dd HH:mm:ss.f", "yyyy-MM-dd HH:mm:ss.fff" };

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
                yield return new LogEntry
                {
                    Id = id++, LineNumber = lineNum, SourceFile = sourceFile, RawLine = line,
                    Message = line,
                };
                continue;
            }

            DateTime? ts = null;
            if (DateTime.TryParseExact(m.Groups["ts"].Value, TimestampFormats,
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
                ts = dt;

            var msg = m.Groups["msg"].Value;
            var level = ErrorInMsg.IsMatch(msg) ? LogLevel.Error
                      : WarnInMsg.IsMatch(msg)  ? LogLevel.Warning
                      : LogLevel.Info;

            yield return new LogEntry
            {
                Id = id++, LineNumber = lineNum, SourceFile = sourceFile, RawLine = line,
                Timestamp = ts, Level = level, Message = msg,
                Category  = m.Groups["spid"].Value,
            };
        }
    }
}
