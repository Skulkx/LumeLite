using LumeLite.Core.Models;
using LumeLite.Plugins.Analyzers;
using Xunit;

namespace LumeLite.Tests.Analyzers;

public class ContentDeliveryAnalyzerTests
{
    private const string ContentLogPath = @"CCM\Logs\ContentTransferManager.log";
    private const string ContentId1 = "{11111111-2222-3333-4444-555555555555}";
    private const string ContentId2 = "{AAAAAAAA-BBBB-CCCC-DDDD-EEEEEEEEEEEE}";

    private static readonly DateTime T0 = new(2026, 12, 21, 10, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void GroupsNotFoundErrorsWithContentIdAndDistributionPoint()
    {
        string log =
            CmTraceTestLog.Entry("ContentTransferManager",
                $"Downloading content {ContentId1} from https://dp01.contoso.com/CCMContent", 1, T0) +
            CmTraceTestLog.Entry("ContentTransferManager",
                $"Failed to download content {ContentId1} from https://dp01.contoso.com/CCMContent: HTTP 404 Not Found",
                3, T0.AddSeconds(1)) +
            CmTraceTestLog.Entry("ContentTransferManager",
                $"The content {ContentId2} was not found on the distribution point \\\\dp02\\Content$",
                3, T0.AddSeconds(2));

        var results = AnalyzerHarness.RunCmTrace(new ContentDeliveryAnalyzer(), log, ContentLogPath);

        var finding = Assert.Single(results);
        Assert.Equal("Content Delivery", finding.AnalyzerName);
        Assert.Equal("Content not found on distribution point (2x)", finding.Title);
        Assert.Equal(LogLevel.Error, finding.Severity);
        Assert.Contains($"content {ContentId1} on dp01.contoso.com", finding.Description);
        Assert.Contains($"content {ContentId2} on dp02", finding.Description);
        Assert.Contains("distributed", finding.SuggestedFix, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(2, finding.RelatedEntryIds.Count);
    }

    [Fact]
    public void ClassifiesAccessDeniedFromTextCodesAndHttpAuth()
    {
        string log =
            CmTraceTestLog.Entry("ContentTransferManager",
                "Access is denied while reading \\\\dp01\\Content$", 3, T0) +
            CmTraceTestLog.Entry("ContentTransferManager",
                "Download failed: 0x80070005", 3, T0.AddSeconds(1));

        var results = AnalyzerHarness.RunCmTrace(new ContentDeliveryAnalyzer(), log, ContentLogPath);

        var finding = Assert.Single(results);
        Assert.Equal("Access denied delivering content (2x)", finding.Title);
        Assert.Contains("source dp01", finding.Description);
        Assert.Contains("permissions", finding.SuggestedFix, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ClassifiesNetworkTimeout()
    {
        string log = CmTraceTestLog.Entry("ContentTransferManager",
            "Download of content failed: The operation timed out (0x80072EE2)", 3, T0);

        var finding = Assert.Single(
            AnalyzerHarness.RunCmTrace(new ContentDeliveryAnalyzer(), log, ContentLogPath));

        Assert.Equal("Network error delivering content (1x)", finding.Title);
        Assert.Equal(LogLevel.Error, finding.Severity);
    }

    [Fact]
    public void ClassifiesHashMismatchDiskFullCancelledAndGenericDownloadFailure()
    {
        string log =
            CmTraceTestLog.Entry("ContentTransferManager",
                $"Content hash mismatch for {ContentId1} from https://dp01.contoso.com/CCMContent",
                3, T0) +
            CmTraceTestLog.Entry("CAS",
                $"Not enough disk space to stage content {ContentId1}", 3, T0.AddSeconds(1)) +
            CmTraceTestLog.Entry("ContentTransferManager",
                $"BITS job for content {ContentId1} was cancelled", 2, T0.AddSeconds(2)) +
            CmTraceTestLog.Entry("ContentTransferManager",
                "Failed to download content from https://dp01.contoso.com/CCMContent", 3, T0.AddSeconds(3));

        var results = AnalyzerHarness.RunCmTrace(new ContentDeliveryAnalyzer(), log, ContentLogPath);

        Assert.Equal(4, results.Count);
        Assert.Contains(results, r => r.Title == "Content hash mismatch (1x)" && r.Severity == LogLevel.Error);
        Assert.Contains(results, r => r.Title == "Insufficient disk space for content (1x)");
        Assert.Contains(results, r => r.Title == "Content transfer cancelled (1x)"
                                      && r.Severity == LogLevel.Warning);
        Assert.Contains(results, r => r.Title == "Content download failed (1x)");
    }

    [Fact]
    public void IncludesContentFromTaskSequenceLogsEvenWithoutContentComponentName()
    {
        string log = CmTraceTestLog.Entry("TSManager",
            $"Content not found for {ContentId1} on https://dp01.contoso.com/CCMContent", 3, T0);

        var finding = Assert.Single(
            AnalyzerHarness.RunCmTrace(new ContentDeliveryAnalyzer(), log, "smsts.log"));

        Assert.Equal("Content not found on distribution point (1x)", finding.Title);
    }

    [Fact]
    public void IgnoresContentWordsInOtherComponentsAndIntuneLogs()
    {
        string message = $"Content not found for {ContentId1} on https://dp01.contoso.com/CCMContent";

        string policyLog = CmTraceTestLog.Entry("PolicyAgent", message, 3, T0);
        Assert.Empty(AnalyzerHarness.RunCmTrace(new ContentDeliveryAnalyzer(), policyLog,
            @"CCM\Logs\PolicyAgent.log"));

        string intuneLog = CmTraceTestLog.Entry("ContentTransferManager", message, 3, T0);
        Assert.Empty(AnalyzerHarness.RunCmTrace(new ContentDeliveryAnalyzer(), intuneLog,
            @"IntuneManagementExtension\Logs\AppWorkload.log"));
    }

    [Fact]
    public void IgnoresBenignDownloadAndTimeoutConfigurationLines()
    {
        string log =
            CmTraceTestLog.Entry("ContentTransferManager", "Content download completed successfully", 1, T0) +
            CmTraceTestLog.Entry("ContentTransferManager", "Download timeout setting is 60 minutes", 1, T0.AddSeconds(1));

        Assert.Empty(AnalyzerHarness.RunCmTrace(new ContentDeliveryAnalyzer(), log, ContentLogPath));
    }
}
