using LumeLite.Core.Analyzers;
using LumeLite.Plugins.Analyzers;
using LumeLite.Core.Models;
using Xunit;

namespace LumeLite.Tests.Analyzers;

public class AndroidPerformanceAnalyzerTests
{
    private static List<AnalysisResult> Run(string body)
        => AnalyzerHarness.RunLogcat(new AndroidPerformanceAnalyzer(), body);

    [Fact]
    public void ReportsTheWorstJankFirst()
    {
        var r = Run(
            "01-01 10:00:00.000 100 100 I Choreographer: Skipped 30 frames!  The application may be doing too much work\n" +
            "01-01 10:00:01.000 100 100 I Choreographer: Skipped 149 frames!  The application may be doing too much work\n");

        var f = Assert.Single(r, x => x.Title.StartsWith("Rendering Jank"));
        Assert.Contains("149", f.Description);
        Assert.Contains("2x", f.Title);
    }

    /// <summary>
    /// Regression: Ohne Ziffernauswertung waere jeder Ruckler gleich schwer. Ein einzelner
    /// 149-Frame-Aussetzer ist etwas anderes als zwanzig Aussetzer von zwei Frames.
    /// </summary>
    [Fact]
    public void IgnoresJankLinesWithoutAFrameCount()
        => Assert.DoesNotContain(Run("01-01 10:00:00.000 100 100 I Choreographer: Skipped frames\n"),
                                 x => x.Title.StartsWith("Rendering Jank"));

    [Fact]
    public void CountsBlockingCalls()
    {
        var r = Run(
            "01-01 10:00:00.000 100 100 W ActivityManager: Slow operation: 377ms so far\n" +
            "01-01 10:00:01.000 100 100 W ActivityManager: Slow dispatch took 200ms\n" +
            "01-01 10:00:02.000 100 100 W ActivityManager: Slow delivery took 300ms\n");

        Assert.Contains("3x", Assert.Single(r, x => x.Title.StartsWith("Blocking Calls")).Title);
    }

    [Fact]
    public void DetectsStrictModeViolations()
        => Assert.Contains(Run("01-01 10:00:00.000 100 100 D StrictMode: StrictMode policy violation; ~duration=15 ms\n"),
                           x => x.Title.StartsWith("StrictMode"));

    [Fact]
    public void DetectsGarbageCollectionPressure()
        => Assert.Contains(Run("01-01 10:00:00.000 100 100 I art: GC freed 12345(1MB) AllocSpace objects\n"),
                           x => x.Title.StartsWith("GC Pressure"));

    [Fact]
    public void DetectsMemoryTrimCallbacks()
        => Assert.Contains(Run("01-01 10:00:00.000 100 100 D App: onTrimMemory level 60\n"),
                           x => x.Title.StartsWith("Memory Warnings"));

    [Fact]
    public void DetectsColdStarts()
        => Assert.Contains(Run("01-01 10:00:00.000 100 100 I ActivityTaskManager: Displayed com.x/.Main: +237ms\n"),
                           x => x.Title.StartsWith("Cold Starts"));

    /// <summary>
    /// Regression: "Displayed" ohne die Zeitangabe "+Nms" ist keine Startmessung — das Wort
    /// steht auch in gewoehnlichen Fenstermeldungen.
    /// </summary>
    [Fact]
    public void DisplayedWithoutATimingIsNotAColdStart()
        => Assert.DoesNotContain(Run("01-01 10:00:00.000 100 100 I WindowManager: Displayed window changed\n"),
                                 x => x.Title.StartsWith("Cold Starts"));

    [Fact]
    public void QuietLogProducesNoFindings()
        => Assert.Empty(Run("01-01 10:00:00.000 100 100 I Tag: nichts los\n"));

    [Fact]
    public void IgnoresNonAndroidSources()
        => Assert.Empty(AnalyzerHarness.Run(new AndroidPerformanceAnalyzer(),
               "2026-01-01 10:00:00 WARN Skipped 149 frames!\n"));
}
