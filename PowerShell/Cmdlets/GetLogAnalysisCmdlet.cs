using System.Management.Automation;
using LumeLite.Core.Models;
using LumeLite.Core.Services;
using LumeLite.Core.Storage;
using LumeLite.PowerShell.Infrastructure;

namespace LumeLite.PowerShell.Cmdlets;

/// <summary>
/// Runs all registered record analyzers and the statistics collector in one store scan via
/// <see cref="LogService.RunAnalysis"/> — the same path WPF uses.
/// </summary>
[Cmdlet(VerbsCommon.Get, "LogAnalysis")]
[OutputType(typeof(AnalysisResult))]
public class GetLogAnalysisCmdlet : PSCmdlet
{
    [Parameter(Position = 0)]
    [Alias("Name")]
    public string[]? Analyzer { get; set; }

    protected override void ProcessRecord()
    {
        LogService logService = ServiceLocator.GetLogService();
        if (!LogQuery.EnsureLoaded(this, logService)) return;

        AnalysisRun run = logService.RunAnalysis(
            new LogScanContext(logService.Store), logService.GetSources());

        foreach (AnalysisResult result in run.Results)
        {
            if (Analyzer is { Length: > 0 } && !LogQuery.MatchesName(result.AnalyzerName, Analyzer))
                continue;
            WriteObject(result);
        }
    }
}
