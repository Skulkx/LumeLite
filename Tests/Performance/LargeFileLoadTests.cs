using System.Diagnostics;
using System.Text;
using LumeLite.Core.Models;
using LumeLite.Plugins.Parsers;
using LumeLite.Core.Services;
using LumeLite.Core.Storage;
using Xunit;
using Xunit.Abstractions;

namespace LumeLite.Tests.Performance;

/// <summary>
/// Excluded from the normal suite: run with
/// <c>dotnet test --filter Category=Performance</c>.
/// Budgets are deliberately generous — they exist to catch regressions by an order
/// of magnitude, not by percent.
/// <para>
/// Measured 2026-07-30 (8 cores, NVMe, .NET 8, Debug build):
/// <list type="bullet">
/// <item>800 MB / 3,979,091 entries: 10.0 s load, +202 MB managed heap (53 B/entry)</item>
/// <item>Full-store text filter with zero matches (worst case): 859 ms</item>
/// <item>3 × 800 MB / 11,937,273 entries: +604 MB managed heap, still 53 B/entry</item>
/// <item>Logcat span path, 200 MB / 2,225,943 entries: 1.0-1.1 s load, +178 MB managed heap
/// (84 B/entry) — inflated by an unlucky <see cref="LogFileSlice"/> record-array doubling
/// boundary at this exact entry count, not a per-line string; a run sized to land clear of
/// that boundary (175 MB / 1,949,166 entries) measured 52 B/entry, matching CmTrace. Before
/// 2026-08-10 this parser ran through <c>LegacyParserAdapter</c> at ~706 B/entry.</item>
/// </list>
/// For comparison, the previous object-per-entry model cost roughly 706 B/entry,
/// which put a single 800 MB file at about 3.4 GB and made several files impossible.
/// </para>
/// </summary>
[Trait("Category", "Performance")]
public class LargeFileLoadTests : IDisposable
{
    private const long TargetFileBytes = 800L * 1024 * 1024;
    private const long RequiredFreeDiskBytes = 4L * 1024 * 1024 * 1024;

    private readonly ITestOutputHelper _out;
    private readonly List<string> _temp = new();

    public LargeFileLoadTests(ITestOutputHelper output) => _out = output;

    public void Dispose()
    {
        foreach (var p in _temp) { try { File.Delete(p); } catch { /* best effort */ } }
    }

    private bool HasHeadroom(int fileCount)
    {
        var drive = new DriveInfo(Path.GetPathRoot(Path.GetTempPath())!);
        long needed = RequiredFreeDiskBytes * fileCount;
        if (drive.AvailableFreeSpace < needed)
        {
            _out.WriteLine($"SKIP: nur {drive.AvailableFreeSpace / (1024.0 * 1024 * 1024):F1} GB frei auf {drive.Name}, " +
                           $"{needed / (1024.0 * 1024 * 1024):F1} GB nötig.");
            return false;
        }
        return true;
    }

    /// <summary>
    /// Synthetic ConfigMgr log: 300 distinct components, ~5 % warnings, ~2 % errors,
    /// every 500th entry multi-line — the shapes that stress the parser.
    /// </summary>
    private string GenerateCmTraceFile(long targetBytes, out int expectedEntries)
    {
        var path = Path.Combine(Path.GetTempPath(), $"mlv2-perf-{Guid.NewGuid():N}.log");
        _temp.Add(path);

        var rng = new Random(1234);
        int entries = 0;

        using (var writer = new StreamWriter(path, false, new UTF8Encoding(false), 1024 * 1024))
        {
            long written = 0;
            while (written < targetBytes)
            {
                int type = rng.Next(100) switch { < 2 => 3, < 7 => 2, _ => 1 };
                var component = $"Component{rng.Next(300)}";
                var hour   = rng.Next(24);
                var minute = rng.Next(60);
                var second = rng.Next(60);

                string message = entries % 500 == 0
                    ? $"Multi-line entry {entries}\nsecond line with detail\nthird line closing"
                    : $"Operation {entries} completed with status 0x{rng.Next():X8} for resource {rng.Next(100000)}";

                var line =
                    $"<![LOG[{message}]LOG]!><time=\"{hour:D2}:{minute:D2}:{second:D2}.{rng.Next(1000):D3}-120\" " +
                    $"date=\"07-27-2026\" component=\"{component}\" context=\"\" type=\"{type}\" " +
                    $"thread=\"{rng.Next(1000, 9999)}\" file=\"source{entries % 50}.cpp:{rng.Next(1, 5000)}\">";

                writer.WriteLine(line);
                written += line.Length + 2;
                entries++;
            }
        }

        expectedEntries = entries;
        return path;
    }

