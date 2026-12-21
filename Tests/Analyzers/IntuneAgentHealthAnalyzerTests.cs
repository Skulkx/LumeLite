using LumeLite.Core.Models;
using LumeLite.Plugins.Analyzers;
using Xunit;

namespace LumeLite.Tests.Analyzers;

public class IntuneAgentHealthAnalyzerTests
{
    private const string ImelogPath = @"IntuneManagementExtension\Logs\IntuneManagementExtension.log";
    private static readonly DateTime T0 = new(2026, 12, 21, 10, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void DetectsEnrollmentClockAuthenticationAndCrashProblems()
    {
        string log =
            CmTraceTestLog.Entry("AgentExecutor", "Device is not enrolled in MDM", 3, T0) +
            CmTraceTestLog.Entry("AgentExecutor",
                "Clock skew detected: system time differs by 10 minutes", 2, T0.AddSeconds(1)) +
            CmTraceTestLog.Entry("AgentExecutor", "Authentication failed: invalid token", 3, T0.AddSeconds(2)) +
            CmTraceTestLog.Entry("AgentExecutor",
                "Intune Management Extension crashed with unhandled exception", 3, T0.AddSeconds(3));

        var results = AnalyzerHarness.RunCmTrace(new IntuneAgentHealthAnalyzer(), log, ImelogPath);

        Assert.Equal(4, results.Count);
        Assert.Contains(results, r => r.Title == "Device is not enrolled in MDM (1x)"
                                      && r.Severity == LogLevel.Error);
        Assert.Contains(results, r => r.Title == "Intune device clock skew (1x)"
                                      && r.Severity == LogLevel.Warning);
        Assert.Contains(results, r => r.Title == "Intune authentication or certificate failure (1x)");
        Assert.Contains(results, r => r.Title == "Intune Management Extension crash or unexpected restart (1x)");
    }

    [Fact]
    public void DetectsPolicyRefreshAndConnectivityFailures()
    {
        string log =
            CmTraceTestLog.Entry("AgentExecutor",
                "Failed to refresh policy assignments: HTTP 500", 3, T0) +
            CmTraceTestLog.Entry("AgentExecutor",
                "Failed to connect to Intune service: no such host", 3, T0.AddSeconds(1));

        var results = AnalyzerHarness.RunCmTrace(new IntuneAgentHealthAnalyzer(), log, ImelogPath);

        Assert.Equal(2, results.Count);
        Assert.Contains(results, r => r.Title == "Intune policy refresh failed (1x)");
        Assert.Contains(results, r => r.Title == "Intune connectivity failure (1x)");
    }

    [Fact]
    public void DetectsRestartLoopOnlyWhenThreeStartsOccurWithinAnHour()
    {
        string threeStarts =
            CmTraceTestLog.Entry("AgentExecutor", "Intune Management Extension started", 1, T0) +
            CmTraceTestLog.Entry("AgentExecutor", "Intune Management Extension started", 1, T0.AddMinutes(10)) +
            CmTraceTestLog.Entry("AgentExecutor", "Intune Management Extension started", 1, T0.AddMinutes(20));

        var finding = Assert.Single(
            AnalyzerHarness.RunCmTrace(new IntuneAgentHealthAnalyzer(), threeStarts, ImelogPath));

        Assert.Equal("Intune Management Extension restart loop (3 starts within 1h)", finding.Title);
        Assert.Equal(LogLevel.Error, finding.Severity);
        Assert.Equal(3, finding.RelatedEntryIds.Count);
        Assert.Contains("started 3 times", finding.Description);

        string twoStarts =
            CmTraceTestLog.Entry("AgentExecutor", "Intune Management Extension started", 1, T0) +
            CmTraceTestLog.Entry("AgentExecutor", "Intune Management Extension started", 1, T0.AddMinutes(10));
        Assert.Empty(AnalyzerHarness.RunCmTrace(new IntuneAgentHealthAnalyzer(), twoStarts, ImelogPath));

        string spreadOut =
            CmTraceTestLog.Entry("AgentExecutor", "Intune Management Extension started", 1, T0) +
            CmTraceTestLog.Entry("AgentExecutor", "Intune Management Extension started", 1, T0.AddMinutes(40)) +
            CmTraceTestLog.Entry("AgentExecutor", "Intune Management Extension started", 1, T0.AddMinutes(80));
        Assert.Empty(AnalyzerHarness.RunCmTrace(new IntuneAgentHealthAnalyzer(), spreadOut, ImelogPath));
    }

    [Fact]
    public void IgnoresHealthyAgentMessagesAndNonIntuneLogs()
    {
        string healthy =
            CmTraceTestLog.Entry("AgentExecutor", "Device is enrolled in MDM", 1, T0) +
            CmTraceTestLog.Entry("AgentExecutor", "Policy refresh completed successfully", 1, T0.AddSeconds(1)) +
            CmTraceTestLog.Entry("AgentExecutor", "Policy sync completed without error", 1, T0.AddSeconds(2)) +
            CmTraceTestLog.Entry("AgentExecutor", "Proxy authentication succeeded", 1, T0.AddSeconds(3)) +
            CmTraceTestLog.Entry("AgentExecutor", "Certificate validation succeeded without error", 1, T0.AddSeconds(4));
        Assert.Empty(AnalyzerHarness.RunCmTrace(new IntuneAgentHealthAnalyzer(), healthy, ImelogPath));

        string configMgr = CmTraceTestLog.Entry("CcmExec", "Device is not enrolled in MDM", 3, T0);
        Assert.Empty(AnalyzerHarness.RunCmTrace(new IntuneAgentHealthAnalyzer(), configMgr,
            @"CCM\Logs\CcmExec.log"));
    }
}
