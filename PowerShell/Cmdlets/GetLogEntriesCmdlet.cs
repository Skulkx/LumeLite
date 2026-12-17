using System.Management.Automation;
using LumeLite.Core.Models;

namespace LumeLite.PowerShell.Cmdlets;

[Cmdlet(VerbsCommon.Get, "LogEntries")]
[OutputType(typeof(LogEntry))]
public class GetLogEntriesCmdlet : PSCmdlet
{
    [Parameter(ValueFromPipeline = true, Mandatory = true)]
    public LogEntry[]? InputObject { get; set; }

    [Parameter] public LogLevel? Level { get; set; }
    [Parameter] public string?   Pattern { get; set; }
    [Parameter] public DateTime? After   { get; set; }
    [Parameter] public DateTime? Before  { get; set; }

    protected override void ProcessRecord()
    {
        if (InputObject == null) return;
        foreach (var e in InputObject)
        {
            if (Level.HasValue && e.Level != Level.Value) continue;
            if (After.HasValue  && e.Timestamp.HasValue && e.Timestamp < After)  continue;
            if (Before.HasValue && e.Timestamp.HasValue && e.Timestamp > Before) continue;
            if (!string.IsNullOrEmpty(Pattern) &&
                !e.Message.Contains(Pattern, StringComparison.OrdinalIgnoreCase) &&
                !(e.Category?.Contains(Pattern, StringComparison.OrdinalIgnoreCase) ?? false))
                continue;
            WriteObject(e);
        }
    }
}
