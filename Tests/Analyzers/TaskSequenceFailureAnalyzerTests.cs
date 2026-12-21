using LumeLite.Core.Models;
using LumeLite.Plugins.Analyzers;
using Xunit;

namespace LumeLite.Tests.Analyzers;

public class TaskSequenceFailureAnalyzerTests
{
    private static readonly DateTime T0 = new(2026, 12, 21, 10, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void BuildsOneFindingFromFailureMarkerActionAndExitCode()
    {
        string log =
            CmTraceTestLog.Entry("TSManager", "Installing application Contoso Client", 1, T0) +
            CmTraceTestLog.Entry("TSManager", "Failed to install application Contoso Client", 3, T0.AddSeconds(10)) +
            CmTraceTestLog.Entry("TSManager", "Process completed with exit code 1603.", 1, T0.AddSeconds(11)) +
            CmTraceTestLog.Entry("TSManager", "Failed to run task sequence.", 3, T0.AddSeconds(12));

        var results = AnalyzerHarness.RunCmTrace(new TaskSequenceFailureAnalyzer(), log);

        var finding = Assert.Single(results);
        Assert.Equal("Task Sequence Failures", finding.AnalyzerName);
        Assert.Equal("Task sequence failed (1603)", finding.Title);
        Assert.Equal(LogLevel.Critical, finding.Severity);
        Assert.Contains("Failed to run task sequence.", finding.Description);
        Assert.Contains("Last action: \"Installing application Contoso Client\"", finding.Description);
        Assert.Contains("First error: \"Failed to install application Contoso Client\"", finding.Description);
        Assert.Contains("Fatal error during installation (MSI 1603)", finding.Description);
        Assert.Contains("MSI log", finding.SuggestedFix);
        Assert.Equal(4, finding.RelatedEntryIds.Count);
    }

    [Fact]
    public void UsesCodeFromTheFinalFailureMarkerWhenPresent()
    {
        string log =
            CmTraceTestLog.Entry("TSManager", "Executing command line: setup.exe /install", 1, T0) +
            CmTraceTestLog.Entry("TSManager",
                "Task sequence execution failed with error code 0x80070005", 3, T0.AddSeconds(5));

        var results = AnalyzerHarness.RunCmTrace(new TaskSequenceFailureAnalyzer(), log);

        var finding = Assert.Single(results);
        Assert.Equal("Task sequence failed (0x80070005)", finding.Title);
        Assert.Contains("Access is denied", finding.Description);
        Assert.Contains("permissions", finding.SuggestedFix, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(2, finding.RelatedEntryIds.Count);
    }

    [Fact]
    public void ExitCodeFromAnEarlierActionIsNotAttributedToALaterAction()
    {
        string log =
            CmTraceTestLog.Entry("TSManager", "Executing command line: first.exe", 1, T0) +
            CmTraceTestLog.Entry("TSManager", "Process completed with exit code 1603.", 1, T0.AddSeconds(1)) +
            CmTraceTestLog.Entry("TSManager", "Executing command line: second.exe", 1, T0.AddSeconds(2)) +
            CmTraceTestLog.Entry("TSManager", "Something failed", 3, T0.AddSeconds(3)) +
            CmTraceTestLog.Entry("TSManager", "The task sequence has failed.", 3, T0.AddSeconds(4));

        var results = AnalyzerHarness.RunCmTrace(new TaskSequenceFailureAnalyzer(), log);

        var finding = Assert.Single(results);
        Assert.Equal("Task sequence failed", finding.Title);
        Assert.DoesNotContain("1603", finding.Description);
        Assert.Contains("second.exe", finding.Description);
    }

    [Fact]
    public void IgnoresFailureMarkersOutsideTaskSequenceSources()
    {
        string log =
            CmTraceTestLog.Entry("CcmExec", "Failed to run task sequence.", 3, T0);

        var results = AnalyzerHarness.RunCmTrace(new TaskSequenceFailureAnalyzer(), log,
            Path.Combine("CCM", "Logs", "CcmExec.log"));

        Assert.Empty(results);
    }

    [Fact]
    public void DoesNotReportOrdinaryErrorsWithoutAFailureMarker()
    {
        string log =
            CmTraceTestLog.Entry("TSManager", "Executing command line: setup.exe", 1, T0) +
            CmTraceTestLog.Entry("TSManager", "Process completed with exit code 1603.", 1, T0.AddSeconds(1)) +
            CmTraceTestLog.Entry("TSManager", "Retrying installation", 2, T0.AddSeconds(2));

        Assert.Empty(AnalyzerHarness.RunCmTrace(new TaskSequenceFailureAnalyzer(), log));
    }
}
