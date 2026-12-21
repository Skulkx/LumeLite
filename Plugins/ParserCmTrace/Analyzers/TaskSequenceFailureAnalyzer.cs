using System.Text;
using LumeLite.Core.Interfaces;
using LumeLite.Core.Models;
using LumeLite.Core.Storage;

namespace LumeLite.Plugins.Analyzers;

/// <summary>
/// Turns a failed task sequence into one finding per smsts.log: the final failure marker, the
/// last action that was started, the first error after that action and the decoded exit code.
/// The individual error lines stay available through the related entries instead of becoming
/// separate findings.
/// </summary>
public sealed class TaskSequenceFailureAnalyzer : CmTraceAnalyzerBase
{
    public override string Name => "Task Sequence Failures";

    private static readonly string[] ExitCodeWords =
    [
        "exit code",
        "return code",
        "error code",
        "exit status",
        "completed with error",
        "exited with",
    ];

    private static readonly AsciiPattern[] ExitCodeNeedles = Compile(ExitCodeWords);

    private readonly Dictionary<int, RunState> _runs = new();
    private LogScanContext? _ctx;

    private sealed class RunState
    {
        public int?  ActionOrderIndex;
        public long? ActionId;

        public int?  ActionErrorOrderIndex;
        public long? ActionErrorId;

        public int?  RunErrorOrderIndex;
        public long? RunErrorId;

        public ExitCodeExplanation? CodeExplanation;
        public int?                 CodeOrderIndex;
        public long?                CodeId;

        public Failure? Failure;
    }

    private sealed record Failure(
        int FinalOrderIndex, long FinalId, int FinalLineNumber,
        int? ActionOrderIndex, long? ActionId,
        int? ErrorOrderIndex, long? ErrorId,
        ExitCodeExplanation? Explanation, int? CodeOrderIndex, long? CodeId);

    public override void OnRecord(in LogRecord rec, ReadOnlySpan<byte> raw, ReadOnlySpan<byte> message,
                         LogScanContext ctx, int orderIndex)
    {
        _ctx = ctx;
        if (!IsCmTrace(ctx, orderIndex)) return;
        if (KindAt(ctx, orderIndex) != CmTraceLogKind.TaskSequence) return;

        var slice = ctx.SliceAt(orderIndex);
        if (!_runs.TryGetValue(slice.SliceIndex, out RunState? state))
            _runs[slice.SliceIndex] = state = new RunState();

        string? msg = null;

        if (RawOrOverflowMayContain(rec, raw, TaskSequenceSignals.FinalFailureNeedles))
        {
            msg = ctx.MessageString(orderIndex);
            if (TaskSequenceSignals.IsFinalFailure(msg))
            {
                if (state.Failure is null)
                    CaptureFailure(state, ctx, orderIndex, in rec, msg);
                return;
            }
        }

        if (state.Failure is not null) return;

        bool isError = ((LogLevel)rec.Level).IsAtLeastError();
        long id = ctx.RowRefAt(orderIndex);

        if (!isError && RawOrOverflowMayContain(rec, raw, TaskSequenceSignals.ActionNeedles))
        {
            msg ??= ctx.MessageString(orderIndex);
            if (TaskSequenceSignals.IsActionStart(msg))
            {
                state.ActionOrderIndex = orderIndex;
                state.ActionId         = id;
                state.ActionErrorOrderIndex = null;
                state.ActionErrorId         = null;
                state.CodeExplanation = null;
                state.CodeOrderIndex  = null;
                state.CodeId          = null;
            }
        }

        if (isError)
        {
            if (state.ActionOrderIndex is not null)
            {
                if (state.ActionErrorOrderIndex is null)
                {
                    state.ActionErrorOrderIndex = orderIndex;
                    state.ActionErrorId         = id;
                }
            }
            else if (state.RunErrorOrderIndex is null)
            {
                state.RunErrorOrderIndex = orderIndex;
                state.RunErrorId         = id;
            }
        }

        if (RawOrOverflowMayContain(rec, raw, ExitCodeNeedles))
        {
            msg ??= ctx.MessageString(orderIndex);
            if (ExitCodeDiagnosis.TryExtractExplanation(msg, out var explanation)
                && !explanation.Succeeded)
            {
                state.CodeExplanation = explanation;
                state.CodeOrderIndex  = orderIndex;
                state.CodeId          = id;
            }
        }
    }

    private void CaptureFailure(RunState state, LogScanContext ctx, int orderIndex,
                                in LogRecord rec, string message)
    {
        ExitCodeExplanation? explanation = null;
        int?  codeOrder = null;
        long? codeId    = null;

        if (ExitCodeDiagnosis.TryExtractExplanation(message, out var finalExplanation)
            && !finalExplanation.Succeeded)
        {
            explanation = finalExplanation;
            codeOrder   = orderIndex;
            codeId      = ctx.RowRefAt(orderIndex);
        }
        else if (state.CodeExplanation is not null)
        {
            explanation = state.CodeExplanation;
            codeOrder   = state.CodeOrderIndex;
            codeId      = state.CodeId;
        }

        int?  errorOrder = state.ActionErrorOrderIndex ?? state.RunErrorOrderIndex;
        long? errorId    = state.ActionErrorId ?? state.RunErrorId;

        state.Failure = new Failure(
            orderIndex, ctx.RowRefAt(orderIndex), rec.LineNumber,
            state.ActionOrderIndex, state.ActionId,
            errorOrder, errorId,
            explanation, codeOrder, codeId);
    }

    public override IEnumerable<AnalysisResult> Finish()
    {
        if (_ctx is null) yield break;

        LogScanContext ctx = _ctx;
        foreach (var (_, state) in _runs.OrderBy(kv => kv.Key))
        {
            if (state.Failure is not { } failure) continue;

            string finalMessage = ctx.MessageString(failure.FinalOrderIndex);
            var parts = new List<string>
            {
                $"The task sequence ended with \"{Truncate(finalMessage, 160)}\" " +
                $"(line {failure.FinalLineNumber}).",
            };

            if (failure.ActionOrderIndex is { } actionIndex)
            {
                string action = ctx.MessageString(actionIndex);
                parts.Add($"Last action: \"{Truncate(action, 160)}\".");
            }

            if (failure.ErrorOrderIndex is { } errorIndex
                && errorIndex != failure.ActionOrderIndex)
            {
                string error = ctx.MessageString(errorIndex);
                parts.Add($"First error: \"{Truncate(error, 160)}\".");
            }

            if (failure.Explanation is { } explanation)
                parts.Add(explanation.Summary);

            var related = new List<long>(4);
            AddUnique(related, failure.CodeId);
            AddUnique(related, failure.ErrorId);
            AddUnique(related, failure.ActionId);
            AddUnique(related, failure.FinalId);

            string title = failure.Explanation is { } code
                ? $"Task sequence failed ({code.CodeText})"
                : "Task sequence failed";

            string fix = failure.Explanation?.Suggestion
                ?? "Inspect the last action and the first error before the failure marker; " +
                   "verify package content, command line and exit code.";

            yield return Finding(title, string.Join(" ", parts), fix,
                                 LogLevel.Critical, related);
        }
    }

    private static void AddUnique(List<long> ids, long? id)
    {
        if (id is { } value && !ids.Contains(value)) ids.Add(value);
    }

    private static AsciiPattern[] Compile(string[] phrases)
    {
        var patterns = new AsciiPattern[phrases.Length];
        for (int i = 0; i < phrases.Length; i++)
            patterns[i] = new AsciiPattern(Encoding.UTF8.GetBytes(phrases[i]));
        return patterns;
    }
}
