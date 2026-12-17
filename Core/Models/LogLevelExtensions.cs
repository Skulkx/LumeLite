namespace LumeLite.Core.Models;

/// <summary>
/// Severity comparisons for <see cref="LogLevel"/>.
/// Do not use ordinal comparisons (<c>&gt;= LogLevel.Error</c>) directly:
/// <see cref="LogLevel.Unknown"/> is declared last and would match them.
/// </summary>
public static class LogLevelExtensions
{
    public static bool IsAtLeastError(this LogLevel level)
        => level is LogLevel.Error or LogLevel.Critical;

    public static bool IsWarningOrWorse(this LogLevel level)
        => level is LogLevel.Warning or LogLevel.Error or LogLevel.Critical;
}