    /// <summary>
    /// Erzeugt eine threadtime-Datei in der Groessenordnung des Referenzdumps: kurze Zeilen,
    /// viele verschiedene Tags, Level gleichmaessig ueber V/D/I/W/E verteilt (je ~20 %) und
    /// jeder 300. Tag mit eingebettetem Doppelpunkt (<c>SDHMS:BatteryStatsDBProvider</c>), um
    /// <see cref="LogcatParser"/>s Tag-Trennung mit zu belasten. Jede Zeile ist ein Record,
    /// also entspricht die Zeilenzahl der erwarteten Eintragszahl.
    /// </summary>
    private string GenerateLogcatFile(long targetBytes, out int expectedEntries)
    {
        var path = Path.Combine(Path.GetTempPath(), $"mlv2-perf-logcat-{Guid.NewGuid():N}.log");
        _temp.Add(path);

        var levels  = new[] { 'V', 'D', 'I', 'W', 'E' };
        int entries = 0;

        using (var writer = new StreamWriter(path, false, new UTF8Encoding(false), 1024 * 1024))
        {
            // Puffer-Trenner: traegt keinen Zeitstempel und faellt in EmitLine auf die
            // unerkannte-Zeile-Vorbelegung zurueck.
            writer.WriteLine("--------- beginning of main");
            entries++;

            long written = 32;
            int  n       = 0;
            while (written < targetBytes)
            {
                int    mo  = 1 + (n % 12);
                int    day = 1 + (n % 28);
                char   lvl = levels[n % levels.Length];
                string tag = (n % 300) == 0 ? "SDHMS:BatteryStatsDBProvider" : $"Tag{n % 300}";

                string line = $"{mo:00}-{day:00} {(n / 3600) % 24:00}:{(n / 60) % 60:00}:" +
                              $"{n % 60:00}.{n % 1000:000} {1000 + n % 9000,5} {2000 + n % 9000,5} " +
                              $"{lvl} {tag}: Eintrag {n} mit etwas Text zum Fuellen der Zeile";

                writer.WriteLine(line);
                written += line.Length + 2;
                entries++;
                n++;
            }
        }

        expectedEntries = entries;
        return path;
    }

    /// <summary>
    /// Managed heap and working set are reported separately on purpose.
    /// The working set also counts memory-mapped file pages — 800 MB of them for an
    /// 800 MB log — which are file-backed and evictable by the OS, cost nothing in GC
    /// terms, and are exactly what the design intends. The managed heap is the number
    /// the design's memory claim rests on.
    /// </summary>
    private static (long HeapMb, long WorkingSetMb) Memory()
    {
        GC.Collect(2, GCCollectionMode.Forced, blocking: true);
        GC.WaitForPendingFinalizers();
        GC.Collect(2, GCCollectionMode.Forced, blocking: true);
        Process.GetCurrentProcess().Refresh();
        return (GC.GetTotalMemory(forceFullCollection: false) / (1024 * 1024),
                Process.GetCurrentProcess().WorkingSet64 / (1024 * 1024));
    }

    private static LogService NewService() => new(
        new ParserRegistry(new Core.Interfaces.ILogParser[] { new CmTraceLogParser(), new UniversalTextLogParser() }),
        new AnalyzerRegistry([]));

    [Fact]
    public async Task LoadsEightHundredMegabytesWithinBudget()
    {
        if (!HasHeadroom(1)) return;

        var path = GenerateCmTraceFile(TargetFileBytes, out int expected);
        long actualBytes = new FileInfo(path).Length;
        var before = Memory();

        using var service = NewService();
        var sw = Stopwatch.StartNew();
        int count = await service.LoadFileAsync(path);
        sw.Stop();

        var after = Memory();
        long heapGrowth = after.HeapMb - before.HeapMb;

        _out.WriteLine($"Datei      : {actualBytes / (1024.0 * 1024):F0} MB");
        _out.WriteLine($"Einträge   : {count:N0}");
        _out.WriteLine($"Ladezeit   : {sw.Elapsed.TotalSeconds:F1} s");
        _out.WriteLine($"Heap       : +{heapGrowth} MB ({before.HeapMb} → {after.HeapMb})");
        _out.WriteLine($"WorkingSet : +{after.WorkingSetMb - before.WorkingSetMb} MB " +
                       $"(enthält ~{actualBytes / (1024 * 1024)} MB gemappte Dateiseiten)");
        _out.WriteLine($"Heap/Eintrag: {heapGrowth * 1024.0 * 1024 / count:F0} Byte");

        Assert.Equal(expected, count);
        Assert.True(sw.Elapsed.TotalSeconds < 25,
            $"Ladezeit {sw.Elapsed.TotalSeconds:F1}s überschreitet das Budget von 25s");
        Assert.True(heapGrowth < 500,
            $"Managed Heap +{heapGrowth} MB überschreitet das Budget von 500 MB");
    }

