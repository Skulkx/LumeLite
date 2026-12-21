using LumeLite.Plugins.Analyzers;
using Xunit;

namespace LumeLite.Tests.Analyzers;

public class ExitCodeDiagnosisTests
{
    [Theory]
    [InlineData("0", 0u)]
    [InlineData("1603", 1603u)]
    [InlineData(" 3010 ", 3010u)]
    [InlineData("0x80070005", 0x80070005u)]
    [InlineData("0X87D1041C", 0x87D1041Cu)]
    [InlineData("-2147024891", 0x80070005u)]
    [InlineData("-1", 0xFFFFFFFFu)]
    [InlineData("4294967295", 4294967295u)]
    public void ParsesKnownTokenForms(string token, uint expected)
    {
        Assert.True(ExitCodeDiagnosis.TryParseToken(token, out uint code));
        Assert.Equal(expected, code);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("0x")]
    [InlineData("0xZZ")]
    [InlineData("abc")]
    [InlineData("12.5")]
    [InlineData("1603;")]
    [InlineData("4294967296")]
    [InlineData("-2147483649")]
    [InlineData("0x123456789")]
    public void RejectsMalformedOrOutOfRangeTokens(string token)
        => Assert.False(ExitCodeDiagnosis.TryParseToken(token, out _));

    [Fact]
    public void SuccessCodesAreMarkedAsSucceeded()
    {
        var zero = ExitCodeDiagnosis.Interpret(0);
        Assert.Equal(ExitCodeKind.Success, zero.Kind);
        Assert.True(zero.Succeeded);
        Assert.False(zero.RebootRequired);

        var reboot = ExitCodeDiagnosis.Interpret(3010);
        Assert.Equal(ExitCodeKind.SuccessRebootRequired, reboot.Kind);
        Assert.True(reboot.Succeeded);
        Assert.True(reboot.RebootRequired);
        Assert.Contains("reboot", reboot.Summary, StringComparison.OrdinalIgnoreCase);

        var initiated = ExitCodeDiagnosis.Interpret(1641);
        Assert.Equal(ExitCodeKind.SuccessRebootRequired, initiated.Kind);
        Assert.True(initiated.Succeeded);
        Assert.True(initiated.RebootRequired);
    }

    [Theory]
    [InlineData(1602u, ExitCodeKind.MsiFailure, "cancelled")]
    [InlineData(1603u, ExitCodeKind.MsiFailure, "Fatal error")]
    [InlineData(1618u, ExitCodeKind.MsiFailure, "already in progress")]
    [InlineData(1619u, ExitCodeKind.MsiFailure, "could not be opened")]
    [InlineData(0x80070002u, ExitCodeKind.WindowsFailure, "cannot find the file")]
    [InlineData(0x80070005u, ExitCodeKind.WindowsFailure, "Access is denied")]
    [InlineData(0x80070070u, ExitCodeKind.WindowsFailure, "disk space")]
    [InlineData(0x80072EE2u, ExitCodeKind.WindowsFailure, "timed out")]
    [InlineData(0x80072EFDu, ExitCodeKind.WindowsFailure, "could not be established")]
    [InlineData(0x80070643u, ExitCodeKind.WindowsFailure, "MSI 1603")]
    [InlineData(0x80070652u, ExitCodeKind.WindowsFailure, "MSI 1618")]
    [InlineData(0x80004005u, ExitCodeKind.HResultFailure, "E_FAIL")]
    [InlineData(0xC0000005u, ExitCodeKind.Crash, "Access violation")]
    [InlineData(0xE0434352u, ExitCodeKind.Crash, ".NET exception")]
    [InlineData(0x87D1041C, ExitCodeKind.IntuneFailure, "not detected")]
    public void KnownFailuresCarrySummaryAndSuggestion(uint code, ExitCodeKind kind, string summaryPart)
    {
        var explanation = ExitCodeDiagnosis.Interpret(code);

        Assert.Equal(code, explanation.Code);
        Assert.Equal(kind, explanation.Kind);
        Assert.False(explanation.Succeeded);
        Assert.False(explanation.RebootRequired);
        Assert.Contains(summaryPart, explanation.Summary, StringComparison.OrdinalIgnoreCase);
        Assert.False(string.IsNullOrWhiteSpace(explanation.Suggestion));
    }

