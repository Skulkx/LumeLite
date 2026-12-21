using LumeLite.Core.Models;
using LumeLite.Plugins.Analyzers;
using Xunit;

namespace LumeLite.Tests.Analyzers;

public class IntuneContentDownloadAnalyzerTests
{
    private const string AppLogPath = @"IntuneManagementExtension\Logs\AppWorkload.log";
    private const string AppId = "{11111111-1111-1111-1111-111111111111}";
    private const string ContentId = "{33333333-3333-3333-3333-333333333333}";

    private static readonly DateTime T0 = new(2026, 12, 21, 10, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void GroupsNotFoundWithAppContentPackageAndHost()
    {
        string log = CmTraceTestLog.Entry("AppWorkload",
            $"App ID: {AppId}: failed to download content {ContentId} " +
            "(ContosoClient.intunewin) from https://content.manage.microsoft.com/Content/Contoso: HTTP 404 Not Found",
            3, T0);

        var finding = Assert.Single(
            AnalyzerHarness.RunCmTrace(new IntuneContentDownloadAnalyzer(), log, AppLogPath));

        Assert.Equal("Intune Content Delivery", finding.AnalyzerName);
        Assert.Equal("Intune content not found (1x)", finding.Title);
        Assert.Equal(LogLevel.Error, finding.Severity);
        Assert.Contains($"app {AppId.Trim('{', '}')}", finding.Description);
        Assert.Contains($"content {ContentId}", finding.Description);
        Assert.Contains("package ContosoClient.intunewin", finding.Description);
        Assert.Contains("source content.manage.microsoft.com", finding.Description);
        Assert.Contains("uploaded", finding.SuggestedFix, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ClassifiesAccessDeniedAndForbidden()
    {
        string log = CmTraceTestLog.Entry("AppWorkload",
            "Downloading content failed: The remote server returned an error: (403) Forbidden", 3, T0);

        var finding = Assert.Single(
            AnalyzerHarness.RunCmTrace(new IntuneContentDownloadAnalyzer(), log, AppLogPath));

        Assert.Equal("Intune content access denied (1x)", finding.Title);
        Assert.Contains("proxy authentication", finding.SuggestedFix, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ClassifiesHashMismatch()
    {
        string log = CmTraceTestLog.Entry("AppWorkload",
            "Hash validation failed for ContosoClient.intunewin: SHA256 does not match", 3, T0);

        var finding = Assert.Single(
            AnalyzerHarness.RunCmTrace(new IntuneContentDownloadAnalyzer(), log, AppLogPath));

        Assert.Equal("Intune content hash mismatch (1x)", finding.Title);
        Assert.Contains("package ContosoClient.intunewin", finding.Description);
        Assert.Contains(".intunewin", finding.SuggestedFix);
    }

    [Fact]
    public void ClassifiesProxyNetworkAndDiskFull()
    {
        string log =
            CmTraceTestLog.Entry("AppWorkload",
                "Proxy authentication required (407) while downloading content", 3, T0) +
            CmTraceTestLog.Entry("AppWorkload",
                "Not enough disk space to extract ContosoClient.intunewin", 3, T0.AddSeconds(1));

        var results = AnalyzerHarness.RunCmTrace(new IntuneContentDownloadAnalyzer(), log, AppLogPath);

        Assert.Equal(2, results.Count);
        Assert.Contains(results, r => r.Title == "Intune content network or proxy error (1x)");
        Assert.Contains(results, r => r.Title == "Insufficient disk space for Intune content (1x)");
    }

    [Fact]
    public void DeliveryOptimizationFallbackIsAWarning()
    {
        string log = CmTraceTestLog.Entry("AppWorkload",
            "Delivery Optimization download failed, falling back to HTTP", 2, T0);

        var finding = Assert.Single(
            AnalyzerHarness.RunCmTrace(new IntuneContentDownloadAnalyzer(), log, AppLogPath));

        Assert.Equal("Delivery Optimization download failed (1x)", finding.Title);
        Assert.Equal(LogLevel.Warning, finding.Severity);
    }

    [Fact]
    public void ReportsRetryLoopOnlyFromThreeRetries()
    {
        string two = CmTraceTestLog.Entry("AppWorkload",
                         "Retrying download of ContosoClient.intunewin (attempt 1)", 2, T0) +
                     CmTraceTestLog.Entry("AppWorkload",
                         "Retrying download of ContosoClient.intunewin (attempt 2)", 2, T0.AddSeconds(1));
        Assert.Empty(AnalyzerHarness.RunCmTrace(new IntuneContentDownloadAnalyzer(), two, AppLogPath));

        string three = two + CmTraceTestLog.Entry("AppWorkload",
            "Retrying download of ContosoClient.intunewin (attempt 3)", 2, T0.AddSeconds(2));
        var finding = Assert.Single(
            AnalyzerHarness.RunCmTrace(new IntuneContentDownloadAnalyzer(), three, AppLogPath));

        Assert.Equal("Repeated Intune content download retries (3x)", finding.Title);
        Assert.Equal(LogLevel.Warning, finding.Severity);
        Assert.Equal(3, finding.RelatedEntryIds.Count);
    }

    [Fact]
    public void ClassifiesGenericIntuneWinDownloadFailure()
    {
        string log = CmTraceTestLog.Entry("AppWorkload",
            "Failed to download ContosoClient.intunewin from https://content.manage.microsoft.com/Content",
            3, T0);

        var finding = Assert.Single(
            AnalyzerHarness.RunCmTrace(new IntuneContentDownloadAnalyzer(), log, AppLogPath));

        Assert.Equal("Intune content download failed (1x)", finding.Title);
        Assert.Contains("source content.manage.microsoft.com", finding.Description);
    }

    [Fact]
    public void IgnoresHealthyDeliveryOptimizationLines()
    {
        string log = CmTraceTestLog.Entry("AppWorkload",
            "Delivery Optimization completed without error", 1, T0);

        Assert.Empty(AnalyzerHarness.RunCmTrace(new IntuneContentDownloadAnalyzer(), log, AppLogPath));
    }

    [Fact]
    public void IgnoresScriptAccessDeniedAndNonIntuneLogs()
    {
        string scriptLog = CmTraceTestLog.Entry("AppWorkload",
            "Detection script failed: Access is denied", 3, T0);
        Assert.Empty(AnalyzerHarness.RunCmTrace(new IntuneContentDownloadAnalyzer(), scriptLog, AppLogPath));

        string configMgrLog = CmTraceTestLog.Entry("ContentTransferManager",
            "Failed to download content: HTTP 404 Not Found", 3, T0);
        Assert.Empty(AnalyzerHarness.RunCmTrace(new IntuneContentDownloadAnalyzer(), configMgrLog,
            @"CCM\Logs\ContentTransferManager.log"));
    }
}
