using System.Text;
using LumeLite.Core.Interfaces;
using LumeLite.Core.Models;
using LumeLite.Core.Storage;

namespace LumeLite.Plugins.Analyzers;

/// <summary>
/// Produces one finding per Intune Win32 app instead of one per log line: installation failed
/// or timed out, installed but not detected, detection failed, or requirement rule not met.
/// </summary>
public sealed class IntuneAppResultAnalyzer : CmTraceAnalyzerBase
{
    public override string Name => "Intune App Results";

    private enum InstallOutcome { None, Succeeded, Failed, TimedOut }

    private static readonly string[] AppLogStems =
        ["IntuneManagementExtension", "AppWorkload", "AppEnforce", "AppDiscovery", "AppActionProcessor"];

    private static readonly string[] PrefilterWords =
    [
        "app id", "application id", "with id", "appid", "applicationid", "app name", "application name",
        "display name", "command line", "install command", "installation command", "install",
        "detection", "detected", "detect", "requirement", "applicab", "exit code", "error code",
        "exited", "failed", "fail", "timeout", "timed out", "0x87d",
    ];

    private static readonly AsciiPattern[] PrefilterNeedles = Compile(PrefilterWords);

    private static readonly string[] CommandPhrases =
        ["command line:", "command line =", "install command:", "installation command:"];

    private static readonly string[] InstallationTimeoutPhrases =
    [
        "install timed out", "installation timed out", "timed out installing",
        "timeout installing", "install timeout", "installation timeout",
    ];

    private static readonly string[] InstallSuccessPhrases =
    [
        "installation succeeded", "installation completed successfully",
        "install completed successfully", "install succeeded", "installed successfully",
        "install completed with exit code 0",
    ];

    private static readonly string[] InstallFailurePhrases =
    [
        "install failed", "failed to install", "installation failed", "installation did not complete",
        "install error", "enforcement failed", "failed to enforce", "could not install",
        "unable to install",
    ];

    private static readonly string[] RequirementNotMetPhrases =
    [
        "requirement rule not met", "requirements not met", "requirement not met",
        "requirements rule failed", "requirement rule failed", "not applicable",
        "application is not applicable", "applicability check failed",
        "does not meet the requirement", "failed requirement",
    ];

    private static readonly string[] DetectionFailurePhrases =
    [
        "detection failed", "failed to detect", "not detected", "detection rule failed",
        "detection script failed", "application was not detected", "app not detected",
        "unable to detect", "detection returned false", "detection returned no match",
        "detection did not match",
    ];

    private static readonly string[] DetectionSuccessPhrases =
    [
        "detection succeeded", "detected successfully", "application detected", "app detected",
        "detection rule matched", "matched detection rule", "detection completed successfully",
    ];

    private static readonly string[] ScriptOrRuleContext =
    [
        "detection script", "requirement script", "detection rule", "requirement rule",
        "scriptrunner", "powershell", "cmdlet",
    ];

    private sealed class AppState
    {
        public string  Key = string.Empty;
        public string? AppId;
        public string? AppName;

        public InstallOutcome     Outcome = InstallOutcome.None;
        public long?              OutcomeId;
        public string?            OutcomeMessage;
        public ExitCodeExplanation? FailureExplanation;

        public bool?              DetectionOk;
        public long?              DetectionId;
        public string?            DetectionMessage;
        public ExitCodeExplanation? DetectionExplanation;

        public bool               RequirementNotMet;
        public long?              RequirementId;
        public string?            RequirementMessage;

        public string?            InstallCommand;
        public long?              CommandId;
    }

    private readonly Dictionary<string, AppState> _apps = new(StringComparer.Ordinal);
    private readonly Dictionary<int, string> _currentAppKeyBySlice = new();

    public override void OnRecord(in LogRecord rec, ReadOnlySpan<byte> raw, ReadOnlySpan<byte> message,
                                  LogScanContext ctx, int orderIndex)
    {
        if (!IsCmTrace(ctx, orderIndex)) return;
        if (KindAt(ctx, orderIndex) != CmTraceLogKind.IntuneManagementExtension) return;
        if (!IntuneSignals.StemMatches(FileStemAt(ctx, orderIndex), AppLogStems)) return;
        if (!RawOrOverflowMayContain(rec, raw, PrefilterNeedles)) return;

        string msg = ctx.MessageString(orderIndex);
        long id = ctx.RowRefAt(orderIndex);
        AppState state = ResolveApp(ctx, orderIndex, msg);
        ApplyEvents(state, id, msg);
    }

    public override IEnumerable<AnalysisResult> Finish()
    {
        foreach (AppState state in _apps.Values.OrderBy(a => a.Key, StringComparer.Ordinal))
        {
            AnalysisResult? finding = BuildFinding(state);
            if (finding is not null) yield return finding;
        }
    }

