using System.Management.Automation;
using LumeLite.Core.Models;
using LumeLite.Core.Services;
using LumeLite.PowerShell.Infrastructure;

namespace LumeLite.PowerShell.Cmdlets;

[Cmdlet(VerbsCommon.Close, "LogFile", SupportsShouldProcess = true,
         ConfirmImpact = ConfirmImpact.Medium, DefaultParameterSetName = "Path")]
[OutputType(typeof(LogSource))]
public class CloseLogFileCmdlet : PSCmdlet
{
    [Parameter(ParameterSetName = "Path", Position = 0,
               ValueFromPipeline = true, ValueFromPipelineByPropertyName = true)]
    [Alias("FilePath", "FullName")]
    public string[]? Path { get; set; }

    [Parameter(ParameterSetName = "All", Mandatory = true)]
    public SwitchParameter All { get; set; }

    [Parameter]
    public SwitchParameter PassThru { get; set; }

    private bool _allHandled;

    protected override void ProcessRecord()
    {
        LogService svc = ServiceLocator.GetLogService();

        if (All.IsPresent)
        {
            if (_allHandled) return;
            _allHandled = true;
            foreach (LogSource source in Snapshot(svc))
                RemoveSource(svc, source);
            return;
        }

        if (Path is not { Length: > 0 }) return;

        List<LogSource> matched = Snapshot(svc)
            .Where(source => LogQuery.SourceMatches(source.FilePath, Path))
            .ToList();
        if (matched.Count == 0)
        {
            WriteError(new ErrorRecord(
                new InvalidOperationException("No loaded log source matches -Path."),
                "SourceNotFound", ErrorCategory.ObjectNotFound, Path));
            return;
        }

        foreach (LogSource source in matched) RemoveSource(svc, source);
    }

    private static List<LogSource> Snapshot(LogService svc)
        => svc.GetSources()
            .OrderBy(source => svc.GetSliceIndex(source.FilePath))
            .ThenBy(source => source.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();

    private void RemoveSource(LogService svc, LogSource source)
    {
        if (!ShouldProcess(source.FilePath, "Close log file")) return;

        svc.RemoveSource(source.FilePath);
        WriteVerbose($"Closed {source.FilePath}");
        if (PassThru.IsPresent) WriteObject(source);
    }
}
