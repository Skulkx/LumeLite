using System.Text;
using LumeLite.Core.Interfaces;
using LumeLite.Core.Models;
using LumeLite.Plugins.Parsers;
using LumeLite.Core.Services;
using LumeLite.Core.Storage;

namespace LumeLite.Tests.Analyzers;

/// <summary>
/// Laesst einen <see cref="IRecordAnalyzer"/> ueber ein Log laufen, das aus Text besteht.
/// Ein Analyzer braucht seit Etappe 2 einen echten Store — LogEntry-Listen genuegen nicht mehr.
/// </summary>
internal static class AnalyzerHarness
{
    public static List<AnalysisResult> Run(IRecordAnalyzer analyzer, string content)
    {
        string path = Path.Combine(Path.GetTempPath(), $"mlv2-{Guid.NewGuid():N}.log");
        File.WriteAllText(path, content, new UTF8Encoding(false));
        try
        {
            using var service = new LogService(
                new ParserRegistry(new ILogParser[] { new UniversalTextLogParser() }),
                new AnalyzerRegistry([]));
            service.LoadFileAsync(path).GetAwaiter().GetResult();

            new LogScanContext(service.Store).Run([analyzer]);
            return analyzer.Finish().ToList();
        }
        finally { try { File.Delete(path); } catch { /* best effort */ } }
    }

    public static List<AnalysisResult> RunGodot(IRecordAnalyzer analyzer, string content)
    {
        string path = Path.Combine(Path.GetTempPath(), $"mlv2-{Guid.NewGuid():N}.log");
        File.WriteAllText(path, content, new UTF8Encoding(false));
        try
        {
            using var service = new LogService(
                new ParserRegistry(new ILogParser[] { new GodotLogParser() }),
                new AnalyzerRegistry([]));
            service.LoadFileAsync(path).GetAwaiter().GetResult();
            new LogScanContext(service.Store).Run([analyzer]);
            return analyzer.Finish().ToList();
        }
        finally { try { File.Delete(path); } catch { /* best effort */ } }
    }

    /// <summary>
    /// Wie <see cref="Run"/>, aber mit LogcatParser — fuer alles, was am Slice-Gate
    /// "Android Logcat" haengt. Die Aenderungszeit wird fest gesetzt, weil LogcatParser.ForFile
    /// daraus das im Format fehlende Jahr ableitet; der 31.12. sorgt dafuer, dass alle
    /// MM-TT-Testdaten ins selbe Jahr fallen und keines ins Vorjahr rutscht.
    /// </summary>
    public static List<AnalysisResult> RunLogcat(IRecordAnalyzer analyzer, string content)
    {
        string path = Path.Combine(Path.GetTempPath(), $"mlv2-{Guid.NewGuid():N}.log");
        File.WriteAllText(path, content, new UTF8Encoding(false));
        File.SetLastWriteTime(path, new DateTime(2026, 12, 31, 23, 59, 0, DateTimeKind.Local));
        try
        {
            using var service = new LogService(
                new ParserRegistry(new ILogParser[] { new LogcatParser(), new UniversalTextLogParser() }),
                new AnalyzerRegistry([]));
            service.LoadFileAsync(path).GetAwaiter().GetResult();

            new LogScanContext(service.Store).Run([analyzer]);
            return analyzer.Finish().ToList();
        }
        finally { try { File.Delete(path); } catch { /* best effort */ } }
    }

    /// <summary>
    /// Wie <see cref="Run"/>, aber mit dem CMTrace-Parser fuer alles, was am Slice-Gate
    /// "CMTrace" haengt. <paramref name="relativePath"/> legt Dateiname und Unterordner fest,
    /// damit die Quellklassifikation (smsts.log, CCM\Logs, IntuneManagementExtension\Logs)
    /// mitgeprueft werden kann.
    /// </summary>
    public static List<AnalysisResult> RunCmTrace(IRecordAnalyzer analyzer, string content,
                                                  string relativePath = "smsts.log")
    {
        string root = Path.Combine(Path.GetTempPath(), $"mlv2-{Guid.NewGuid():N}");
        string path = Path.Combine(root, relativePath);
        string? directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        File.WriteAllText(path, content, new UTF8Encoding(false));
        try
        {
            using var service = new LogService(
                new ParserRegistry(new ILogParser[] { new CmTraceLogParser() }),
                new AnalyzerRegistry([]));
            service.LoadFileAsync(path).GetAwaiter().GetResult();

            new LogScanContext(service.Store).Run([analyzer]);
            return analyzer.Finish().ToList();
        }
        finally { try { Directory.Delete(root, recursive: true); } catch { /* best effort */ } }
    }

    /// <summary>Baut <paramref name="count"/> Zeilen im Sekundentakt ab 10:00 Uhr.</summary>
    public static string Lines(int count, string level, Func<int, string> message,
                               int secondsApart = 1)
    {
        var sb = new StringBuilder();
        var t  = new DateTime(2026, 1, 1, 10, 0, 0);
        for (int i = 0; i < count; i++)
            sb.Append($"{t.AddSeconds((long)i * secondsApart):yyyy-MM-dd HH:mm:ss} {level} {message(i)}\n");
        return sb.ToString();
    }
}
