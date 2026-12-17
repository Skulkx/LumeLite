using System.Management.Automation;
using LumeLite.Core.Models;
using LumeLite.Core.Services;
using LumeLite.Core.Storage;
using LumeLite.PowerShell.Infrastructure;

namespace LumeLite.PowerShell.Cmdlets;

/// <summary>
/// Streams log entries either from the loaded store (no pipeline input: one FilterEngine pass
/// over the store, materialising only matching rows) or from pipeline input (in-memory filter).
/// With <c>-Color</c> formatted ANSI strings are emitted instead of <see cref="LogEntry"/> objects.
/// </summary>
[Cmdlet(VerbsCommon.Get, "LogEntries")]
[OutputType(typeof(LogEntry), typeof(string))]
public class GetLogEntriesCmdlet : StoreFilterCmdlet
{
    [Parameter(ValueFromPipeline = true)]
    public LogEntry[]? InputObject { get; set; }

    /// <summary>Emits ANSI-colored lines by level instead of LogEntry objects; enables highlighting.</summary>
    [Parameter]
    public SwitchParameter Color { get; set; }

    /// <summary>Additional substrings to highlight in the message when <c>-Color</c> is set.</summary>
    [Parameter]
    public string[]? Highlight { get; set; }

    private EntryColorFormatter? _colorFormatter;

    protected override void BeginProcessing()
    {
        base.BeginProcessing();
        if (Color.IsPresent) _colorFormatter = new EntryColorFormatter(Pattern, Highlight);
    }

    protected override void ProcessRecord()
    {
        if (FilterFailed) return;

        if (InputObject is not null)
        {
            foreach (LogEntry entry in InputObject)
            {
                if (LogQuery.MatchesEntry(entry, Level, Pattern, FilterTimeRange, Source))
                    WriteEntry(entry);
            }
            return;
        }

        // An empty upstream pipeline has no entries to filter; never fall back to the store.
        if (MyInvocation.ExpectingInput) return;

        LogService logService = ServiceLocator.GetLogService();
        if (!LogQuery.EnsureLoaded(this, logService)) return;
        if (!TryBuildStoreQuery(logService, out StoreQuery query)) return;

        FilterResult result = query.Execute();
        int[] indices = query.SelectIndices(result);
        foreach (LogEntry entry in query.Enumerate(indices)) WriteEntry(entry);
    }

    private void WriteEntry(LogEntry entry)
    {
        if (_colorFormatter is not null) WriteObject(_colorFormatter.Format(entry));
        else WriteObject(entry);
    }
}