    [Fact]
    public void DetectionFailureSuggestsFixingTheDetectionRule()
    {
        var explanation = ExitCodeDiagnosis.Interpret(0x87D1041C);

        Assert.Contains("detection rule", explanation.Suggestion, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void UnknownCodesStayUnknownAndAreNotGuessed()
    {
        var unknown = ExitCodeDiagnosis.Interpret(12345);
        Assert.Equal(ExitCodeKind.Unknown, unknown.Kind);
        Assert.False(unknown.Succeeded);
        Assert.Equal("0x00003039", unknown.HexText);
        Assert.Contains("no built-in meaning", unknown.Summary);

        var hresult = ExitCodeDiagnosis.Interpret(0x81234567);
        Assert.Equal(ExitCodeKind.HResultFailure, hresult.Kind);
        Assert.Contains("0x81234567", hresult.Summary);

        var windows = ExitCodeDiagnosis.Interpret(0x80079999);
        Assert.Equal(ExitCodeKind.WindowsFailure, windows.Kind);
        Assert.Contains("39321", windows.Summary);

        var intune = ExitCodeDiagnosis.Interpret(0x87D1ABCD);
        Assert.Equal(ExitCodeKind.IntuneFailure, intune.Kind);
        Assert.Contains("0x87D1ABCD", intune.Summary);

        var crash = ExitCodeDiagnosis.Interpret(0xC0001234);
        Assert.Equal(ExitCodeKind.Crash, crash.Kind);
        Assert.Contains("0xC0001234", crash.Summary);
    }

    [Fact]
    public void InterpretsSignedDecimalHResultToken()
    {
        Assert.True(ExitCodeDiagnosis.TryInterpretToken("-2147024891", out var explanation));
        Assert.Equal(0x80070005u, explanation.Code);
        Assert.Equal(ExitCodeKind.WindowsFailure, explanation.Kind);

        Assert.False(ExitCodeDiagnosis.TryInterpretToken("not-a-code", out _));
    }

    [Fact]
    public void CodeTextUsesDecimalForMsiCodesAndHexForHResults()
    {
        Assert.Equal("1603", ExitCodeDiagnosis.Interpret(1603).CodeText);
        Assert.Equal("0x80070005", ExitCodeDiagnosis.Interpret(0x80070005).CodeText);
    }

    [Theory]
    [InlineData("Process completed with exit code 1603.", 1603u)]
    [InlineData("Installed application failed with error code 0x87D1041C", 0x87D1041Cu)]
    [InlineData("exited with code -2147024891", 0x80070005u)]
    [InlineData("Return code: 3010", 3010u)]
    [InlineData("completed with error 0x80070005", 0x80070005u)]
    [InlineData("exit status = 1618", 1618u)]
    public void ExtractsExplicitCodesFromMessages(string message, uint expected)
    {
        Assert.True(ExitCodeDiagnosis.TryExtractCode(message, out uint code));
        Assert.Equal(expected, code);
    }

    [Fact]
    public void UsesTheLastExplicitCodeInAMessage()
    {
        Assert.True(ExitCodeDiagnosis.TryExtractCode(
            "first exit code 1, then error code 1603", out uint code));
        Assert.Equal(1603u, code);
    }

    [Theory]
    [InlineData("Task sequence failed with value 1603")]
    [InlineData("Process completed successfully.")]
    [InlineData("error 1603 without the word code")]
    public void DoesNotTreatArbitraryNumbersAsExitCodes(string message)
        => Assert.False(ExitCodeDiagnosis.TryExtractCode(message, out _));
}
