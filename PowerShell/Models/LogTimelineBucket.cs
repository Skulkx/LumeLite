namespace LumeLite.PowerShell.Models;

/// <summary>PowerShell-friendly projection of one <c>TimelineBucket</c> with local times.</summary>
public sealed record LogTimelineBucket(
    DateTime Start,
    DateTime End,
    int Count,
    int ErrorCount,
    int WarningCount,
    int FocusCount = 0,
    int FocusError = 0,
    int FocusWarning = 0,
    int OutsideCount = 0,
    int OutsideError = 0,
    int OutsideWarning = 0);
