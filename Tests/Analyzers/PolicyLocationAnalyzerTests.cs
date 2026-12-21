using LumeLite.Core.Models;
using LumeLite.Plugins.Analyzers;
using Xunit;

namespace LumeLite.Tests.Analyzers;

public class PolicyLocationAnalyzerTests
{
    private static readonly DateTime T0 = new(2026, 12, 21, 10, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void DetectsMissingBoundaryGroupAndDistributionPoint()
    {
        string log =
            CmTraceTestLog.Entry("LocationServices",
                "Client is not in any boundary group for content request.", 2, T0) +
            CmTraceTestLog.Entry("LocationServices",
                "No distribution point found for content {11111111-2222-3333-4444-555555555555}.",
                2, T0.AddSeconds(1));

        var results = AnalyzerHarness.RunCmTrace(new PolicyLocationAnalyzer(), log,
            @"CCM\Logs\LocationServices.log");

        Assert.Equal(2, results.Count);
        Assert.Contains(results, r => r.Title == "No boundary group matched the client (1x)"
                                      && r.Severity == LogLevel.Error);
        Assert.Contains(results, r => r.Title == "No distribution point available (1x)");
    }

    [Fact]
    public void DetectsUnavailableManagementPoint()
    {
        string log = CmTraceTestLog.Entry("CcmExec",
            "Management point is not available: https://mp01.contoso.com", 3, T0);

        var finding = Assert.Single(
            AnalyzerHarness.RunCmTrace(new PolicyLocationAnalyzer(), log, @"CCM\Logs\CcmExec.log"));

        Assert.Equal("Management point unavailable (1x)", finding.Title);
        Assert.Contains("Management point is not available", finding.Description);
        Assert.Contains("management point", finding.SuggestedFix, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DetectsPolicyRetrievalFailure()
    {
        string log = CmTraceTestLog.Entry("PolicyAgent",
            "Failed to get policy assignment from management point, HTTP 500", 3, T0);

        var finding = Assert.Single(
            AnalyzerHarness.RunCmTrace(new PolicyLocationAnalyzer(), log, @"CCM\Logs\PolicyAgent.log"));

        Assert.Equal("Policy retrieval failed (1x)", finding.Title);
    }

    [Fact]
    public void DetectsCertificateAndTlsFailures()
    {
        string log =
            CmTraceTestLog.Entry("PolicyAgent", "Client certificate validation failed: expired", 3, T0) +
            CmTraceTestLog.Entry("CcmExec", "TLS handshake failed with error 0x80072F8F", 3, T0.AddSeconds(1));

        var finding = Assert.Single(
            AnalyzerHarness.RunCmTrace(new PolicyLocationAnalyzer(), log, @"CCM\Logs\PolicyAgent.log"));
        Assert.Equal("Certificate or TLS failure (2x)", finding.Title);
    }

    [Fact]
    public void IncludesTaskSequenceLogsAndIgnoresIntuneLogs()
    {
        const string message = "No boundary group found for the client.";
        var ts = AnalyzerHarness.RunCmTrace(new PolicyLocationAnalyzer(),
            CmTraceTestLog.Entry("TSManager", message, 2, T0), "smsts.log");
        Assert.Single(ts);

        var intune = AnalyzerHarness.RunCmTrace(new PolicyLocationAnalyzer(),
            CmTraceTestLog.Entry("AppWorkload", message, 2, T0),
            @"IntuneManagementExtension\Logs\AppWorkload.log");
        Assert.Empty(intune);
    }

    [Fact]
    public void IgnoresHealthyPolicyAndManagementPointMessages()
    {
        string log =
            CmTraceTestLog.Entry("PolicyAgent", "Successfully retrieved policy from management point", 1, T0) +
            CmTraceTestLog.Entry("LocationServices", "Boundary group matched: Office LAN", 1, T0.AddSeconds(1));

        Assert.Empty(AnalyzerHarness.RunCmTrace(new PolicyLocationAnalyzer(), log,
            @"CCM\Logs\PolicyAgent.log"));
    }

    [Fact]
    public void IgnoresPolicyLikeTextOutsidePolicyAndLocationComponents()
    {
        string log = CmTraceTestLog.Entry("ContentTransferManager",
            "TLS handshake failed with error 0x80072F8F while downloading content", 3, T0);

        Assert.Empty(AnalyzerHarness.RunCmTrace(new PolicyLocationAnalyzer(), log,
            @"CCM\Logs\ContentTransferManager.log"));
    }
}
