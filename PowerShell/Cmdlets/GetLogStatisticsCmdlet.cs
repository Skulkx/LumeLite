using System.Management.Automation;
using LumeLite.Core.Models;
using LumeLite.Core.Services;

namespace LumeLite.PowerShell.Cmdlets;

[Cmdlet(VerbsCommon.Get, "LogStatistics")]
[OutputType(typeof(LogStatistics))]
public class GetLogStatisticsCmdlet : PSCmdlet
{
    [Parameter(ValueFromPipeline = true, Mandatory = true)]
    public LogEntry[]? InputObject { get; set; }

    private readonly List<LogEntry> _all = new();

    protected override void ProcessRecord()
    {
        if (InputObject != null) _all.AddRange(InputObject);
    }

    protected override void EndProcessing()
    {
        var stats = StatisticsService.Compute(_all, []);
        WriteObject(stats);
    }
}
