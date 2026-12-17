using System.Management.Automation;
using LumeLite.Core.Models;
using LumeLite.Core.Services;
using LumeLite.Core.Storage;
using LumeLite.PowerShell.Infrastructure;
using LumeLite.PowerShell.Models;

namespace LumeLite.PowerShell.Cmdlets;

/// <summary>
/// Returns timeline buckets produced by the same single-pass <see cref="FilterEngine"/> query as
/// <c>Get-LogEntries</c>. Bucket edges are local wall-clock times, aligned like the WPF timeline.
/// Bars are rendered by default (plain text); <c>-Color</c> adds ANSI color codes.
/// </summary>
[Cmdlet(VerbsCommon.Get, "LogTimeline")]
[OutputType(typeof(LogTimelineBucket), typeof(string))]
public class GetLogTimelineCmdlet : StoreFilterCmdlet
{
    [Parameter]
    [ValidateRange(1, 4096)]
    public int BucketCount { get; set; } = 120;

    /// <summary>Renders colored ANSI timeline bars instead of plain text bars.</summary>
    [Parameter]
    public SwitchParameter Color { get; set; }

    /// <summary>Uses ASCII fill characters instead of Unicode block shades.</summary>
    [Parameter]
    public SwitchParameter Ascii { get; set; }

    /// <summary>Outputs raw LogTimelineBucket objects instead of rendered bars.</summary>
    [Parameter]
    public SwitchParameter AsObject { get; set; }

    /// <summary>Bar width in characters.</summary>
    [Parameter]
    [ValidateRange(10, 200)]
    public int Width { get; set; } = 50;

    protected override void ProcessRecord()
    {
        if (FilterFailed) return;

        LogService logService = ServiceLocator.GetLogService();
        if (!LogQuery.EnsureLoaded(this, logService)) return;
        if (!TryBuildStoreQuery(logService, out StoreQuery query)) return;

        FilterSpec spec = query.Spec;
        spec.TimelineBucketCount = BucketCount;
        spec.AlignmentOffsetTicks = LocalAlignmentOffset(query.Store, spec);

        FilterResult result = query.Execute();
        var buckets = new List<LogTimelineBucket>(result.Buckets.Length);
        foreach (TimelineBucket bucket in result.Buckets)
        {
            buckets.Add(new LogTimelineBucket(
                ToLocal(bucket.StartUtcTicks),
                ToLocal(bucket.EndUtcTicks),
                bucket.Count,
                bucket.ErrorCount,
                bucket.WarningCount,
                bucket.FocusCount,
                bucket.FocusError,
                bucket.FocusWarning,
                bucket.OutsideCount,
                bucket.OutsideError,
                bucket.OutsideWarning));
        }

        if (AsObject.IsPresent)
        {
            foreach (LogTimelineBucket bucket in buckets) WriteObject(bucket);
            return;
        }

        bool ascii = Ascii.IsPresent || !TimelineColorRenderer.SupportsBlockCharacters();
        foreach (string line in TimelineColorRenderer.Render(buckets, Width, Color.IsPresent, ascii))
            WriteObject(line);
    }

    private static long LocalAlignmentOffset(LogStore store, FilterSpec spec)
    {
        long start = spec.HasViewWindow ? spec.ViewStartUtcTicks : store.MinTimestampUtcTicks;
        if (start < DateTime.MinValue.Ticks || start > DateTime.MaxValue.Ticks)
            start = DateTime.UtcNow.Ticks;
        return TimeZoneInfo.Local.GetUtcOffset(new DateTime(start, DateTimeKind.Utc)).Ticks;
    }

    private static DateTime ToLocal(long utcTicks)
        => new DateTime(utcTicks, DateTimeKind.Utc).ToLocalTime();
}
