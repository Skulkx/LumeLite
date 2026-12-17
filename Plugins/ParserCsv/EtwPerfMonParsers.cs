using System.Globalization;
using LumeLite.Core.Interfaces;
using LumeLite.Core.Models;

namespace LumeLite.Plugins.Parsers;

/// <summary>
/// Parses ETW (Event Tracing for Windows) data exported to CSV via tracerpt.
/// Run: tracerpt *.etl -o output.csv -of CSV
/// Critical for input-device latency analysis — captures kernel DPC, ISR, HID events at µs resolution.
/// </summary>
public class EtwCsvParser : ILogParser
{
    public string Name => "ETW CSV (tracerpt)";
    public string Description => "ETW/xperf/WPR traces exported to CSV via tracerpt. "
        + "Provides µs-resolution kernel events: DPC, ISR, Thread, HID, GPU for latency diagnosis.";
    public IEnumerable<string> SupportedExtensions => new[] { ".csv", ".log" };
    public int Priority => 950;

    private static readonly HashSet<string> CriticalEvents = new(StringComparer.OrdinalIgnoreCase)
        { "BSOD/Start", "BSOD/End", "BugCheck", "KeBugCheck" };
    private static readonly HashSet<string> ErrorEvents = new(StringComparer.OrdinalIgnoreCase)
        { "PageFault/AccessViolation", "AccessViolation", "LostEvent", "DriverMajorFunctionCall/Fail", "DriverFail" };

    public bool CanParse(string[] firstLines)
        => firstLines.Any(l => l.StartsWith("EventName,Type,TID,Clock-Time", StringComparison.OrdinalIgnoreCase));

    public IEnumerable<LogEntry> Parse(IEnumerable<string> lines, string sourceFile)
    {
        long id = 0;
        int lineNum = 0;
        string[]? headers = null;

        foreach (var line in lines)
        {
            lineNum++;
            if (string.IsNullOrWhiteSpace(line)) continue;

            if (headers == null)
            {
                if (line.StartsWith("EventName", StringComparison.OrdinalIgnoreCase))
                {
                    headers = CsvLine.Split(line);
                    continue;
                }
                continue;
            }

            var parts = CsvLine.Split(line);
            if (parts.Length < 4) continue;

            var eventName = parts[0].Trim('"');
            var tid       = parts.Length > 2 ? parts[2].Trim('"') : null;
            var clockTime = parts.Length > 3 ? parts[3].Trim('"') : null;
            var procName  = headers.Length > 7 && parts.Length > 7 ? parts[7].Trim('"') : null;
            var pid       = headers.Length > 8 && parts.Length > 8 ? parts[8].Trim('"') : null;

            DateTime? ts = null;
            if (!string.IsNullOrEmpty(clockTime))
            {
                if (DateTime.TryParseExact(clockTime,
                        new[] { "MM/dd/yyyy HH:mm:ss.fffffff", "yyyy-MM-dd HH:mm:ss.fffffff",
                                "MM/dd/yyyy HH:mm:ss.fff", "HH:mm:ss.fffffff", "HH:mm:ss.fff" },
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.None, out var dt))
                {
                    ts = dt.Year == 1 ? DateTime.Today.Add(dt.TimeOfDay) : dt;
                }
            }

            var level = CriticalEvents.Contains(eventName) ? LogLevel.Critical
                      : ErrorEvents.Contains(eventName)    ? LogLevel.Error
                      : eventName.EndsWith("/Fail", StringComparison.OrdinalIgnoreCase) ? LogLevel.Warning
                      : LogLevel.Info;

            yield return new LogEntry
            {
                Id = id++, LineNumber = lineNum, SourceFile = sourceFile, RawLine = line,
                Timestamp = ts, Level = level,
                Message   = procName is not null ? $"{eventName} ({procName})" : eventName,
                Category  = eventName,
                ThreadId  = tid,
                ProcessId = pid,
            };
        }
    }
}

