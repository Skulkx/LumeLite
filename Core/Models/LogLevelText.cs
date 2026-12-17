namespace LumeLite.Core.Models;

/// <summary>Canonical mapping from textual log level names to <see cref="LogLevel"/>.</summary>
public static class LogLevelText
{
    public static LogLevel Parse(string raw) => raw.ToUpperInvariant() switch
    {
        "TRACE" or "VERBOSE" => LogLevel.Trace,
        "DEBUG" => LogLevel.Debug,
        "INFO" or "INFORMATION" => LogLevel.Info,
        "WARN" or "WARNING" => LogLevel.Warning,
        "ERROR" or "ERR" => LogLevel.Error,
        "CRIT" or "CRITICAL" or "FATAL" => LogLevel.Critical,
        _ => LogLevel.Unknown
    };
}
