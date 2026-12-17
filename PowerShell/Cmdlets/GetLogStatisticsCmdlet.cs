using System.Management.Automation;
using LumeLite.Core.Models;
using LumeLite.Core.Services;
using LumeLite.Core.Storage;
using LumeLite.PowerShell.Infrastructure;

namespace LumeLite.PowerShell.Cmdlets;

[Cmdlet(VerbsCommon.Get, "LogStatistics")]
[OutputType(typeof(LogStatistics))]
public class GetLogStatisticsCmdlet : PSCmdlet
{
    [Parameter(ValueFromPipeline = true)]
    public LogEntry[]? InputObject { get; set; }

    private readonly List<LogEntry> _entries = new();
    private bool _storeModeHandled;

    protected override void ProcessRecord()
    {
        if (InputObject is not null)
        {
            _entries.AddRange(InputObject);
            return;
        }

        if (MyInvocation.ExpectingInput) return;

        _storeModeHandled = true;
        LogService logService = ServiceLocator.GetLogService();
        if (!LogQuery.EnsureLoaded(this, logService)) return;

        // Store path: one record-level scan via StatisticsCollector, no LogEntry materialisation.
        LogStatistics stats = StatisticsService.Compute(
            new LogScanContext(logService.Store), logService.GetSources());
        WriteObject(stats);
    }

    protected override void EndProcessing()
    {
        if (_storeModeHandled) return;

        // Pipeline mode (including an empty pipeline): compute over the materialised entries.
        WriteObject(StatisticsService.Compute(_entries, []));
    }
}
