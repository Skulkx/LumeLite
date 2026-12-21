using LumeLite.Core.Analyzers;
using LumeLite.Plugins.Analyzers;
using LumeLite.Core.Interfaces;
using LumeLite.Core.Models;
using LumeLite.Plugins.Parsers;
using LumeLite.Core.Services;
using LumeLite.Core.Storage;
using Xunit;

namespace LumeLite.Tests.Analyzers;

/// <summary>
/// Gegenprobe am echten Geraetedump. Er liegt nicht im Repository (.gitignore schliesst
/// samples/*.log aus), deshalb ueberspringt sich der Test still, wenn er fehlt — dasselbe Muster
/// wie LogcatParserRegistryTests.
/// <para>
/// Die Erwartungswerte sind am 11.08.2026 nachgemessen und weichen bewusst von den Zahlen in
/// Spec Abschnitt 6 ab: die dortigen stammen aus Teilstringsuchen, die auf Dienstnamen wie
/// PackageWatchdog und NativeTombstoneManagerService treffen.
/// </para>
/// </summary>
public class AndroidSmokeTests
{
    private static readonly string DumpPath =
        Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..",
                     "samples", "real-S20fe-logcat.log");

    private static List<AnalysisResult>? RunAll()
    {
        if (!File.Exists(DumpPath)) return null;

        using var service = new LogService(
            new ParserRegistry(new ILogParser[] { new LogcatParser(), new UniversalTextLogParser() }),
            new AnalyzerRegistry([]));
        service.LoadFileAsync(DumpPath).GetAwaiter().GetResult();

        var analyzers = new IRecordAnalyzer[]
        {
            new LogProfileAnalyzer(),
            new AndroidStabilityAnalyzer(),
            new AndroidPerformanceAnalyzer(),
            new AndroidSecurityAnalyzer(),
            new AndroidResourceHealthAnalyzer(),
        };
        new LogScanContext(service.Store).Run(analyzers);
        return analyzers.SelectMany(a => a.Finish()).ToList();
    }

    /// <summary>
    /// Der Akku-Analyzer separat, weil nur er neben Befunden auch Kurven liefert. Der asoc-Wert
    /// 92 ist am 11.08.2026 nachgemessen — die Spec nannte neun asoc-Zeilen, es sind drei.
    /// <para>
    /// <b>106 Punkte bei 122 Zeilen ist richtig, kein Datenverlust:</b> <c>logcat -b all</c>
    /// schreibt denselben BatteryService-Broadcast in mehrere Ringpuffer, im Dump bis zu dreimal
    /// mit identischem Zeitstempel. 122 Zeilen tragen nur 106 verschiedene Zeitstempel, und
    /// MetricSeries.Append verwirft exakte Zeitduplikate (MetricSeries.cs:62-64) — dieselbe
    /// Messung dreimal zu zeichnen waere falsch.
    /// </para>
    /// </summary>
    [Fact]
    public async Task BatteryAnalyzerBuildsCurvesFromTheReferenceDump()
    {
        if (!File.Exists(DumpPath)) return;

        using var service = new LogService(
            new ParserRegistry(new ILogParser[] { new LogcatParser(), new UniversalTextLogParser() }),
            new AnalyzerRegistry([]));
        await service.LoadFileAsync(DumpPath);

        var battery = new AndroidBatteryAnalyzer();
        new LogScanContext(service.Store).Run([battery]);
        var results = battery.Finish().ToList();

        var source = Assert.Single(battery.Curves);
        Assert.Equal(4, source.Series.Count);
        Assert.Equal(106, source.Series.Single(s => s.Name == "Battery Level").Count);

        var wear = Assert.Single(results, r => r.Title.StartsWith("Battery Wear"));
        Assert.Contains("92", wear.Description);

        // Das Referenzgeraet meldet durchweg health:2 (GOOD) und bleibt unter 45 °C.
        Assert.DoesNotContain(results, r => r.Title.StartsWith("Battery Health Reported"));
        Assert.DoesNotContain(results, r => r.Title.StartsWith("Battery Is Hot"));
    }

    [Fact]
    public void FindsWhatIsActuallyInTheReferenceDump()
    {
        var r = RunAll();
        if (r is null) return;   // Dump nicht ausgecheckt

        Assert.Contains(r, x => x.Title.StartsWith("Top Tags") && x.Description.Contains("Finsky"));
        Assert.Contains(r, x => x.Title.StartsWith("Buffer Restarts")        && x.Title.Contains("2x"));
        Assert.Contains(r, x => x.Title.StartsWith("Rendering Jank")                 && x.Title.Contains("4x"));
        Assert.Contains(r, x => x.Title.StartsWith("StrictMode")              && x.Title.Contains("44x"));
        Assert.Contains(r, x => x.Title.StartsWith("Cold Starts")              && x.Title.Contains("12x"));
        Assert.Contains(r, x => x.Title.StartsWith("Permission Denials") && x.Title.Contains("18x"));
        Assert.Contains(r, x => x.Title.StartsWith("SecurityException")       && x.Title.Contains("16x"));
        Assert.Contains(r, x => x.Title.StartsWith("Processes Terminated")        && x.Title.Contains("98x"));
        Assert.Contains(r, x => x.Title.StartsWith("GC Pressure")             && x.Title.Contains("142x"));
        Assert.Contains(r, x => x.Title.StartsWith("Memory Warnings")         && x.Title.Contains("328x"));
    }

    /// <summary>
    /// Regression: Das Referenzgeraet ist gesund. Jede dieser Kategorien hatte in Spec
    /// Abschnitt 6 eine Trefferzahl stehen, die sich als Teilstring-Artefakt herausstellte —
    /// 1.277 „Watchdog"-Ereignisse (in Wahrheit PackageWatchdog-Buchhaltung und Samsungs
    /// Heartbeat), 25 Tombstones (NativeTombstoneManagerService), 25 Speicherkiller
    /// (lmkd-Buchhaltung), 641 kgsl- und 10 GPU-HANG-Zeilen (kommen gar nicht vor).
    /// Wer eines davon wieder auf Tag oder Stichwort umstellt, faellt hier durch.
    /// </summary>
    [Fact]
    public void ReportsNothingThatTheHealthyDeviceDidNotDo()
    {
        var r = RunAll();
        if (r is null) return;

        Assert.DoesNotContain(r, x => x.Title.StartsWith("Watchdog"));
        Assert.DoesNotContain(r, x => x.Title.StartsWith("Tombstone"));
        Assert.DoesNotContain(r, x => x.Title.StartsWith("Native Crash"));
        Assert.DoesNotContain(r, x => x.Title.StartsWith("ANR"));
        Assert.DoesNotContain(r, x => x.Title.StartsWith("Java Crash"));
        Assert.DoesNotContain(r, x => x.Title.StartsWith("Low-Memory Killer"));
        Assert.DoesNotContain(r, x => x.Title.StartsWith("Storage Media Alert"));
        Assert.DoesNotContain(r, x => x.Title.StartsWith("Graphics"));
        Assert.DoesNotContain(r, x => x.Title.StartsWith("Low Memory"));

        // Die Uhr springt in dieser Datei nie: alle 183 Rueckschritte in Dateireihenfolge sind
        // kleiner als eine Sekunde und damit normale Verschraenkung der Ringpuffer von
        // "logcat -b all". Eine Zaehlung ohne Schwelle meldete hier 183 Uhrenspruenge.
        Assert.DoesNotContain(r, x => x.Title.StartsWith("Clock Jumps Backwards"));
    }
}
