namespace LumeLite.Core.Metrics;

/// <summary>
/// Turns a file into a <see cref="MetricSource"/>. Separate from <c>ILogParser</c> because
/// the two produce different shapes of data: a parser yields text lines, a reader yields
/// numeric series, and forcing metrics through the parser interface is what made the old
/// PerfMon parser flatten every counter into an unreadable text summary.
/// </summary>
public interface IMetricReader
{
    /// <summary>Cheap check on the file's first line — must not throw for a missing file.</summary>
    bool CanRead(string path);

    /// <summary>
    /// Reads the file, or returns null with a message fit for the status bar. Never throws
    /// for bad content: a malformed file is an ordinary outcome here, not an exception.
    /// </summary>
    MetricSource? TryRead(string path, out string? error);
}
