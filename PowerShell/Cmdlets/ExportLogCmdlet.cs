using System.Management.Automation;
using LumeLite.Core.Models;
using LumeLite.Core.Services;
using LumeLite.PowerShell.Infrastructure;

namespace LumeLite.PowerShell.Cmdlets;

[Cmdlet(VerbsData.Export, "Log")]
public class ExportLogCmdlet : PSCmdlet
{
    [Parameter(ValueFromPipeline = true, Mandatory = true)]
    public LogEntry[]? InputObject { get; set; }

    [Parameter(Mandatory = true)]
    public string Path { get; set; } = string.Empty;

    [Parameter]
    [ValidateSet("Csv", "Txt", "Html")]
    public string Format { get; set; } = "Txt";

    private readonly List<LogEntry> _all = new();

    protected override void ProcessRecord()
    {
        if (InputObject != null) _all.AddRange(InputObject);
    }

    protected override void EndProcessing()
    {
        var format = Format switch
        {
            "Csv"  => ExportFormat.Csv,
            "Html" => ExportFormat.Html,
            _      => ExportFormat.Txt
        };
        var svc = ServiceLocator.GetExportService();
        svc.ExportAsync(_all, System.IO.Path.GetFullPath(Path), format).GetAwaiter().GetResult();
        WriteVerbose($"Exported {_all.Count:N0} entries to {Path}");
    }
}
