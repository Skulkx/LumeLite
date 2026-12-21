using LumeLite.Core.Analyzers;
using LumeLite.Plugins.Analyzers;
using LumeLite.Core.Models;
using Xunit;

namespace LumeLite.Tests.Analyzers;

public class RepeatedMessageAnalyzerTests
{
    [Fact]
    public void FlagsMessageRepeatedAtLeastTenTimes()
    {
        var results = AnalyzerHarness.Run(new RepeatedMessageAnalyzer(),
            AnalyzerHarness.Lines(12, "ERROR", _ => "Disk write failed on volume C:",
                                  secondsApart: 600));

        Assert.Contains(results, r => r.Title.Contains("12x"));
    }

    [Fact]
    public void IgnoresNonErrorLevels()
        => Assert.Empty(AnalyzerHarness.Run(new RepeatedMessageAnalyzer(),
               AnalyzerHarness.Lines(20, "INFO", _ => "Heartbeat OK", secondsApart: 600)));

    [Fact]
    public void DetectsBurstOfTwentyErrorsWithinSixtySeconds()
    {
        var results = AnalyzerHarness.Run(new RepeatedMessageAnalyzer(),
            AnalyzerHarness.Lines(25, "ERROR", i => $"Unique error {i}"));

        Assert.Contains(results, r => r.Title.StartsWith("Error burst"));
        Assert.Contains(results, r => r.Severity == LogLevel.Critical);
    }

    /// <summary>
    /// Regression: Die Normalisierung ersetzt Ziffernfolgen durch &lt;N&gt;, damit
    /// durchnummerierte Meldungen als eine Gruppe zaehlen. Ohne sie zerfaellt jede Log-Flut in
    /// Einzelmeldungen und der Analyzer meldet nichts.
    /// </summary>
    [Fact]
    public void NormalisesDigitsSoNumberedMessagesGroup()
    {
        var results = AnalyzerHarness.Run(new RepeatedMessageAnalyzer(),
            AnalyzerHarness.Lines(15, "ERROR", i => $"Retry attempt {i} failed",
                                  secondsApart: 600));

        Assert.Contains(results, r => r.Title.Contains("15x"));
    }

    [Fact]
    public void SpreadOutErrorsAreNoBurst()
    {
        var results = AnalyzerHarness.Run(new RepeatedMessageAnalyzer(),
            AnalyzerHarness.Lines(25, "ERROR", i => $"Unique error {i}", secondsApart: 600));

        Assert.DoesNotContain(results, r => r.Title.StartsWith("Error burst"));
    }

    /// <summary>
    /// Die Gruppen werden mit Buchstaben unterschieden, nicht mit Ziffern: die Normalisierung
    /// ersetzt jede Ziffernfolge durch &lt;N&gt;, "kind-0" und "kind-7" waeren also dieselbe Gruppe.
    /// </summary>
    [Fact]
    public void ReportsAtMostFiveGroups()
    {
        var results = AnalyzerHarness.Run(new RepeatedMessageAnalyzer(),
            AnalyzerHarness.Lines(120, "ERROR", i => $"kind-{(char)('a' + i % 8)} broke",
                                  secondsApart: 600));

        Assert.Equal(5, results.Count(r => r.Title.StartsWith("Repeated")));
    }
}
