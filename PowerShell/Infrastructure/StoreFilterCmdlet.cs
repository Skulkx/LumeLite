using System.Management.Automation;
using LumeLite.Core.Models;
using LumeLite.Core.Services;
using LumeLite.Core.Storage;

namespace LumeLite.PowerShell.Infrastructure;

/// <summary>
/// Common filter parameters for cmdlets that read the loaded store. The same switches work on
/// the store path (<see cref="FilterEngine"/>) and on pipeline entries (in-memory matching).
/// </summary>
public abstract class StoreFilterCmdlet : PSCmdlet
{
    [Parameter]
    public LogLevel[]? Level { get; set; }

    /// <summary>Case-insensitive substring; a leading <c>!</c> excludes matches.</summary>
    [Parameter]
    public string? Pattern { get; set; }

    [Parameter]
    public DateTime? After { get; set; }

    [Parameter]
    public DateTime? Before { get; set; }

    /// <summary>Loaded source path, file name, or wildcard pattern.</summary>
    [Parameter]
    public string[]? Source { get; set; }

    protected TimeRange? FilterTimeRange { get; private set; }
    protected bool FilterFailed { get; private set; }

    protected override void BeginProcessing()
    {
        FilterTimeRange = LogQuery.BuildTimeRange(After, Before, out string? error);
        if (error is null) return;

        WriteError(new ErrorRecord(
            new ArgumentException(error), "InvalidTimeRange", ErrorCategory.InvalidArgument, null));
        FilterFailed = true;
    }

    protected bool TryBuildStoreQuery(LogService logService, out StoreQuery query)
    {
        query = null!;
        if (FilterFailed) return false;

        var spec = new FilterSpec
        {
            LevelMask = LogQuery.LevelMask(Level),
        };
        spec.SetFilterText(Pattern);
        if (FilterTimeRange is TimeRange range) spec.TimeRanges.Add(range);

        HashSet<int>? allowedSlices = null;
        if (Source is { Length: > 0 })
        {
            List<LogSource> selected = logService.GetSources()
                .Where(source => LogQuery.SourceMatches(source.FilePath, Source))
                .ToList();
            if (selected.Count == 0)
            {
                WriteError(new ErrorRecord(
                    new InvalidOperationException("No loaded log source matches -Source."),
                    "SourceNotFound", ErrorCategory.ObjectNotFound, Source));
                return false;
            }

            allowedSlices = new HashSet<int>();
            ulong visibleMask = 0;
            foreach (LogSource source in selected)
            {
                int index = logService.GetSliceIndex(source.FilePath);
                if (index < 0) continue;
                allowedSlices.Add(index);
                if (index < 64) visibleMask |= 1UL << index;
            }
            spec.VisibleSliceMask = visibleMask;
            if (allowedSlices.Count == 0) spec.LevelMask = 0;
        }

        query = new StoreQuery(logService.Store, spec, allowedSlices);
        return true;
    }
}
