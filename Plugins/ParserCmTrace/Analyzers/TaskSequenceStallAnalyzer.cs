using System.Text;
using LumeLite.Core.Interfaces;
using LumeLite.Core.Models;
using LumeLite.Core.Storage;

namespace LumeLite.Plugins.Analyzers;

/// <summary>
/// Finds task sequence steps that went silent for longer than a configurable threshold and a
/// log that ends on a pending reboot (for example exit code 3010) without continuation.
/// </summary>
public sealed class TaskSequenceStallAnalyzer : CmTraceAnalyzerBase
{
    public const int DefaultGapMinutes = 5;
    private const int MaxGapsPerSlice = 3;

    private static readonly string[] RebootPhrases =
    [
        "reboot is required",
        "reboot required",
        "requires a reboot",
        "restart is required",
        "restart required",
        "requires a restart",
        "initiating reboot",
        "initiating restart",
        "rebooting computer",
        "restarting computer",
        "system will reboot",
        "computer will restart",
        "action: reboot",
        "reboot pending",
        "restart pending",
        "pending reboot",
    ];

    private static readonly string[] NegativeRebootPhrases =
    [
        "no reboot",
        "not require",
        "does not require",
        "without reboot",
        "suppressreboot",
    ];

    private static readonly string[] RebootPrefilterWords =
    [
        "reboot", "restart", "3010", "1641", "exit code",
    ];

    private static readonly AsciiPattern[] RebootNeedles = Compile(RebootPrefilterWords);

    public TaskSequenceStallAnalyzer(TimeSpan? gapThreshold = null)
    {
        GapThreshold = gapThreshold is { } threshold && threshold > TimeSpan.Zero
            ? threshold
            : TimeSpan.FromMinutes(DefaultGapMinutes);
    }

    public override string Name => "Task Sequence Stalls";
    public TimeSpan GapThreshold { get; }

    private sealed record Gap(
        TimeSpan Duration, int PrevOrderIndex, long PrevId,
        int? ActionOrderIndex, long? ActionId,
        int NextOrderIndex, long NextId,
        DateTime? FromLocal, DateTime? ToLocal);

    private sealed record RebootRequest(int OrderIndex, long Id, int LineNumber);

    private sealed class SliceState
    {
        public long? LastTicks;
        public int LastOrderIndex;
        public long LastId;

        public int?  LastActionOrderIndex;
        public long? LastActionId;

        public readonly List<Gap> Gaps = new();
        public RebootRequest? LastReboot;
    }

    private readonly Dictionary<int, SliceState> _slices = new();
    private LogScanContext? _ctx;

    public override void OnRecord(in LogRecord rec, ReadOnlySpan<byte> raw, ReadOnlySpan<byte> message,
                         LogScanContext ctx, int orderIndex)
    {
        _ctx = ctx;
        if (!IsCmTrace(ctx, orderIndex)) return;
        if (KindAt(ctx, orderIndex) != CmTraceLogKind.TaskSequence) return;

        var slice = ctx.SliceAt(orderIndex);
        if (!_slices.TryGetValue(slice.SliceIndex, out SliceState? state))
            _slices[slice.SliceIndex] = state = new SliceState();

        long id = ctx.RowRefAt(orderIndex);

        // Measure the gap against the state before this record: the relevant action is the
        // one that was running while the log was silent, not a new action starting now.
        if (rec.HasTimestamp)
        {
            if (state.LastTicks is { } previousTicks)
            {
                long delta = rec.TimestampUtcTicks - previousTicks;
                if (delta > GapThreshold.Ticks)
                {
                    var gap = new Gap(
                        TimeSpan.FromTicks(delta),
                        state.LastOrderIndex, state.LastId,
                        state.LastActionOrderIndex, state.LastActionId,
                        orderIndex, id,
                        new DateTime(previousTicks, DateTimeKind.Utc).ToLocalTime(),
                        new DateTime(rec.TimestampUtcTicks, DateTimeKind.Utc).ToLocalTime());
                    InsertTopGap(state.Gaps, gap);
                }
            }
            state.LastTicks = rec.TimestampUtcTicks;
        }

        state.LastOrderIndex = orderIndex;
        state.LastId          = id;

        if (!((LogLevel)rec.Level).IsAtLeastError()
            && RawOrOverflowMayContain(rec, raw, TaskSequenceSignals.ActionNeedles))
        {
            string msg = ctx.MessageString(orderIndex);
            if (TaskSequenceSignals.IsActionStart(msg))
            {
                state.LastActionOrderIndex = orderIndex;
                state.LastActionId         = id;
            }
        }

        state.LastReboot = null;
        if (RawOrOverflowMayContain(rec, raw, RebootNeedles))
        {
            string msg = ctx.MessageString(orderIndex);
            if (IsRebootRequest(msg))
                state.LastReboot = new RebootRequest(orderIndex, id, rec.LineNumber);
        }
    }

