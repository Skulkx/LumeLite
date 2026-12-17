using System.Management.Automation;
using LumeLite.Core.Models;
using LumeLite.Core.Services;
using LumeLite.PowerShell.Infrastructure;

namespace LumeLite.PowerShell.Cmdlets;

[Cmdlet(VerbsCommon.Get, "LogSource")]
[OutputType(typeof(LogSource))]
public class GetLogSourceCmdlet : PSCmdlet
{
    [Parameter(Position = 0, ValueFromPipeline = true)]
    public string[]? Path { get; set; }

    protected override void ProcessRecord()
    {
        LogService svc = ServiceLocator.GetLogService();
        IReadOnlyList<LogSource> sources = svc.GetSources()
            .OrderBy(source => svc.GetSliceIndex(source.FilePath))
            .ThenBy(source => source.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (Path is { Length: > 0 })
        {
            List<LogSource> matched = sources
                .Where(source => LogQuery.SourceMatches(source.FilePath, Path))
                .ToList();
            if (matched.Count == 0)
            {
                WriteError(new ErrorRecord(
                    new InvalidOperationException("No loaded log source matches the specified path."),
                    "SourceNotFound", ErrorCategory.ObjectNotFound, Path));
                return;
            }
            foreach (LogSource source in matched.DistinctBy(s => s.FilePath)) WriteObject(source);
            return;
        }

        // Empty pipeline input must not fall back to listing everything.
        if (MyInvocation.ExpectingInput) return;

        foreach (LogSource source in sources) WriteObject(source);
    }
}