    private AppState ResolveApp(LogScanContext ctx, int orderIndex, string message)
    {
        var slice = ctx.SliceAt(orderIndex);
        string? id = IntuneSignals.ExtractAppId(message);
        string? name = IntuneSignals.ExtractAppName(message);

        _currentAppKeyBySlice.TryGetValue(slice.SliceIndex, out string? currentKey);

        if (id is not null)
        {
            string key = "id:" + id.ToLowerInvariant();
            var state = GetOrCreate(key, id, null);
            if (name is not null) state.AppName = name;
            _currentAppKeyBySlice[slice.SliceIndex] = key;
            return state;
        }

        if (name is not null)
        {
            if (currentKey is not null && _apps.TryGetValue(currentKey, out AppState? current))
            {
                if (string.IsNullOrEmpty(current.AppName))
                {
                    current.AppName = name;
                    return current;
                }
                if (string.Equals(current.AppName, name, StringComparison.OrdinalIgnoreCase))
                    return current;
            }

            string key = "name:" + name.ToLowerInvariant();
            var state = GetOrCreate(key, null, name);
            _currentAppKeyBySlice[slice.SliceIndex] = key;
            return state;
        }

        if (currentKey is not null && _apps.TryGetValue(currentKey, out AppState? currentState))
            return currentState;

        string fallbackKey = "slice:" + slice.SliceIndex;
        if (!_apps.TryGetValue(fallbackKey, out AppState? fallback))
            _apps[fallbackKey] = fallback = new AppState { Key = fallbackKey };
        return fallback;
    }

    private AppState GetOrCreate(string key, string? id, string? name)
    {
        if (!_apps.TryGetValue(key, out AppState? state))
        {
            state = new AppState { Key = key, AppId = id, AppName = name };
            _apps[key] = state;
        }
        else
        {
            if (id is not null) state.AppId = id;
            if (name is not null) state.AppName = name;
        }
        return state;
    }

    private static void ApplyEvents(AppState state, long id, string message)
    {
        if (ContainsAny(message, CommandPhrases))
        {
            state.InstallCommand = message;
            state.CommandId = id;
        }

        if (ContainsAny(message, RequirementNotMetPhrases))
        {
            state.RequirementNotMet = true;
            state.RequirementId = id;
            state.RequirementMessage = message;
        }

        bool explanationFound = ExitCodeDiagnosis.TryExtractExplanation(message, out var explanation);
        bool ruleOrScriptContext = ContainsAny(message, ScriptOrRuleContext);

        bool detectionFailure =
            ContainsAny(message, DetectionFailurePhrases)
            || (explanationFound && explanation.Code == 0x87D1041C)
            || (ContainsIgnoreCase(message, "detection")
                && ContainsAny(message, ["script", "rule", "exited", "returned", "exit code"])
                && explanationFound && !explanation.Succeeded);

        if (detectionFailure)
        {
            state.DetectionOk = false;
            state.DetectionId = id;
            state.DetectionMessage = message;
            if (explanationFound) state.DetectionExplanation = explanation;
        }
        else if (ContainsAny(message, DetectionSuccessPhrases))
        {
            state.DetectionOk = true;
            state.DetectionId = null;
            state.DetectionMessage = null;
            state.DetectionExplanation = null;
        }

        if (ruleOrScriptContext)
        {
            // Exit codes and success/failure words on script lines belong to detection or
            // requirement evaluation, not to the installer process.
            if (!detectionFailure && ContainsIgnoreCase(message, "requirement")
                && explanationFound && !explanation.Succeeded)
            {
                state.RequirementNotMet = true;
                state.RequirementId = id;
                state.RequirementMessage = message;
            }
            return;
        }

        if (ContainsAny(message, InstallationTimeoutPhrases)
            || (ContainsIgnoreCase(message, "timeout") && ContainsIgnoreCase(message, "install")))
        {
            state.Outcome = InstallOutcome.TimedOut;
            state.OutcomeId = id;
            state.OutcomeMessage = message;
            state.FailureExplanation = null;
            return;
        }

        bool uninstall = ContainsIgnoreCase(message, "uninstall");

        if (!uninstall
            && (ContainsAny(message, InstallSuccessPhrases)
                || (explanationFound && explanation.Succeeded && explanation.Code == 0
                    && ContainsIgnoreCase(message, "install"))))
        {
            state.Outcome = InstallOutcome.Succeeded;
            state.OutcomeId = id;
            state.OutcomeMessage = message;
            state.FailureExplanation = null;
            return;
        }

        bool installFailure =
            !detectionFailure
            && !uninstall
            && (ContainsAny(message, InstallFailurePhrases)
                || (explanationFound && !explanation.Succeeded
                    && !(ContainsIgnoreCase(message, "requirement"))));

        if (installFailure)
        {
            state.Outcome = InstallOutcome.Failed;
            state.OutcomeId = id;
            state.OutcomeMessage = message;
            state.FailureExplanation = explanationFound && !explanation.Succeeded ? explanation : null;
        }
    }

