namespace LumeLite.Core.Models;

public enum LogLevel { Trace, Debug, Info, Warning, Error, Critical, Unknown }

public class LogEntry
{
    public long Id { get; set; }
    public DateTime? Timestamp { get; set; }
    public LogLevel Level { get; set; } = LogLevel.Unknown;
    public string Message { get; set; } = string.Empty;
    public string? Source { get; set; }
    public string? Category { get; set; }
    public string? ProcessId { get; set; }
    public string? ThreadId { get; set; }
    public string RawLine { get; set; } = string.Empty;
    public int LineNumber { get; set; }
    public string SourceFile { get; set; } = string.Empty;
    public string SourceFileName => System.IO.Path.GetFileName(SourceFile);

    /// <summary>
    /// Colour assigned to the file this entry came from, carried on the entry so the row
    /// marker is a plain binding. Resolving it in the view instead meant a lookup against
    /// the source list for every visible row on every redraw — and it depended on a
    /// collection whose reference never changes, so the binding never re-evaluated.
    /// </summary>
    public string SourceColorHex { get; set; } = string.Empty;

    // Set by MainViewModel when ≥2 timeline ranges are active; marks the first
    // entry of each range so the ListView can show a visual block separator.
    public bool IsTimelineBlockStart { get; set; }
}
