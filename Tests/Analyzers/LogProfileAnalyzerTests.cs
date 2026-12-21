using LumeLite.Core.Analyzers;
using LumeLite.Plugins.Analyzers;
using Xunit;

namespace LumeLite.Tests.Analyzers;

public class LogProfileAnalyzerTests
{
    [Fact]
    public void ReportsTheMostFrequentTags()
    {
        var log = string.Concat(Enumerable.Range(0, 30).Select(i =>
            $"01-01 10:00:{i:D2}.000  100  100 I {(i < 20 ? "Loud" : "Quiet")}: m{i}\n"));

        var results = AnalyzerHarness.RunLogcat(new LogProfileAnalyzer(), log);
        var tags = Assert.Single(results, r => r.Title.StartsWith("Top Tags"));

        Assert.Contains("Loud", tags.Description);
        Assert.Contains("20", tags.Description);
    }

    /// <summary>
    /// Der Analyzer ist formatneutral und darf nicht am Logcat-Gate haengen. Das Fixture traegt
    /// bewusst eine Zeitluecke: ein gleichmaessig getaktetes Universal-Text-Log ohne Kategorien
    /// hat legitim nichts zu melden, und ein leeres Ergebnis wuerde hier nichts beweisen.
    /// </summary>
    [Fact]
    public void RunsOnNonAndroidLogsToo()
    {
        var log = AnalyzerHarness.Lines(30, "INFO", i => $"message {i}")
                + "2026-01-01 11:00:00 INFO nach langer Pause\n";

        var results = AnalyzerHarness.Run(new LogProfileAnalyzer(), log);
        Assert.Contains(results, r => r.Title.StartsWith("Log Time Gap"));
    }

    [Fact]
    public void ReportsBufferRestarts()
    {
        var results = AnalyzerHarness.RunLogcat(new LogProfileAnalyzer(),
            "--------- beginning of system\n" +
            "01-01 10:00:00.000  100  100 I Tag: a\n" +
            "--------- beginning of main\n" +
            "01-01 10:00:01.000  100  100 I Tag: b\n");

        var r = Assert.Single(results, x => x.Title.StartsWith("Buffer Restarts"));
        Assert.Contains("2x", r.Title);
    }

    /// <summary>
    /// Regression: LogStore.RebuildOrder sortiert nicht aufsteigende Slices bereits, der Scan
    /// sieht also immer monotone Zeitstempel. Der Sprung ist nur in Dateireihenfolge sichtbar.
    /// </summary>
    [Fact]
    public void DetectsAClockGoingBackwardsEvenThoughTheStoreSortedIt()
    {
        var results = AnalyzerHarness.RunLogcat(new LogProfileAnalyzer(),
            "03-05 10:00:00.000  100  100 I Tag: spaet\n" +
            "01-07 09:00:00.000  100  100 I Tag: frueh\n" +
            "03-05 10:00:01.000  100  100 I Tag: spaeter\n");

        var r = Assert.Single(results, x => x.Title.StartsWith("Clock Jumps Backwards"));
        Assert.Contains("(1x)", r.Title);
    }

    /// <summary>
    /// Regression: Gezaehlt werden die Bruchstellen der Datei, nicht die Ordnungsinversionen
    /// zwischen Datei- und Zeitreihenfolge. Eine Zaehlung waehrend des Scans lieferte am
    /// Referenzdump 72.861 statt der zwei echten Spruenge — der Scan laeuft in Zeitordnung, und
    /// bei unsortierter Datei springt die Zeilennummer dort bei fast jedem Eintrag.
    /// </summary>
    [Fact]
    public void CountsBreaksInTheFileNotOrderInversions()
    {
        // Ein einziger Sprung, aber 20 Zeilen, die in der Zeitordnung davor einsortiert werden.
        // Bewusst 03-01 und nicht 01-01: der Harness setzt als Referenzzeitpunkt den 31.12., und
        // die Kulanzspanne des Parsers schiebt Januardaten damit ins Folgejahr — die Datei waere
        // dann versehentlich doch chronologisch.
        var body = "05-01 10:00:00.000  100  100 I Tag: block-b start\n"
                 + string.Concat(Enumerable.Range(0, 20).Select(i =>
                       $"03-01 09:00:{i:D2}.000  100  100 I Tag: block-a {i}\n"));

        var r = Assert.Single(AnalyzerHarness.RunLogcat(new LogProfileAnalyzer(), body),
                              x => x.Title.StartsWith("Clock Jumps Backwards"));
        Assert.Contains("(1x)", r.Title);
    }

