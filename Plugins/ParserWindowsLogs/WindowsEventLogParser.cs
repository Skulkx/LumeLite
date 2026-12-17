using System.Text.RegularExpressions;
using LumeLite.Core.Interfaces;
using LumeLite.Core.Models;

namespace LumeLite.Plugins.Parsers;

public class WindowsEventLogParser : ILogParser
{
    public string Name => "Windows Event Log";
    public string Description => "Windows Event Log text/CSV export";
    public IEnumerable<string> SupportedExtensions => new[] { ".txt", ".csv", ".log" };
    public int Priority => 350;

    private static readonly Regex WevtPattern = new(
        @"^(?<ts>\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2})\s+(?<level>Error|Warning|Information|Critical|Verbose)\s+(?<source>[^\s]+)\s+(?<id>\d+)\s+(?<msg>.*)$",
        RegexOptions.Compiled);

    private static readonly Regex CsvHeaderPattern = new(@"TimeCreated.*LevelDisplayName.*Message", RegexOptions.Compiled);

    public bool CanParse(string[] firstLines) => firstLines.Any(l => WevtPattern.IsMatch(l) || CsvHeaderPattern.IsMatch(l));

    public IEnumerable<LogEntry> Parse(IEnumerable<string> lines, string sourceFile)
    {
        long id = 0; int lineNum = 0;
        foreach (var line in lines)
        {
            lineNum++;
            if (string.IsNullOrWhiteSpace(line)) continue;
            var m = WevtPattern.Match(line);
            if (!m.Success) { yield return new LogEntry { Id = id++, RawLine = line, LineNumber = lineNum, SourceFile = sourceFile, Message = line }; continue; }
            DateTime.TryParse(m.Groups["ts"].Value, out var dt);
            yield return new LogEntry { Id = id++, RawLine = line, LineNumber = lineNum, SourceFile = sourceFile, Timestamp = dt == default ? null : dt, Level = LogLevelText.Parse(m.Groups["level"].Value), Message = m.Groups["msg"].Value, Category = m.Groups["source"].Value, Source = m.Groups["id"].Value };
        }
    }
}
