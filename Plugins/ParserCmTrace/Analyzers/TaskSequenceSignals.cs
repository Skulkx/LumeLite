using System.Text;
using LumeLite.Core.Storage;

namespace LumeLite.Plugins.Analyzers;

/// <summary>
/// Shared message signatures of ConfigMgr task sequence logs (smsts.log). Kept in one place so
/// the failure summary and the stall/reboot analyzer agree on what marks an action start and
/// what marks the end of a failed task sequence.
/// </summary>
internal static class TaskSequenceSignals
{
    public static readonly string[] FinalFailurePhrases =
    [
        "failed to run task sequence",
        "task sequence execution failed",
        "the task sequence has failed",
        "task sequence failed",
        "failed to execute task sequence",
    ];

    public static readonly string[] ActionPhrases =
    [
        "executing command line",
        "running command line",
        "executing program",
        "executing step",
        "executing action",
        "installing application",
    ];

    public static readonly AsciiPattern[] FinalFailureNeedles = Compile(FinalFailurePhrases);
    public static readonly AsciiPattern[] ActionNeedles = Compile(ActionPhrases);

    public static bool IsFinalFailure(string message)
        => ContainsAny(message, FinalFailurePhrases);

    public static bool IsActionStart(string message)
        => ContainsAny(message, ActionPhrases);

    public static bool ContainsAny(string text, string[] phrases)
    {
        foreach (string phrase in phrases)
            if (text.Contains(phrase, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private static AsciiPattern[] Compile(string[] phrases)
    {
        var patterns = new AsciiPattern[phrases.Length];
        for (int i = 0; i < phrases.Length; i++)
            patterns[i] = new AsciiPattern(Encoding.UTF8.GetBytes(phrases[i]));
        return patterns;
    }
}
