using System.Globalization;
using System.Text;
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
/// Regression: Der Umbau auf Record-Ebene (Etappe 2) darf die Befunde der beiden
/// Bestandsanalyzer und saemtliche Statistikfelder nicht veraendern. Ein Vergleich gegen die alte
/// Implementierung zur Laufzeit scheidet aus, weil sie ersetzt wird — eingefroren wird deshalb
/// ihre Ausgabe in analysis-equivalence.approved.txt, gemessen VOR dem Umbau.
/// <para>
/// Die .approved.txt wird nach ihrer ersten Abnahme nicht mehr geaendert. Angepasst wird
/// ausschliesslich <see cref="BuildReport"/> — und dort nur der Aufruf, nie die Formatierung.
/// </para>
/// </summary>
public class AnalysisEquivalenceTests
{
    private static readonly string FixtureDir =
        Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "Fixtures");

    private static readonly string FixtureLog   = Path.Combine(FixtureDir, "analysis-equivalence-logcat.log");
    private static readonly string ApprovedPath = Path.Combine(FixtureDir, "analysis-equivalence.approved.txt");
    private static readonly string ReceivedPath = Path.Combine(FixtureDir, "analysis-equivalence.received.txt");

    /// <summary>
    /// Fester Referenzzeitpunkt. LogcatParser.ForFile leitet aus der Aenderungszeit das fehlende
    /// Jahr ab; auf einem frischen Checkout waere das das Auscheckdatum und die Baseline damit
    /// maschinenabhaengig. Die Fixture endet am 10.08. um 19:48 Uhr, also derselbe Tag.
    /// </summary>
    private static readonly DateTime FixtureLastWrite = new(2026, 8, 10, 20, 0, 0, DateTimeKind.Local);

    [Fact]
    public void AnalysisAndStatisticsMatchTheApprovedBaseline()
    {
        Assert.True(File.Exists(FixtureLog), $"Fixture fehlt: {FixtureLog}");

        string report = BuildReport();

        if (!File.Exists(ApprovedPath))
        {
            File.WriteAllText(ReceivedPath, report, new UTF8Encoding(false));
            Assert.Fail($"Keine Baseline vorhanden. Erzeugt: {ReceivedPath}. " +
                        "Inhalt pruefen und als analysis-equivalence.approved.txt einchecken.");
        }

        string approved = File.ReadAllText(ApprovedPath).Replace("\r\n", "\n");
        if (approved != report)
        {
            File.WriteAllText(ReceivedPath, report, new UTF8Encoding(false));
            Assert.Fail($"Analyse weicht von der Baseline ab. Vergleiche {ApprovedPath} mit {ReceivedPath}.");
        }

        // Nur bei Gleichstand aufraeumen, sonst bleibt die Diff-Datei zum Anschauen liegen.
        if (File.Exists(ReceivedPath)) File.Delete(ReceivedPath);
    }

    /// <summary>
    /// Laedt die Fixture und laesst beide Bestandsanalyzer sowie die Statistik darueber laufen.
    /// DIESE Methode wandert beim Umbau mit; ihr Ergebnisformat nicht.
    /// </summary>
    private static string BuildReport()
    {
        // Fester Name statt GUID: er landet ueber SourceStat.FileName in der Baseline.
        string dir  = Path.Combine(Path.GetTempPath(), "mlv2-analysis-equivalence");
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "analysis-equivalence-logcat.log");

        File.Copy(FixtureLog, path, overwrite: true);
        File.SetLastWriteTime(path, FixtureLastWrite);

        // RepeatedMessageAnalyzer formatiert seinen Anteil mit ":P1" und damit in der aktuellen
        // Kultur — auf einer de-DE-Maschine "1,1 %", auf einer en-US-Maschine "1.1%". Fuer die
        // Anzeige ist das richtig, fuer eine eingecheckte Baseline waere es maschinenabhaengig.
        // Deshalb hier festgenagelt; die Analyzer selbst bleiben unveraendert kulturabhaengig.
        var previousCulture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

        try
        {
            using var service = new LogService(
                new ParserRegistry(new ILogParser[] { new LogcatParser(), new UniversalTextLogParser() }),
                new AnalyzerRegistry([]));

            service.LoadFileAsync(path).GetAwaiter().GetResult();

            var sources = service.GetSources();

            // ── ab hier aendert sich beim Umbau der Aufruf, nicht das Format ──────────
            // Direkt die Bausteine statt LogService.RunAnalysis: sonst prueft der Test nebenbei
            // die DI-Verdrahtung mit, und ein Fehlschlag haette zwei moegliche Ursachen.
            var ctx = new LogScanContext(service.Store);
            var analyzers = new IRecordAnalyzer[]
            {
                new KnownErrorPatternAnalyzer(),
                new RepeatedMessageAnalyzer(),
            };
            var collector = new StatisticsCollector(sources);
            ctx.Run([.. analyzers, collector]);

            var results = analyzers.SelectMany(a => a.Finish())
                                   .OrderByDescending(r => r.Severity).ToList();
            var stats = collector.Build(ctx);
            // ── bis hier ─────────────────────────────────────────────────────────────

            return Format(results, stats);
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
            try { File.Delete(path); } catch { /* best effort */ }
        }
    }

    private static string Format(IReadOnlyList<AnalysisResult> results, LogStatistics s)
    {
        var inv = CultureInfo.InvariantCulture;
        var sb  = new StringBuilder();

        sb.Append("== ANALYZERS ==\n");
        foreach (var r in results)
        {
            sb.Append(inv, $"[{r.Severity}] {r.AnalyzerName} | {r.Title}\n");
            sb.Append(inv, $"  desc: {r.Description}\n");
            sb.Append(inv, $"  fix:  {r.SuggestedFix}\n");
            sb.Append(inv, $"  ids:  {r.RelatedEntryIds.Count}");
            if (r.RelatedEntryIds.Count > 0)
                sb.Append(inv, $" first={r.RelatedEntryIds[0]} last={r.RelatedEntryIds[^1]}");
            sb.Append('\n');
        }

        sb.Append("== STATISTICS ==\n");
        sb.Append(inv, $"TotalEntries={s.TotalEntries}\n");
        sb.Append(inv, $"Critical={s.CriticalCount} Error={s.ErrorCount} Warning={s.WarningCount} " +
                       $"Info={s.InfoCount} Debug={s.DebugCount} Trace={s.TraceCount} Unknown={s.UnknownCount}\n");
        sb.Append(inv, $"EntriesWithTimestamp={s.EntriesWithTimestamp}\n");
        sb.Append(inv, $"First={D(s.FirstEntry)} Last={D(s.LastEntry)}\n");
        sb.Append(inv, $"EntriesPerHour={s.EntriesPerHour.ToString("F6", inv)} " +
                       $"ErrorsPerHour={s.ErrorsPerHour.ToString("F6", inv)} " +
                       $"EntriesPerMinute={s.EntriesPerMinute.ToString("F6", inv)}\n");
        sb.Append(inv, $"BusiestMinute={D(s.BusiestMinuteStart)} x{s.BusiestMinuteCount}\n");
        sb.Append(inv, $"BusiestHour={D(s.BusiestHourStart)} x{s.BusiestHourCount}\n");
        sb.Append(inv, $"LongestSilence={s.LongestSilence?.Ticks.ToString(inv) ?? "-"}\n");

        foreach (var src in s.PerSourceStats)
            sb.Append(inv, $"Source: {src.FileName} parser={src.ParserName} total={src.TotalEntries} " +
                           $"err={src.ErrorCount} warn={src.WarningCount}\n");

        foreach (var c in s.TopCategories)
            sb.Append(inv, $"Category: {c.Name} count={c.Count} ratio={c.Ratio.ToString("F8", inv)}\n");

        foreach (var m in s.TopErrors)
            sb.Append(inv, $"TopError: [{m.Level}] count={m.Count} {m.Message}\n");

        return sb.ToString();
    }

    private static string D(DateTime? d) =>
        d?.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture) ?? "-";
}
