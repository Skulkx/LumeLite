using System.Text;
using LumeLite.Core.Analyzers;
using LumeLite.Core.Interfaces;
using LumeLite.Core.Models;
using LumeLite.Core.Storage;

namespace LumeLite.Plugins.Analyzers;

/// <summary>
/// Diagnoses errors in Intune detection and requirement scripts separately from app install
/// failures: PowerShell syntax/cmdlet errors, timeouts, access denied, bitness/context issues
/// and non-zero script exits.
/// </summary>
public sealed class IntuneScriptAnalyzer : CmTraceAnalyzerBase
{
    public override string Name => "Intune Script Errors";

    private enum ScriptIssue
    {
        ParseOrCmdletError,
        Timeout,
        AccessDenied,
        ContextMismatch,
        ScriptFailed,
    }

    private static readonly string[] ScriptLogStems =
    [
        "IntuneManagementExtension", "AppWorkload", "AppEnforce", "AppDiscovery",
        "AppActionProcessor", "AgentExecutor",
    ];

    private static readonly string[] PrefilterWords =
    [
        "script", "detection", "requirement", "powershell", "cmdlet", "parsererror",
        "timed out", "timeout", "access", "denied", "0x80070005", "exit code", "exited",
        "32-bit", "64-bit", "sysnative", "syswow64", "wow64", "not recognized",
        "unexpected token", "syntax error", "fail",
    ];

    private static readonly AsciiPattern[] PrefilterNeedles = Compile(PrefilterWords);

    private static readonly string[] ScriptContextWords =
        ["script", "detection", "requirement", "applicab", "powershell", "cmdlet", "parsererror"];

    private static readonly string[] ParseErrorPhrases =
    [
        "parsererror", "is not recognized as the name of a cmdlet", "not recognized as a cmdlet",
        "unexpected token", "missing terminator", "syntax error",
    ];

    private static readonly string[] AccessDeniedPhrases =
        ["access is denied", "access denied", "0x80070005"];

    private static readonly string[] TimeoutFailureWords =
        ["fail", "error", "exceeded", "expired"];

    private static readonly string[] ContextFailureWords =
        ["fail", "error", "not found", "cannot", "unable", "exception", "missing"];

    private static readonly string[] ScriptFailurePhrases =
    [
        "script failed", "failed to run the detection script", "detection script failed",
        "requirement script failed", "failed to execute script", "script returned error",
        "failed to run script",
    ];

    private sealed class Bucket
    {
        public Bucket(SignalCounter counter) => Counter = counter;
        public SignalCounter Counter { get; }
        public List<string> Examples { get; } = new();
    }

    private readonly Dictionary<ScriptIssue, Bucket> _buckets = new();

    public override void OnRecord(in LogRecord rec, ReadOnlySpan<byte> raw, ReadOnlySpan<byte> message,
                                  LogScanContext ctx, int orderIndex)
    {
        if (!IsCmTrace(ctx, orderIndex)) return;
        if (KindAt(ctx, orderIndex) != CmTraceLogKind.IntuneManagementExtension) return;
        if (!IntuneSignals.StemMatches(FileStemAt(ctx, orderIndex), ScriptLogStems)) return;
        if (!RawOrOverflowMayContain(rec, raw, PrefilterNeedles)) return;

        string msg = ctx.MessageString(orderIndex);
        if (!ContainsAny(msg, ScriptContextWords)) return;
        if (!TryClassify(msg, out ScriptIssue issue)) return;

        if (!_buckets.TryGetValue(issue, out Bucket? bucket))
            _buckets[issue] = bucket = new Bucket(new SignalCounter(TitleFor(issue)));

        bucket.Counter.Record(in rec, ctx.RowRefAt(orderIndex));

        if (bucket.Examples.Count < 3)
        {
            string sample = Truncate(msg, 140);
            if (!bucket.Examples.Contains(sample, StringComparer.OrdinalIgnoreCase))
                bucket.Examples.Add(sample);
        }
    }

    public override IEnumerable<AnalysisResult> Finish()
    {
        foreach (ScriptIssue issue in Enum.GetValues<ScriptIssue>())
        {
            if (!_buckets.TryGetValue(issue, out Bucket? bucket)) continue;

            string description = Describe(issue);
            if (bucket.Examples.Count > 0)
                description += " Observed: \"" + string.Join("\"; \"", bucket.Examples) + "\".";

            yield return Finding(TitleFor(issue), description, FixFor(issue),
                                 LogLevel.Error, bucket.Counter);
        }
    }