    [Fact]
    public void SaysNothingAboutBackwardsJumpsWhenTheFileIsChronological()
    {
        var results = AnalyzerHarness.RunLogcat(new LogProfileAnalyzer(),
            "01-01 10:00:00.000  100  100 I Tag: a\n" +
            "01-01 10:00:01.000  100  100 I Tag: b\n" +
            "01-01 10:00:02.000  100  100 I Tag: c\n");

        Assert.DoesNotContain(results, r => r.Title.StartsWith("Clock Jumps Backwards"));
    }

    /// <summary>
    /// Regression: "logcat -b all" haengt mehrere Ringpuffer aneinander, deren Zeilen innerhalb
    /// derselben Sekunde leicht unsortiert ankommen. Am Referenzdump sind ALLE 183 Rueckschritte
    /// kleiner als eine Sekunde — normale Verschraenkung. Wer jeden Rueckschritt zaehlt, meldet
    /// dort 183 Uhrenspruenge, obwohl die Uhr nie gesprungen ist.
    /// </summary>
    [Fact]
    public void SubSecondBufferInterleavingIsNotAClockJump()
    {
        var results = AnalyzerHarness.RunLogcat(new LogProfileAnalyzer(),
            "01-01 10:00:00.900  100  100 I Tag: puffer-a\n" +
            "01-01 10:00:00.850  100  100 I Tag: puffer-b\n" +
            "01-01 10:00:01.100  100  100 I Tag: puffer-a\n" +
            "01-01 10:00:01.050  100  100 I Tag: puffer-b\n");

        Assert.DoesNotContain(results, r => r.Title.StartsWith("Clock Jumps Backwards"));
    }

    [Fact]
    public void ReportsATimeGapThatDwarfsTheTypicalSpacing()
    {
        var log = string.Concat(Enumerable.Range(0, 40).Select(i =>
            $"01-01 10:{(i < 20 ? 0 : 30):D2}:{i % 20:D2}.000  100  100 I Tag: m{i}\n"));

        var results = AnalyzerHarness.RunLogcat(new LogProfileAnalyzer(), log);
        Assert.Contains(results, r => r.Title.StartsWith("Log Time Gap"));
    }

    [Fact]
    public void SaysNothingAboutGapsWhenTheSpacingIsEven()
    {
        var log = string.Concat(Enumerable.Range(0, 40).Select(i =>
            $"01-01 10:00:{i:D2}.000  100  100 I Tag: m{i}\n"));

        var results = AnalyzerHarness.RunLogcat(new LogProfileAnalyzer(), log);
        Assert.DoesNotContain(results, r => r.Title.StartsWith("Log Time Gap"));
    }

    [Fact]
    public void ReportsTheMostFrequentPids()
    {
        var log = string.Concat(Enumerable.Range(0, 20).Select(i =>
            $"01-01 10:00:{i:D2}.000  {(i < 15 ? 111 : 222)}  100 I Tag: m{i}\n"));

        var r = Assert.Single(AnalyzerHarness.RunLogcat(new LogProfileAnalyzer(), log),
                              x => x.Title.StartsWith("Top PIDs"));
        Assert.Contains("111", r.Description);
    }

    [Fact]
    public void EmptyLogProducesNoFindings()
        => Assert.Empty(AnalyzerHarness.RunLogcat(new LogProfileAnalyzer(), ""));
}
