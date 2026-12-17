using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using LumeLite.Core.Interfaces;
using LumeLite.Core.Models;

namespace LumeLite.Plugins.Parsers;

/// <summary>
/// Parses Docker container runtime log format and Kubernetes pod logs.
/// Fields: log (message), stream (stdout/stderr), time (RFC3339Nano timestamp).
/// </summary>
public class DockerJsonParser : ILogParser
{
    public string Name => "Docker/Kubernetes JSON";
    public string Description => "Docker container runtime log format and Kubernetes pod logs. "
        + "Fields: log (message), stream (stdout/stderr), time (RFC3339Nano timestamp).";
    public IEnumerable<string> SupportedExtensions => new[] { ".json", ".log" };
    public int Priority => 900;

    private static readonly Regex LevelKeyword = new(
        @"\b(TRACE|DEBUG|INFO|WARN(?:ING)?|ERROR|FATAL|CRIT(?:ICAL)?)\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public bool CanParse(string[] firstLines)
        => firstLines.Where(l => !string.IsNullOrWhiteSpace(l)).Take(3)
                     .Any(IsDockerLine);

    private static bool IsDockerLine(string line)
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return false;
            return root.TryGetProperty("log", out _)
                && root.TryGetProperty("stream", out _)
                && root.TryGetProperty("time", out _);
        }
        catch (JsonException) { return false; }
    }

    public IEnumerable<LogEntry> Parse(IEnumerable<string> lines, string sourceFile)
    {
        long id = 0;
        int lineNum = 0;

        foreach (var line in lines)
        {
            lineNum++;
            if (string.IsNullOrWhiteSpace(line) || !line.TrimStart().StartsWith('{')) continue;

            LogEntry entry;
            try
            {
                using var doc = JsonDocument.Parse(line);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object) throw new JsonException("Expected a JSON object.");

                var logText = root.TryGetProperty("log", out var lv) && lv.ValueKind == JsonValueKind.String
                    ? lv.GetString()!.TrimEnd('\n', '\r') : line;
                var stream = root.TryGetProperty("stream", out var sv) && sv.ValueKind == JsonValueKind.String
                    ? sv.GetString()! : "stdout";
                var timeStr = root.TryGetProperty("time", out var tv) && tv.ValueKind == JsonValueKind.String
                    ? tv.GetString() : null;

                DateTime? ts = null;
                if (timeStr != null && DateTime.TryParse(timeStr, null, DateTimeStyles.RoundtripKind, out var dt))
                    ts = dt;

                var level = stream == "stderr" ? LogLevel.Error : LogLevel.Info;
                var levelMatch = LevelKeyword.Match(logText);
                if (levelMatch.Success)
                    level = LogLevelText.Parse(levelMatch.Value);

                entry = new LogEntry
                {
                    Id = id++, LineNumber = lineNum, SourceFile = sourceFile, RawLine = line,
                    Timestamp = ts, Level = level,
                    Message   = logText,
                    Category  = stream,
                };
            }
            catch (JsonException)
            {
                entry = new LogEntry
                {
                    Id = id++, LineNumber = lineNum, SourceFile = sourceFile, RawLine = line,
                    Message = line,
                };
            }

            yield return entry;
        }
    }
}
