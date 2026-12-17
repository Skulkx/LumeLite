using System.Management.Automation;
using LumeLite.Core.Models;
using LumeLite.PowerShell.Infrastructure;

namespace LumeLite.PowerShell.Cmdlets;

[Cmdlet(VerbsCommon.Open, "LogFile")]
[OutputType(typeof(LogEntry))]
public class OpenLogFileCmdlet : PSCmdlet
{
    [Parameter(Mandatory = true, Position = 0, ValueFromPipeline = true)]
    public string[] Path { get; set; } = [];

    [Parameter]
    public SwitchParameter LiveMode { get; set; }

    protected override void ProcessRecord()
    {
        var svc = ServiceLocator.GetLogService();
        foreach (var p in Path)
        {
            var fullPath = System.IO.Path.GetFullPath(p);
            if (!System.IO.File.Exists(fullPath))
            {
                WriteError(new ErrorRecord(
                    new System.IO.FileNotFoundException($"File not found: {fullPath}"),
                    "FileNotFound", ErrorCategory.ObjectNotFound, fullPath));
                continue;
            }
            svc.LoadFileAsync(fullPath, LiveMode.IsPresent).GetAwaiter().GetResult();

            // Streams straight into the pipeline instead of accumulating a list first.
            foreach (var e in svc.StreamEntries(fullPath)) WriteObject(e);
        }
    }
}
