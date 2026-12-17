using System.Text.Json;
using LumeLite.Core.Interfaces;
using LumeLite.Core.Models;

namespace LumeLite.Plugins.Parsers;

public class JsonLinesParser : ILogParser
{
    public string Name => "JSON Lines";
    public string Description => "Structured JSON logs, one object per line (JSONL/ndjson). "
        + "Supports Serilog (@t/@l/@m), Bunyan (time/level int/msg), Winston, Docker, generic.";
    public IEnumerable<string> SupportedExtensions => new[] { ".json", ".jsonl", ".ndjson", ".log" };
    public int Priority => 850;

    private static readonly string[] TimestampKeys = new[] { "@t", "timestamp", "time", "ts", "@timestamp", "datetime", "date" };
    private static readonly string[] LevelKeys     = new[] { "@l", "level", "severity", "lvl" };
    private static readonly string[] MessageKeys   = new[] { "@m", "@mt", "message", "msg", "text", "body", "@message" };
    private static readonly string[] CategoryKeys  = new[] { "SourceContext", "category", "logger", "source", "channel" };

    public bool CanParse(string[] firstLines)
        => firstLines.Where(l => !string.IsNullOrWhiteSpace(l))
                     .Take(3)
                     .Any(l => l.TrimStart().StartsWith('{') && IsValidJson(l));

    private static bool IsValidJson(string s)
    {
        try
        {
            using var doc = JsonDocument.Parse(s);
            return doc.RootElement.ValueKind == JsonValueKind.Object;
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
                if (root.ValueKind != JsonValueKind.Object) continue;
                entry = new LogEntry
                {
                    Id        = id++, LineNumber = lineNum, SourceFile = sourceFile, RawLine = line,
                    Timestamp = GetTimestamp(root),
                    Level     = GetLevel(root),
                    Message   = GetString(root, MessageKeys) ?? line,
                    Category  = GetString(root, CategoryKeys),
                };
            }
            catch (JsonException)
            {
                continue; // skip lines that fail JSON parsing entirely
            }
            yield return entry;
        }
    }

    private static DateTime? GetTimestamp(JsonElement root)
    {
        foreach (var key in TimestampKeys)
        {
            if (!root.TryGetProperty(key, out var v)) continue;
            if (v.ValueKind == JsonValueKind.String
                && DateTime.TryParse(v.GetString(), null,
                    System.Globalization.DateTimeStyles.RoundtripKind, out var dt))
                return dt;
            if (v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var epoch))
                return DateTimeOffset.FromUnixTimeMilliseconds(epoch).UtcDateTime;
        }
        return null;
    }

    private static LogLevel GetLevel(JsonElement root)
    {
        foreach (var key in LevelKeys)
        {
            if (!root.TryGetProperty(key, out var v)) continue;
            // Bunyan uses integer levels: 10=trace, 20=debug, 30=info, 40=warn, 50=error, 60=fatal
            if (v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n))
                return n switch { <= 10 => LogLevel.Trace, <= 20 => LogLevel.Debug, <= 30 => LogLevel.Info, <= 40 => LogLevel.Warning, <= 50 => LogLevel.Error, _ => LogLevel.Critical };
            if (v.ValueKind == JsonValueKind.String)
                return LogLevelText.Parse(v.GetString()!);
        }
        return LogLevel.Unknown;
    }

    private static string? GetString(JsonElement root, string[] keys)
    {
        foreach (var key in keys)
            if (root.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String)
                return v.GetString();
        return null;
    }
}
