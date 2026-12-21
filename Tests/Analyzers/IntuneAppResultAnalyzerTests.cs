using LumeLite.Core.Models;
using LumeLite.Plugins.Analyzers;
using Xunit;

namespace LumeLite.Tests.Analyzers;

public class IntuneAppResultAnalyzerTests
{
    private const string AppLogPath = @"IntuneManagementExtension\Logs\AppWorkload.log";
    private const string AppId = "{11111111-1111-1111-1111-111111111111}";
    private const string OtherAppId = "{22222222-2222-2222-2222-222222222222}";

    private static readonly DateTime T0 = new(2026, 12, 21, 10, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void GroupsInstallFailurePerAppWithExitCodeAndCommand()
    {
        string log =
            CmTraceTestLog.Entry("AppWorkload", $"App ID: {AppId}, App Name: Contoso Client", 1, T0) +
            CmTraceTestLog.Entry("AppWorkload", "Command line: msiexec.exe /i Contoso.msi /qn", 1, T0.AddSeconds(1)) +
            CmTraceTestLog.Entry("AppWorkload", "Process exited with code 1603.", 3, T0.AddSeconds(2));

        var results = AnalyzerHarness.RunCmTrace(new IntuneAppResultAnalyzer(), log, AppLogPath);

        var finding = Assert.Single(results);
        Assert.Equal("Intune App Results", finding.AnalyzerName);
        Assert.Equal("Intune app install failed: Contoso Client (1603)", finding.Title);
        Assert.Equal(LogLevel.Error, finding.Severity);
        Assert.Contains("Fatal error during installation (MSI 1603)", finding.Description);
        Assert.Contains("msiexec.exe /i Contoso.msi /qn", finding.Description);
        Assert.Contains("MSI log", finding.SuggestedFix);
        Assert.Equal(2, finding.RelatedEntryIds.Count);
    }

    [Fact]
    public void InstalledButNotDetectedIsDistinguishedFromInstallFailure()
    {
        string log =
            CmTraceTestLog.Entry("AppWorkload", $"App ID: {AppId}, App Name: Contoso Client", 1, T0) +
            CmTraceTestLog.Entry("AppWorkload", "Command line: setup.exe /quiet", 1, T0.AddSeconds(1)) +
            CmTraceTestLog.Entry("AppWorkload", "Installation completed successfully", 1, T0.AddSeconds(2)) +
            CmTraceTestLog.Entry("AppWorkload",
                "Application was not detected after installation completed successfully (0x87D1041C)",
                3, T0.AddSeconds(3));

        var results = AnalyzerHarness.RunCmTrace(new IntuneAppResultAnalyzer(), log, AppLogPath);

        var finding = Assert.Single(results);
        Assert.Equal("Intune app installed but not detected: Contoso Client", finding.Title);
        Assert.Equal(LogLevel.Error, finding.Severity);
        Assert.Contains("installer completed successfully", finding.Description);
        Assert.Contains("detection rule", finding.SuggestedFix, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(2, finding.RelatedEntryIds.Count);
    }

    [Fact]
    public void RequirementNotMetProducesInfoFinding()
    {
        string log =
            CmTraceTestLog.Entry("AppWorkload", $"App ID: {AppId}, App Name: Contoso Client", 1, T0) +
            CmTraceTestLog.Entry("AppWorkload",
                "Requirement rule not met: OS version is lower than required.", 2, T0.AddSeconds(1));

        var results = AnalyzerHarness.RunCmTrace(new IntuneAppResultAnalyzer(), log, AppLogPath);

        var finding = Assert.Single(results);
        Assert.Equal("Intune app not applicable: Contoso Client", finding.Title);
        Assert.Equal(LogLevel.Info, finding.Severity);
        Assert.Contains("requirement rule was not met", finding.Description);
        Assert.Contains("requirement", finding.SuggestedFix, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ScriptExitCodeDoesNotBecomeInstallFailure()
    {
        string log =
            CmTraceTestLog.Entry("AppWorkload", $"App ID: {AppId}, App Name: Contoso Client", 1, T0) +
            CmTraceTestLog.Entry("AppWorkload", "Detection script exited with code 1", 3, T0.AddSeconds(1));

        var results = AnalyzerHarness.RunCmTrace(new IntuneAppResultAnalyzer(), log, AppLogPath);

        var finding = Assert.Single(results);
        Assert.Equal("Intune app detection failed: Contoso Client", finding.Title);
        Assert.DoesNotContain("install failed", finding.Title, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Detection script exited with code 1", finding.Description);
        Assert.Contains("detection rule/script", finding.SuggestedFix, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ReportsInstallTimeout()
    {
        string log =
            CmTraceTestLog.Entry("AppWorkload", $"App ID: {AppId}, App Name: Contoso Client", 1, T0) +
            CmTraceTestLog.Entry("AppWorkload", "Installation timed out after 60 minutes", 3, T0.AddSeconds(1));

        var finding = Assert.Single(
            AnalyzerHarness.RunCmTrace(new IntuneAppResultAnalyzer(), log, AppLogPath));

        Assert.Equal("Intune app install timed out: Contoso Client", finding.Title);
        Assert.Contains("increase the app install timeout", finding.SuggestedFix);
    }

    [Fact]
    public void HealthyInstallAndDetectionProduceNoFinding()
    {
        string log =
            CmTraceTestLog.Entry("AppWorkload", $"App ID: {AppId}, App Name: Contoso Client", 1, T0) +
            CmTraceTestLog.Entry("AppWorkload", "Command line: setup.exe /quiet", 1, T0.AddSeconds(1)) +
            CmTraceTestLog.Entry("AppWorkload", "Installation succeeded", 1, T0.AddSeconds(2)) +
            CmTraceTestLog.Entry("AppWorkload", "Application detected", 1, T0.AddSeconds(3));

        Assert.Empty(AnalyzerHarness.RunCmTrace(new IntuneAppResultAnalyzer(), log, AppLogPath));
    }

    [Fact]
    public void AggregatesMultipleAppsSeparately()
    {
        string log =
            CmTraceTestLog.Entry("AppWorkload", $"App ID: {AppId}, App Name: Contoso Client", 1, T0) +
            CmTraceTestLog.Entry("AppWorkload", "Install failed with error code 1603", 3, T0.AddSeconds(1)) +
            CmTraceTestLog.Entry("AppWorkload", $"App ID: {OtherAppId}, App Name: Second App", 1, T0.AddSeconds(2)) +
            CmTraceTestLog.Entry("AppWorkload", "Requirement rule not met", 2, T0.AddSeconds(3));

        var results = AnalyzerHarness.RunCmTrace(new IntuneAppResultAnalyzer(), log, AppLogPath);

        Assert.Equal(2, results.Count);
        Assert.Contains(results, r => r.Title == "Intune app install failed: Contoso Client (1603)");
        Assert.Contains(results, r => r.Title == "Intune app not applicable: Second App");
    }

    [Fact]
    public void IgnoresNonIntunePathsAndNonAppIntuneLogs()
    {
        string message = $"App ID: {AppId}, App Name: Contoso Client";
        string failure = "Install failed with error code 1603";

        Assert.Empty(AnalyzerHarness.RunCmTrace(new IntuneAppResultAnalyzer(),
            CmTraceTestLog.Entry("AppWorkload", message, 1, T0) +
            CmTraceTestLog.Entry("AppWorkload", failure, 3, T0.AddSeconds(1)),
            @"CCM\Logs\AppEnforce.log"));

        Assert.Empty(AnalyzerHarness.RunCmTrace(new IntuneAppResultAnalyzer(),
            CmTraceTestLog.Entry("HealthScripts", message, 1, T0) +
            CmTraceTestLog.Entry("HealthScripts", failure, 3, T0.AddSeconds(1)),
            @"IntuneManagementExtension\Logs\HealthScripts.log"));
    }
}
