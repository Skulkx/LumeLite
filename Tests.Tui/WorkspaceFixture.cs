using Microsoft.Extensions.DependencyInjection;
using LumeLite.Core.Composition;
using LumeLite.Core.Interfaces;
using LumeLite.Core.Models;
using LumeLite.Core.Services;
using LumeLite.Plugins.Analyzers;
using LumeLite.Plugins.Parsers;
using LumeLite.TUI;

namespace LumeLite.TuiTests;

/// <summary>
/// Legt temporäre Logdateien an und baut einen echten Core-Dienstgraphen auf. Die TUI-Sitzung
/// liegt im temporären Verzeichnis, damit kein Test die echte Sitzungsdatei des Benutzers schreibt.
/// </summary>
public sealed class WorkspaceFixture : IDisposable
{
    private readonly string _directory;
    private readonly ServiceProvider _provider;

    /// <summary>
    /// Legt Logdateien in einem temporären Verzeichnis an. Ohne Argumente gilt: eigene
    /// TUI-Sitzungsdatei und Sample-Verzeichnis im Temp-Ordner, „Zuletzt geöffnet“ leer.
    /// <paramref name="recentFiles"/> wird vor dem Arbeitsbereich in die Sitzungsdatei
    /// geschrieben (so startet er mit gefüllter Liste); <paramref name="sampleDirectory"/>
    /// liest <see cref="TuiWorkspace.LoadSampleLogsAsync"/> und darf beim Konstruieren noch fehlen.
    /// </summary>
    public WorkspaceFixture(string? sessionFilePath = null, string? sampleDirectory = null,
                            IEnumerable<string>? recentFiles = null)
    {
        _directory = Path.Combine(Path.GetTempPath(), "mlv2-tui-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
        SessionFilePath = sessionFilePath ?? Path.Combine(_directory, "tui-session.json");
        SampleDirectory = sampleDirectory ?? Path.Combine(_directory, "samples");
        if (recentFiles is not null)
            new SessionService(SessionFilePath).Save(new AppSession { RecentFiles = recentFiles.ToList() });

        var services = new ServiceCollection();
        services.AddLogViewerCore();
        services.AddSingleton<IParserRegistry>(_ => new ParserRegistry(
        [
            new EvtxLogParser(),
            new EtwCsvParser(),
            new DockerJsonParser(),
            new JsonLinesParser(),
            new W3cExtendedLogParser(),
            new CombinedLogFormatParser(),
            new Log4NetParser(),
            new CsvAutoParser(),
            new GodotLogParser(),
            new LogcatParser(),
            new SqlServerLogParser(),
            new CmTraceLogParser(),
            new SyslogParser(),
            new JournaldParser(),
            new WindowsEventLogParser(),
            new UniversalTextLogParser(),
        ]));
        services.AddSingleton<IAnalyzerRegistry>(_ => new AnalyzerRegistry(
            [],
            [
                () => new KnownErrorPatternAnalyzer(),
                () => new RepeatedMessageAnalyzer(),
                () => new LogProfileAnalyzer(),
                () => new AndroidStabilityAnalyzer(),
                () => new AndroidPerformanceAnalyzer(),
                () => new AndroidSecurityAnalyzer(),
                () => new AndroidResourceHealthAnalyzer(),
                () => new AndroidBatteryAnalyzer(),
                () => new TaskSequenceFailureAnalyzer(),
                () => new ContentDeliveryAnalyzer(),
                () => new PolicyLocationAnalyzer(),
                () => new TaskSequenceStallAnalyzer(),
                () => new IntuneAppResultAnalyzer(),
                () => new IntuneScriptAnalyzer(),
                () => new IntuneContentDownloadAnalyzer(),
                () => new IntuneAgentHealthAnalyzer(),
                () => new GodotScriptAnalyzer(),
                () => new GodotRuntimeAnalyzer(),
                () => new GodotPerformanceAnalyzer(),
            ]));
        services.AddSingleton(new SessionService(SessionFilePath));
        services.AddSingleton(sp => ActivatorUtilities.CreateInstance<TuiWorkspace>(sp, SampleDirectory));
        _provider = services.BuildServiceProvider();
        Workspace = _provider.GetRequiredService<TuiWorkspace>();
    }

    public TuiWorkspace Workspace { get; }

    /// <summary>Der Dienst hinter dem Arbeitsbereich, für Eingriffe von außen (etwa <c>RemoveSource</c>).</summary>
    public LogService LogService => _provider.GetRequiredService<LogService>();

    /// <summary>Temporäres Verzeichnis, in dem <see cref="WriteLog"/> seine Dateien anlegt.</summary>
    public string TempDirectory => _directory;

    /// <summary>Sitzungsdatei, die der Arbeitsbereich beim Dispose beschreibt.</summary>
    public string SessionFilePath { get; }

    /// <summary>Verzeichnis, aus dem <see cref="TuiWorkspace.LoadSampleLogsAsync"/> liest.</summary>
    public string SampleDirectory { get; }

    public string WriteLog(string name, params string[] lines)
    {
        string path = Path.Combine(_directory, name);
        File.WriteAllLines(path, lines);
        return path;
    }

    /// <summary>Schreibt eine Beispieldatei ins Sample-Verzeichnis; der Name sollte mit „sample-“ beginnen.</summary>
    public string WriteSampleLog(string name, params string[] lines)
    {
        Directory.CreateDirectory(SampleDirectory);
        string path = Path.Combine(SampleDirectory, name);
        File.WriteAllLines(path, lines);
        return path;
    }

    public string WriteSampleText(string name, string content)
    {
        Directory.CreateDirectory(SampleDirectory);
        string path = Path.Combine(SampleDirectory, name);
        File.WriteAllText(path, content);
        return path;
    }

    public void Append(string path, params string[] lines)
        => File.AppendAllLines(path, lines);

    public void Dispose()
    {
        Workspace.Dispose();
        _provider.Dispose();
        try { Directory.Delete(_directory, recursive: true); }
        catch (IOException) { }
    }
}

public static class SampleLogs
{
    public static string[] Mixed(int day = 15) =>
    [
        $"2026-12-{day:00} 10:00:00,000 INFO [Web] - Server started",
        $"2026-12-{day:00} 10:00:05,000 DEBUG [Web] - Health check ok",
        $"2026-12-{day:00} 10:00:10,000 WARN [Db] - Slow query 120 ms",
        $"2026-12-{day:00} 10:00:15,000 ERROR [Db] - Timeout while connecting",
        $"2026-12-{day:00} 10:00:20,000 INFO [Web] - Request completed",
        $"2026-12-{day:00} 10:00:25,000 ERROR [Web] - Timeout while calling api",
    ];

    public static string[] SecondFile(int day = 15) =>
    [
        $"2026-12-{day:00} 10:00:07,000 INFO [Api] - Ready",
        $"2026-12-{day:00} 10:00:17,000 WARN [Api] - Retrying request",
        $"2026-12-{day:00} 10:00:27,000 ERROR [Api] - Unhandled exception",
    ];
}