    private AnalysisResult? BuildFinding(AppState state)
    {
        string titleLabel = Truncate(ShortLabel(state), 70);
        string fullLabel  = FullLabel(state);

        if (state.Outcome is InstallOutcome.Failed or InstallOutcome.TimedOut)
        {
            bool timedOut = state.Outcome == InstallOutcome.TimedOut;
            var parts = new List<string>
            {
                $"App {fullLabel}: {(timedOut ? "installation timed out" : "installation failed")}: " +
                $"\"{Truncate(state.OutcomeMessage ?? string.Empty, 180)}\".",
            };

            if (!timedOut && state.FailureExplanation is { } explanation)
                parts.Add(explanation.Summary);
            if (!string.IsNullOrWhiteSpace(state.InstallCommand))
                parts.Add($"Command: \"{Truncate(state.InstallCommand, 160)}\".");

            string title = timedOut
                ? $"Intune app install timed out: {titleLabel}"
                : state.FailureExplanation is { } code
                    ? $"Intune app install failed: {titleLabel} ({code.CodeText})"
                    : $"Intune app install failed: {titleLabel}";

            string fix = timedOut
                ? "Check whether the installer hangs or waits for input; shorten the " +
                  "installation or increase the app install timeout."
                : state.FailureExplanation?.Suggestion
                  ?? "Check the installer command line, exit code and AppWorkload/AppEnforce log " +
                     "around the failure.";

            var related = new List<long>(2);
            AddUnique(related, state.OutcomeId);
            AddUnique(related, state.CommandId);
            return Finding(title, string.Join(" ", parts), fix, LogLevel.Error, related);
        }

        if (state.Outcome == InstallOutcome.Succeeded && state.DetectionOk == false)
        {
            var parts = new List<string>
            {
                $"App {fullLabel}: the installer completed successfully, but the detection rule " +
                $"did not detect the application afterwards: " +
                $"\"{Truncate(state.DetectionMessage ?? string.Empty, 180)}\".",
            };
            if (state.DetectionExplanation is { } explanation) parts.Add(explanation.Summary);

            var related = new List<long>(3);
            AddUnique(related, state.DetectionId);
            AddUnique(related, state.OutcomeId);
            AddUnique(related, state.CommandId);

            return Finding($"Intune app installed but not detected: {titleLabel}",
                string.Join(" ", parts),
                "The installer succeeded; correct the detection rule (file/registry/MSI/script) " +
                "so it matches what the package actually creates.",
                LogLevel.Error, related);
        }

        if (state.RequirementNotMet)
        {
            var related = new List<long>(1);
            AddUnique(related, state.RequirementId);
            return Finding($"Intune app not applicable: {titleLabel}",
                $"App {fullLabel}: the requirement rule was not met, so Intune did not install " +
                $"the application: \"{Truncate(state.RequirementMessage ?? string.Empty, 180)}\".",
                "Review the requirement rules; the rule prevented installation on this device.",
                LogLevel.Info, related);
        }

        if (state.DetectionOk == false)
        {
            var parts = new List<string>
            {
                $"App {fullLabel}: the detection rule reported the application as not detected: " +
                $"\"{Truncate(state.DetectionMessage ?? string.Empty, 180)}\".",
            };
            if (state.DetectionExplanation is { } explanation) parts.Add(explanation.Summary);

            var related = new List<long>(2);
            AddUnique(related, state.DetectionId);
            AddUnique(related, state.CommandId);
            return Finding($"Intune app detection failed: {titleLabel}",
                string.Join(" ", parts),
                "Check the detection rule/script and its exit code; test the rule against the " +
                "installed app and review AppWorkload.log.",
                LogLevel.Error, related);
        }

        return null;
    }

    private static string ShortLabel(AppState state)
    {
        if (!string.IsNullOrWhiteSpace(state.AppName)) return state.AppName;
        if (!string.IsNullOrWhiteSpace(state.AppId)) return state.AppId;
        return "Unknown app";
    }

    private static string FullLabel(AppState state)
    {
        if (!string.IsNullOrWhiteSpace(state.AppName) && !string.IsNullOrWhiteSpace(state.AppId))
            return $"{state.AppName} ({state.AppId})";
        if (!string.IsNullOrWhiteSpace(state.AppId)) return state.AppId;
        if (!string.IsNullOrWhiteSpace(state.AppName)) return state.AppName;
        return "Unknown app";
    }

    private static void AddUnique(List<long> ids, long? id)
    {
        if (id is { } value && !ids.Contains(value)) ids.Add(value);
    }

    private static AsciiPattern[] Compile(string[] words)
    {
        var patterns = new AsciiPattern[words.Length];
        for (int i = 0; i < words.Length; i++)
            patterns[i] = new AsciiPattern(Encoding.UTF8.GetBytes(words[i]));
        return patterns;
    }
}