    /// <summary>
    /// The regression that matters most for the target audience: before the rewrite,
    /// every CMTrace timestamp came back null on a machine whose culture is not en-US.
    /// </summary>
    [Fact]
    public async Task EveryEntryKeepsItsTimestamp()
    {
        if (!HasHeadroom(1)) return;

        var path = GenerateCmTraceFile(64 * 1024 * 1024, out _);
        using var service = NewService();
        await service.LoadFileAsync(path);

        var store = service.Store;
        Assert.Equal(0, store.NoTimestampCount);
        _out.WriteLine($"{store.TotalCount:N0} Einträge, alle mit Zeitstempel");
    }

    [Fact]
    public async Task FiltersEightHundredMegabytesUnderOneSecond()
    {
        if (!HasHeadroom(1)) return;

        var path = GenerateCmTraceFile(TargetFileBytes, out _);
        using var service = NewService();
        await service.LoadFileAsync(path);

        var spec = new FilterSpec();
        spec.SetFilterText("status 0xDEADBEEF");

        // Warm the page cache so the measurement is the scan, not the first disk read
        FilterEngine.Apply(service.Store, spec);

        var sw = Stopwatch.StartNew();
        var result = FilterEngine.Apply(service.Store, spec);
        sw.Stop();

        _out.WriteLine($"Filter über {service.Store.TotalCount:N0} Einträge: " +
                       $"{sw.Elapsed.TotalMilliseconds:F0} ms, {result.Count:N0} Treffer");

        Assert.True(sw.Elapsed.TotalMilliseconds < 1000,
            $"Filterlauf {sw.Elapsed.TotalMilliseconds:F0}ms überschreitet das Budget von 1000ms");
    }

    [Fact]
    public async Task ThreeFilesStayWithinBudget()
    {
        if (!HasHeadroom(3)) return;

        var before = Memory();
        using var service = NewService();

        int total = 0;
        for (int i = 0; i < 3; i++)
        {
            var path = GenerateCmTraceFile(TargetFileBytes, out _);
            total += await service.LoadFileAsync(path);
        }

        var after = Memory();
        long heapGrowth = after.HeapMb - before.HeapMb;

        _out.WriteLine($"3 × 800 MB → {total:N0} Einträge");
        _out.WriteLine($"Heap        : +{heapGrowth} MB");
        _out.WriteLine($"WorkingSet  : +{after.WorkingSetMb - before.WorkingSetMb} MB (inkl. gemappter Dateiseiten)");
        _out.WriteLine($"Heap/Eintrag: {heapGrowth * 1024.0 * 1024 / total:F0} Byte");
        _out.WriteLine($"Sortierte Gesamtordnung: {service.Store.TotalCount:N0}");

        Assert.Equal(total, service.Store.TotalCount);
        Assert.True(heapGrowth < 1500,
            $"Managed Heap +{heapGrowth} MB überschreitet das Budget von 1500 MB");
    }

