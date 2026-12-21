using LumeLite.Core.Models;
using LumeLite.Plugins.Analyzers;
using Xunit;

namespace LumeLite.Tests.Analyzers;

public class TaskSequenceStallAnalyzerTests
{
    private static readonly DateTime T0 = new(2026, 12, 21, 10, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void ReportsGapWithLastActionAndSurroundingEntries()
    {
        string log =
            CmTraceTestLog.Entry("TSManager", "Executing command line: setup.exe /quiet", 1, T0) +
            CmTraceTestLog.Entry("TSManager", "Waiting for installer to finish", 1, T0.AddSeconds(50)) +
            CmTraceTestLog.Entry("TSManager", "Installer still running", 1, T0.AddMinutes(8)) +
            CmTraceTestLog.Entry("TSManager", "Process completed with exit code 0.", 1, T0.AddMinutes(8).AddSeconds(5));

        var results = AnalyzerHarness.RunCmTrace(
            new TaskSequenceStallAnalyzer(TimeSpan.FromMinutes(5)), log);

        var finding = Assert.Single(results);
        Assert.Equal("Task Sequence Stalls", finding.AnalyzerName);
        Assert.Equal(LogLevel.Warning, finding.Severity);
        Assert.Contains("Task sequence idle for 7m 10s", finding.Title);
        Assert.Contains("Executing command line: setup.exe /quiet", finding.Description);
        Assert.Contains("Waiting for installer to finish", finding.Description);
        Assert.Contains("Installer still running", finding.Description);
        Assert.Equal(3, finding.RelatedEntryIds.Count);
    }

    [Fact]
    public void IgnoresGapsBelowTheConfiguredThreshold()
    {
        string log =
            CmTraceTestLog.Entry("TSManager", "Step A", 1, T0) +
            CmTraceTestLog.Entry("TSManager", "Step B", 1, T0.AddMinutes(4));

        Assert.Empty(AnalyzerHarness.RunCmTrace(
            new TaskSequenceStallAnalyzer(TimeSpan.FromMinutes(5)), log));
    }

    [Fact]
    public void DefaultThresholdIsFiveMinutes()
        => Assert.Equal(TimeSpan.FromMinutes(5), new TaskSequenceStallAnalyzer().GapThreshold);

    [Fact]
    public void KeepsOnlyTheThreeLongestGapsPerLog()
    {
        string log = string.Empty;
        DateTime t = T0;
        for (int i = 0; i < 5; i++)
        {
            log += CmTraceTestLog.Entry("TSManager", $"Step {i}", 1, t);
            t = t.AddMinutes(6 + i);
        }
        log += CmTraceTestLog.Entry("TSManager", "Final", 1, t);

        var results = AnalyzerHarness.RunCmTrace(new TaskSequenceStallAnalyzer(), log);

        Assert.Equal(3, results.Count);
        Assert.Contains(results, r => r.Title.Contains("10m 00s"));
        Assert.Contains(results, r => r.Title.Contains("9m 00s"));
        Assert.Contains(results, r => r.Title.Contains("8m 00s"));
        Assert.DoesNotContain(results, r => r.Title.Contains("7m 00s"));
    }

    [Fact]
    public void ReportsLogEndingOnPendingRebootWithoutContinuation()
    {
        string log =
            CmTraceTestLog.Entry("TSManager", "Executing command line: setup.exe /quiet", 1, T0) +
            CmTraceTestLog.Entry("TSManager", "Process completed with exit code 3010.", 1, T0.AddSeconds(30));

        var results = AnalyzerHarness.RunCmTrace(new TaskSequenceStallAnalyzer(), log);

        var finding = Assert.Single(results);
        Assert.Equal("Task sequence stops at pending reboot", finding.Title);
        Assert.Equal(LogLevel.Info, finding.Severity);
        Assert.Contains("3010", finding.Description);
        Assert.Contains("reboot", finding.Description, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DoesNotReportPendingRebootWhenTheSequenceContinues()
    {
        string log =
            CmTraceTestLog.Entry("TSManager", "Process completed with exit code 3010.", 1, T0) +
            CmTraceTestLog.Entry("TSManager", "Task sequence resumed after restart", 1, T0.AddMinutes(10));

        var results = AnalyzerHarness.RunCmTrace(new TaskSequenceStallAnalyzer(), log);

        Assert.Collection(results, r => Assert.StartsWith("Task sequence idle for", r.Title));
    }

    [Fact]
    public void DoesNotReportNegatedRebootMessages()
    {
        string log = CmTraceTestLog.Entry("TSManager",
            "No reboot required for this action", 1, T0);

        Assert.Empty(AnalyzerHarness.RunCmTrace(new TaskSequenceStallAnalyzer(), log));
    }

    [Fact]
    public void IgnoresNonTaskSequenceLogs()
    {
        string log =
            CmTraceTestLog.Entry("CcmExec", "Process completed with exit code 3010.", 1, T0);

        Assert.Empty(AnalyzerHarness.RunCmTrace(new TaskSequenceStallAnalyzer(), log,
            @"CCM\Logs\CcmExec.log"));
    }
}
