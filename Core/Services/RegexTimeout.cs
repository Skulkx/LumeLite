namespace LumeLite.Core.Services;

/// <summary>
/// Shared match timeout for regular expressions compiled from user input (search,
/// highlight rules, PowerShell). Keeps a pathological pattern such as <c>(a+)+$</c>
/// from blocking the UI or cmdlet indefinitely; 250 ms is orders of magnitude longer
/// than any useful match on a log line but far below a perceptible freeze.
/// </summary>
public static class RegexTimeout
{
    public static readonly TimeSpan Default = TimeSpan.FromMilliseconds(250);
}