    public override IEnumerable<AnalysisResult> Finish()
    {
        if (_ctx is null) yield break;

        LogScanContext ctx = _ctx;
        foreach (var (_, state) in _slices.OrderBy(kv => kv.Key))
        {
            foreach (Gap gap in state.Gaps.OrderByDescending(g => g.Duration))
            {
                string duration = FormatDuration(gap.Duration);
                var related = new List<long>(3);
                if (gap.ActionId is { } actionId) AddUnique(related, actionId);
                AddUnique(related, gap.PrevId);
                AddUnique(related, gap.NextId);

                string previous = ctx.MessageString(gap.PrevOrderIndex);
                string next     = ctx.MessageString(gap.NextOrderIndex);
                string action   = gap.ActionOrderIndex is { } actionIndex
                    ? $" Last action: \"{Truncate(ctx.MessageString(actionIndex), 160)}\"."
                    : string.Empty;
                string window = gap.FromLocal is { } from && gap.ToLocal is { } to
                    ? $"from {from:HH:mm:ss} to {to:HH:mm:ss} "
                    : string.Empty;

                string description =
                    $"No task sequence log output for {duration} {window}" +
                    $"between \"{Truncate(previous, 100)}\" and \"{Truncate(next, 100)}\".{action}";

                yield return Finding($"Task sequence idle for {duration}", description,
                    "Check whether the action was waiting for input, a reboot, content download " +
                    "or an installer timeout; inspect the component log for the last action.",
                    LogLevel.Warning, related);
            }

            if (state.LastReboot is { } reboot)
            {
                string text = ctx.MessageString(reboot.OrderIndex);
                var related = new List<long> { reboot.Id };
                if (state.LastActionId is { } actionId) AddUnique(related, actionId);

                yield return Finding("Task sequence stops at pending reboot",
                    $"The last entry (line {reboot.LineNumber}) reports a pending reboot: " +
                    $"\"{Truncate(text, 160)}\". No continuation follows in this log. If the " +
                    "device restarts, the task sequence should resume and append further entries.",
                    "Check whether the device rebooted and whether smsts.log continues after " +
                    "restart; if the sequence never resumes, check the reboot action and pending " +
                    "reboot policy.",
                    LogLevel.Info, related);
            }
        }
    }

    private static bool IsRebootRequest(string message)
    {
        if (ExitCodeDiagnosis.TryExtractExplanation(message, out var explanation)
            && explanation.RebootRequired)
            return true;

        return ContainsAny(message, RebootPhrases)
               && !ContainsAny(message, NegativeRebootPhrases);
    }

    private static void InsertTopGap(List<Gap> gaps, Gap gap)
    {
        if (gaps.Count < MaxGapsPerSlice)
        {
            gaps.Add(gap);
            return;
        }

        int smallest = 0;
        for (int i = 1; i < gaps.Count; i++)
            if (gaps[i].Duration < gaps[smallest].Duration) smallest = i;

        if (gap.Duration > gaps[smallest].Duration)
            gaps[smallest] = gap;
    }

    private static void AddUnique(List<long> ids, long id)
    {
        if (!ids.Contains(id)) ids.Add(id);
    }

    private static AsciiPattern[] Compile(string[] phrases)
    {
        var patterns = new AsciiPattern[phrases.Length];
        for (int i = 0; i < phrases.Length; i++)
            patterns[i] = new AsciiPattern(Encoding.UTF8.GetBytes(phrases[i]));
        return patterns;
    }
}
