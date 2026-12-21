using System.Text;
using LumeLite.Core.Interfaces;
using LumeLite.Core.Models;
using LumeLite.Core.Services;
using LumeLite.Core.Storage;
using LumeLite.Plugins.Analyzers;
using LumeLite.Plugins.Parsers;
using Xunit;

namespace LumeLite.Tests.Analyzers;

public class IntuneAndCmTraceIntegrationTests
{
    private const string AppLogPath = @"IntuneManagementExtension\Logs\AppWorkload.log";
    private const string AppId = "{11111111-1111-1111-1111-111111111111}";
    private const string ContentId = "{33333333-3333-3333-3333-333333333333}";
    private static readonly DateTime T0 = new(2026, 12, 21, 10, 0, 0, DateTimeKind.Utc);

    private static Func<IRecordAnalyzer>[] AllAnalyzers() =>
    [
        () => new KnownErrorPatternAnalyzer(),
        () => new RepeatedMessageAnalyzer(),
        () => new TaskSequenceFailureAnalyzer(),
        () => new ContentDeliveryAnalyzer(),
        () => new PolicyLocationAnalyzer(),
        () => new TaskSequenceStallAnalyzer(),
        () => new IntuneAppResultAnalyzer(),
        () => new IntuneScriptAnalyzer(),
        () => new IntuneContentDownloadAnalyzer(),
        () => new IntuneAgentHealthAnalyzer(),
    ];

    private static async Task<List<AnalysisResult>> RunAsync(string content, string relativePath)
    {
        string root = Path.Combine(Path.GetTempPath(), $"mlv2-integration-{Guid.NewGuid():N}");
        string path = Path.Combine(root, relativePath);
        string? directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        File.WriteAllText(path, content, new UTF8Encoding(false));
        try
        {
            var analyzers = new AnalyzerRegistry([], AllAnalyzers());
            using var service = new LogService(
                new ParserRegistry([new CmTraceLogParser()]), analyzers);
            await service.LoadFileAsync(path);

            AnalysisRun run = service.RunAnalysis(
                new LogScanContext(service.Store), service.GetSources());
            return run.Results.ToList();
        }
        finally { try { Directory.Delete(root, recursive: true); } catch { /* best effort */ } }
    }

    private static string Noise(int count, DateTime start)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < count; i++)
        {
            sb.Append(CmTraceTestLog.Entry("TSManager",
                $"Task sequence progress heartbeat {i}", 1, start.AddSeconds(i)));
        }
        return sb.ToString();
    }

    [Fact]
    public async Task TaskSequenceLogYieldsSpecificFindingsWithoutGenericDuplicates()
    {
        string log =
            Noise(70, T0.AddSeconds(1)) +
            CmTraceTestLog.Entry("TSManager", "Executing command line: setup.exe /quiet", 1, T0.AddSeconds(71)) +
            CmTraceTestLog.Entry("TSManager",
                $"Access is denied while downloading content {ContentId} from " +
                "https://dp01.contoso.com/CCMContent: HTTP 403 Forbidden", 3, T0.AddSeconds(76)) +
            CmTraceTestLog.Entry("TSManager", "Failed to install application Contoso Client", 3, T0.AddSeconds(81)) +
            CmTraceTestLog.Entry("TSManager", "Process completed with exit code 1603.", 1, T0.AddSeconds(82)) +
            CmTraceTestLog.Entry("TSManager", "Failed to run task sequence.", 3, T0.AddSeconds(83));

        var results = await RunAsync(log, "smsts.log");

        Assert.Equal(2, results.Count);
        Assert.Contains(results, r => r.AnalyzerName == "Task Sequence Failures"
                                      && r.Title == "Task sequence failed (1603)");
        Assert.Contains(results, r => r.AnalyzerName == "Content Delivery"
                                      && r.Title == "Access denied delivering content (1x)");
        Assert.DoesNotContain(results, r => r.AnalyzerName is "Known Error Patterns" or "Repeated Message Detection");
    }

    [Fact]
    public async Task RepeatedIntuneContentFailuresAreAggregatedAndGenericRepeatsSuppressed()
    {
        var log = new StringBuilder();
        log.Append(CmTraceTestLog.Entry("AppWorkload", $"App ID: {AppId}, App Name: Contoso Client", 1, T0));
        for (int i = 0; i < 12; i++)
        {
            log.Append(CmTraceTestLog.Entry("AppWorkload",
                "Failed to download content for app: HTTP 404 Not Found", 3, T0.AddSeconds(i + 1)));
        }
        log.Append(CmTraceTestLog.Entry("AppWorkload",
            "Failed to download ContosoClient.intunewin: Access is denied (0x80070005)",
            3, T0.AddSeconds(20)));

        var results = await RunAsync(log.ToString(), AppLogPath);

        Assert.Equal(2, results.Count);
        Assert.Contains(results, r => r.AnalyzerName == "Intune Content Delivery"
                                      && r.Title == "Intune content not found (12x)");
        Assert.Contains(results, r => r.AnalyzerName == "Intune Content Delivery"
                                      && r.Title == "Intune content access denied (1x)");
        Assert.DoesNotContain(results, r => r.AnalyzerName is "Known Error Patterns" or "Repeated Message Detection");
    }

    [Fact]
    public async Task GenericFindingsRemainWhenNoSpecificAnalyzerCoversThem()
    {
        string log =
            Noise(30, T0.AddSeconds(1)) +
            CmTraceTestLog.Entry("TSManager", "OutOfMemoryException: cannot allocate memory", 3, T0);

        var finding = Assert.Single(await RunAsync(log, "smsts.log"));

        Assert.Equal("Known Error Patterns", finding.AnalyzerName);
        Assert.StartsWith("Out of Memory", finding.Title);
    }

    [Fact]
    public async Task UncoveredRepeatedMessagesRemain()
    {
        var log = new StringBuilder();
        for (int i = 0; i < 12; i++)
        {
            log.Append(CmTraceTestLog.Entry("TSManager",
                "Unexpected failure", 3, T0.AddSeconds(i)));
        }

        var finding = Assert.Single(await RunAsync(log.ToString(), "smsts.log"));

        Assert.Equal("Repeated Message Detection", finding.AnalyzerName);
        Assert.Contains("12x", finding.Title);
    }
}
