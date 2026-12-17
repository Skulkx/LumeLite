using System.Diagnostics.Eventing.Reader;
using LumeLite.Core.Interfaces;
using LumeLite.Core.Models;

namespace LumeLite.Plugins.Parsers;

public class EvtxLogParser : ILogParser
{
    public string Name => "Windows Event Log (EVTX)";
    public string Description => "Windows Event Log binary files (.evtx) read via EventLogReader. "
        + "Loads System/Application/Security logs for hardware and driver diagnostics.";
    public IEnumerable<string> SupportedExtensions => new[] { ".evtx" };
    public int Priority => 1000;
    public bool RequiresFilePath => true;

    public bool CanParse(string[] firstLines) => true;

    public IEnumerable<LogEntry> Parse(IEnumerable<string> lines, string sourceFile)
        => throw new NotSupportedException("EvtxLogParser requires a file path. Use ParseFile() instead.");

    public IEnumerable<LogEntry> ParseFile(string filePath)
    {
        long id = 0;
        using var reader = new EventLogReader(filePath, PathType.FilePath);
        EventRecord? record;
        while ((record = reader.ReadEvent()) != null)
        {
            using (record)
            {
                string msg;
                try   { msg = record.FormatDescription() ?? $"Event {record.Id}"; }
                catch (Exception) { msg = $"Event {record.Id} (description unavailable — provider not installed)"; }

                string levelDisplay;
                try   { levelDisplay = record.LevelDisplayName ?? "?"; }
                catch (Exception) { levelDisplay = "?"; }

                string providerName;
                try   { providerName = record.ProviderName ?? ""; }
                catch (Exception) { providerName = ""; }

                string logName;
                try   { logName = record.LogName ?? ""; }
                catch (Exception) { logName = ""; }

                var level = MapLevel((int?)record.Level);
                var raw = $"{record.TimeCreated:O} [{levelDisplay}] "
                        + $"{providerName} ({logName}) EventId={record.Id}: {msg}";

                var currentId = id++;
                yield return new LogEntry
                {
                    Id         = currentId,
                    Timestamp  = record.TimeCreated,
                    Level      = level,
                    Message    = $"[{record.Id}] {msg}",
                    Category   = providerName,
                    Source     = logName,
                    ProcessId  = record.ProcessId?.ToString(),
                    ThreadId   = record.ThreadId?.ToString(),
                    RawLine    = raw,
                    LineNumber = (int)currentId,
                    SourceFile = filePath,
                };
            }
        }
    }

    public static LogLevel MapLevel(int? windowsLevel) => windowsLevel switch
    {
        1 => LogLevel.Critical,
        2 => LogLevel.Error,
        3 => LogLevel.Warning,
        4 => LogLevel.Info,
        5 => LogLevel.Debug,
        _ => LogLevel.Unknown
    };
}
