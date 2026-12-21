using LumeLite.Core.Models;
using LumeLite.Plugins.Analyzers;
using Xunit;

namespace LumeLite.Tests.Analyzers;

public class IntuneScriptAnalyzerTests
{
    private const string AppLogPath = @"IntuneManagementExtension\Logs\AppWorkload.log";
    private static readonly DateTime T0 = new(2026, 12, 21, 10, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void ClassifiesPowerShellParseAndCmdletErrors()
    {
        string log = CmTraceTestLog.Entry("AppWorkload",
            "Detection script failed: The term 'Get-Foo' is not recognized as the name of a cmdlet",
            3, T0);

        var finding = Assert.Single(
            AnalyzerHarness.RunCmTrace(new IntuneScriptAnalyzer(), log, AppLogPath));

        Assert.Equal("Intune Script Errors", finding.AnalyzerName);
        Assert.Equal("Detection/requirement script syntax or cmdlet error (1x)", finding.Title);
        Assert.Equal(LogLevel.Error, finding.Severity);
        Assert.Contains("PowerShell", finding.SuggestedFix, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ClassifiesTimeoutsAccessDeniedContextAndGenericFailure()
    {
        string log =
            CmTraceTestLog.Entry("AppWorkload", "Detection script timed out after 60 seconds", 3, T0) +
            CmTraceTestLog.Entry("AppWorkload", "Requirement script failed: Access is denied to C:\\ProgramData\\app",
                3, T0.AddSeconds(1)) +
            CmTraceTestLog.Entry("AppWorkload",
                "Detection script failed in 32-bit PowerShell context: module not found", 3, T0.AddSeconds(2)) +
            CmTraceTestLog.Entry("AppWorkload", "Detection script exited with code 1", 3, T0.AddSeconds(3));

        var results = AnalyzerHarness.RunCmTrace(new IntuneScriptAnalyzer(), log, AppLogPath);

        Assert.Equal(4, results.Count);
        Assert.Contains(results, r => r.Title == "Detection/requirement script timed out (1x)");
        Assert.Contains(results, r => r.Title == "Detection/requirement script access denied (1x)");
        Assert.Contains(results, r => r.Title == "Detection/requirement script context error (1x)");
        Assert.Contains(results, r => r.Title == "Detection/requirement script failed (1x)");
    }

    [Fact]
    public void GroupsRepeatedScriptFailuresWithCountAndSamples()
    {
        string log =
            CmTraceTestLog.Entry("AppWorkload", "Requirement script exited with code 1", 3, T0) +
            CmTraceTestLog.Entry("AppWorkload", "Requirement script exited with code 2", 3, T0.AddSeconds(1));

        var finding = Assert.Single(
            AnalyzerHarness.RunCmTrace(new IntuneScriptAnalyzer(), log, AppLogPath));

        Assert.Equal("Detection/requirement script failed (2x)", finding.Title);
        Assert.Equal(2, finding.RelatedEntryIds.Count);
        Assert.Contains("code 1", finding.Description);
        Assert.Contains("code 2", finding.Description);
    }

    [Fact]
    public void IgnoresHealthyScriptMessagesAndInstallersWithoutScriptContext()
    {
        string healthy = CmTraceTestLog.Entry("AppWorkload",
            "Detection script exited with code 0", 1, T0);
        Assert.Empty(AnalyzerHarness.RunCmTrace(new IntuneScriptAnalyzer(), healthy, AppLogPath));

        string installerLog = CmTraceTestLog.Entry("AppWorkload",
            "Installation failed with error code 1603", 3, T0);
        Assert.Empty(AnalyzerHarness.RunCmTrace(new IntuneScriptAnalyzer(), installerLog, AppLogPath));

        string healthLog = CmTraceTestLog.Entry("HealthScripts",
            "Detection script exited with code 1", 3, T0);
        Assert.Empty(AnalyzerHarness.RunCmTrace(new IntuneScriptAnalyzer(), healthLog,
            @"IntuneManagementExtension\Logs\HealthScripts.log"));
    }
}