    private static bool TryClassify(string message, out ScriptIssue issue)
    {
        if (ContainsAny(message, ParseErrorPhrases))
        {
            issue = ScriptIssue.ParseOrCmdletError;
            return true;
        }

        bool timedOut = ContainsIgnoreCase(message, "timed out") && ContainsScriptWord(message);
        bool timeoutError = ContainsIgnoreCase(message, "timeout")
                            && ContainsScriptWord(message)
                            && (ContainsAny(message, TimeoutFailureWords)
                                || ContainsIgnoreCase(message, "script timeout")
                                || ContainsIgnoreCase(message, "execution timeout"));
        if (timedOut || timeoutError)
        {
            issue = ScriptIssue.Timeout;
            return true;
        }

        if (ContainsAny(message, AccessDeniedPhrases))
        {
            issue = ScriptIssue.AccessDenied;
            return true;
        }

        if (ContainsAny(message, ["32-bit", "64-bit", "sysnative", "syswow64", "wow64"])
            && ContainsScriptWord(message)
            && ContainsAny(message, ContextFailureWords))
        {
            issue = ScriptIssue.ContextMismatch;
            return true;
        }

        if (ContainsAny(message, ScriptFailurePhrases)
            || (ExitCodeDiagnosis.TryExtractExplanation(message, out var explanation)
                && !explanation.Succeeded))
        {
            issue = ScriptIssue.ScriptFailed;
            return true;
        }

        issue = default;
        return false;
    }

    private static bool ContainsScriptWord(string message)
        => ContainsIgnoreCase(message, "script")
           || ContainsIgnoreCase(message, "detection")
           || ContainsIgnoreCase(message, "requirement")
           || ContainsIgnoreCase(message, "powershell");

    private static string TitleFor(ScriptIssue issue) => issue switch
    {
        ScriptIssue.ParseOrCmdletError => "Detection/requirement script syntax or cmdlet error",
        ScriptIssue.Timeout             => "Detection/requirement script timed out",
        ScriptIssue.AccessDenied        => "Detection/requirement script access denied",
        ScriptIssue.ContextMismatch     => "Detection/requirement script context error",
        _                               => "Detection/requirement script failed",
    };

    private static string Describe(ScriptIssue issue) => issue switch
    {
        ScriptIssue.ParseOrCmdletError =>
            "The detection or requirement script contains a PowerShell syntax error or calls " +
            "an unknown cmdlet.",
        ScriptIssue.Timeout =>
            "The detection or requirement script did not finish within the configured timeout.",
        ScriptIssue.AccessDenied =>
            "The detection or requirement script was denied access to a resource.",
        ScriptIssue.ContextMismatch =>
            "The detection or requirement script failed due to a 32-bit/64-bit or execution " +
            "context problem.",
        _ =>
            "The detection or requirement script failed with a non-zero exit code or runtime error.",
    };

    private static string FixFor(ScriptIssue issue) => issue switch
    {
        ScriptIssue.ParseOrCmdletError =>
            "Fix the script syntax or cmdlet name; test it in PowerShell with the same " +
            "architecture (32/64-bit) and module availability.",
        ScriptIssue.Timeout =>
            "Shorten or optimize the script, avoid blocking calls/network waits and raise the " +
            "script timeout only if necessary.",
        ScriptIssue.AccessDenied =>
            "Check path/registry permissions available to SYSTEM and the IME process, the " +
            "execution policy and whether the script uses user-profile paths.",
        ScriptIssue.ContextMismatch =>
            "Check the configured PowerShell architecture (32/64-bit) and use " +
            "Sysnative/SysWOW64-aware paths; confirm required modules exist in that host.",
        _ =>
            "Inspect the script output and exit code in AppWorkload.log; ensure detection " +
            "scripts return a clear 0/non-zero result and requirement scripts use the expected exit codes.",
    };

    private static AsciiPattern[] Compile(string[] words)
    {
        var patterns = new AsciiPattern[words.Length];
        for (int i = 0; i < words.Length; i++)
            patterns[i] = new AsciiPattern(Encoding.UTF8.GetBytes(words[i]));
        return patterns;
    }
}