    /// <summary>
    /// Der Referenzdump samples/real-S20fe-logcat.log ist 30 MB gross. 200 MB sind das
    /// Siebenfache und damit reichlich Luft. Vor dem 10.08.2026 lief Logcat ueber den
    /// LegacyParserAdapter, also mit einem String je Zeile (rund 706 B/Eintrag).
    /// <para>
    /// Budget 320 MB, nicht knapp über der Messung: Bei genau 200 MB Zielgroesse landet die
    /// Eintragszahl (2.225.943) knapp hinter der Verdopplungsschwelle 2.097.152 von
    /// <see cref="LogFileSlice"/>s internem Record-Array (startet bei 4096, verdoppelt sich auf
    /// 4.194.304). Bei 40 B je <c>LogRecord</c> sind das 160,00 MB Array-Kapazitaet gegen
    /// 84,92 MB tatsaechlich genutzte Eintraege — 75,09 MB tote, aber GC-sichtbare Kapazitaet.
    /// Kein String je Zeile: bei 175 MB Zielgroesse (1.949.166 Eintraege, sauber unterhalb der
    /// Schwelle, Array zu ~93 % gefuellt) misst derselbe Test 52 B/Eintrag, praktisch identisch
    /// zum CmTrace-Referenzwert oben. Gemessen bei 200 MB: +178 MB Heap (84 B/Eintrag),
    /// reproduzierbar über mehrere Läufe.
    /// </para>
    /// <para>
    /// 320 MB statt z. B. 200 MB, weil ein knappes Budget gegen genau das Verdopplungsartefakt
    /// nicht robust waere, das diese Messung erst freigelegt hat: eine andere .NET-Version, ein
    /// verändertes GC-Verhalten oder eine kuenftig geaenderte Wachstumsstrategie in
    /// <see cref="LogFileSlice"/>/<c>RecordBuffer</c> koennten den Fuellgrad beim Verdoppeln
    /// verschieben und den Test grundlos rot faerben. 320 MB ist rund das 1,8-fache der
    /// gemessenen 178 MB — in der gleichen Groessenordnung Marge wie die Nachbartests
    /// (CmTrace 800 MB: 500 MB Budget bei 202 MB gemessen, ≈2,5×; Drei-Dateien-Test: 1500 MB bei
    /// 604 MB, ≈2,5×) — und deckt damit auch den Verdopplungs-Worst-Case (Array nur zur Haelfte
    /// gefuellt) komfortabel ab. Bleibt trotzdem weit unter dem, was ein wiedereingeschleppter
    /// String-je-Zeile-Pfad kosten würde (bei dieser Eintragszahl grob 1,5 GB) — die
    /// Budget-Philosophie dieser Klasse laut Klassenkommentar bleibt gewahrt: Regressionen um
    /// Groessenordnungen fangen, nicht um Prozente.
    /// </para>
    /// </summary>
    [Fact]
    public async Task LoadsTwoHundredMegabytesOfLogcatWithinBudget()
    {
        const long target = 200L * 1024 * 1024;
        if (!HasHeadroom(1)) return;

        // GenerateLogcatFile bleibt vor dem try, weil "path" fuer das finally-Delete erst danach
        // existiert; scheitert der Schreibvorgang selbst, greift stattdessen das _temp/Dispose-
        // Netz (siehe GenerateLogcatFile). Alles, was die fertige Datei danach anfasst, steht im
        // try, damit das explizite Delete auch bei einem Fehlschlag mitten im Ladevorgang greift.
        var path = GenerateLogcatFile(target, out int expected);
        try
        {
            long actualBytes = new FileInfo(path).Length;
            var before = Memory();

            var registry = new ParserRegistry(new Core.Interfaces.ILogParser[]
                               { new LogcatParser(), new UniversalTextLogParser() });
            using var service = new LogService(registry, new AnalyzerRegistry([]));

            var sw = Stopwatch.StartNew();
            int count = await service.LoadFileAsync(path);
            sw.Stop();

            var after = Memory();
            long heapGrowth = after.HeapMb - before.HeapMb;

            _out.WriteLine($"Datei      : {actualBytes / (1024.0 * 1024):F0} MB");
            _out.WriteLine($"Einträge   : {count:N0}");
            _out.WriteLine($"Ladezeit   : {sw.Elapsed.TotalSeconds:F1} s");
            _out.WriteLine($"Heap       : +{heapGrowth} MB ({before.HeapMb} → {after.HeapMb})");
            _out.WriteLine($"WorkingSet : +{after.WorkingSetMb - before.WorkingSetMb} MB " +
                           $"(enthält ~{actualBytes / (1024 * 1024)} MB gemappte Dateiseiten)");
            _out.WriteLine($"Heap/Eintrag: {heapGrowth * 1024.0 * 1024 / count:F0} Byte");

            Assert.Equal(expected, count);
            Assert.Equal(expected, service.Store.TotalCount);
            Assert.Equal(1, service.Store.NoTimestampCount); // nur der Puffer-Trenner "--------- beginning of main"
            Assert.True(sw.Elapsed.TotalSeconds < 8,
                        $"Ladezeit {sw.Elapsed.TotalSeconds:N1}s ueberschreitet das Budget von 8s");
            Assert.True(heapGrowth < 320,
                        $"Heap wuchs um {heapGrowth} MB, Budget sind 320 MB");
        }
        finally { File.Delete(path); }
    }
}
