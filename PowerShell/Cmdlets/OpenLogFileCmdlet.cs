using System.Management.Automation;
using LumeLite.Core.Models;
using LumeLite.Core.Services;
using LumeLite.PowerShell.Infrastructure;

namespace LumeLite.PowerShell.Cmdlets;

[Cmdlet(VerbsCommon.Open, "LogFile")]
[OutputType(typeof(LogSource))]
public class OpenLogFileCmdlet : PSCmdlet
{
    [Parameter(Mandatory = true, Position = 0, ValueFromPipeline = true)]
    public string[] Path { get; set; } = [];

    [Parameter]
    public SwitchParameter LiveMode { get; set; }

    protected override void ProcessRecord()
    {
        LogService svc = ServiceLocator.GetLogService();

        foreach (string rawPath in Path)
        {
            string fullPath;
            try
            {
                fullPath = SessionState.Path.GetUnresolvedProviderPathFromPSPath(rawPath);
            }
            catch (Exception ex)
            {
                WriteError(new ErrorRecord(ex, "InvalidPath", ErrorCategory.InvalidArgument, rawPath));
                continue;
            }

            if (!System.IO.File.Exists(fullPath))
            {
                WriteError(new ErrorRecord(
                    new System.IO.FileNotFoundException($"File not found: {fullPath}"),
                    "FileNotFound", ErrorCategory.ObjectNotFound, fullPath));
                continue;
            }

            LogSource? existing = svc.GetSources()
                .FirstOrDefault(s => string.Equals(s.FilePath, fullPath, StringComparison.OrdinalIgnoreCase));
            if (existing is not null)
            {
                WriteVerbose($"Already loaded: {existing.FilePath}");
                WriteObject(existing);
                continue;
            }

            try
            {
                svc.LoadFileAsync(fullPath, LiveMode.IsPresent).GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                WriteError(new ErrorRecord(ex, "LoadFailed", ErrorCategory.ReadError, fullPath));
                continue;
            }

            LogSource? loaded = svc.GetSources()
                .FirstOrDefault(s => string.Equals(s.FilePath, fullPath, StringComparison.OrdinalIgnoreCase));
            if (loaded is not null) WriteObject(loaded);
        }
    }
}
