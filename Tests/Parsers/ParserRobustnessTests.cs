using System.Text;
using LumeLite.Core.Analyzers;
using LumeLite.Plugins.Analyzers;
using LumeLite.Core.Interfaces;
using LumeLite.Core.Models;
using LumeLite.Core.Services;
using LumeLite.Core.Storage;
using LumeLite.Plugins.Parsers;
using Xunit;

namespace LumeLite.Tests.Parsers;

/// <summary>
/// Deterministic robustness smoke for the text parsers: malformed, truncated,
/// binary and mutated inputs must never throw unhandled exceptions, produce invalid
/// record offsets, or hang. Complements the exact-format parser tests.
/// </summary>
public class ParserRobustnessTests
{
    private static ISpanLogParser[] SpanParsers() =>
    [
        new CmTraceLogParser(),
        new GodotLogParser(),
        new LogcatParser(new DateTime(2026, 12, 17, 12, 0, 0, DateTimeKind.Local)),
        new UniversalTextLogParser(),
    ];

    private static ILogParser[] LegacyParsers() =>
    [
        new CsvAutoParser(),
        new EtwCsvParser(),
        new DockerJsonParser(),
        new JsonLinesParser(),
        new SyslogParser(),
        new JournaldParser(),
        new CombinedLogFormatParser(),
        new Log4NetParser(),
        new W3cExtendedLogParser(),
        new SqlServerLogParser(),
        new WindowsEventLogParser(),
    ];

    private static IEnumerable<(string Label, byte[] Bytes)> Corpus()
    {
        yield return ("empty", Array.Empty<byte>());
        yield return ("newlines", Encoding.UTF8.GetBytes(new string('\n', 2_000)));
        yield return ("utf8-bom-only", [0xEF, 0xBB, 0xBF]);
        yield return ("invalid-utf8-binary", [0xFF, 0xFE, 0x00, 0x80, 0xC0, 0xAF, 0x1B, 0x5B, 0x33, 0x31, 0x6D, 0x0A]);
        yield return ("nul-and-controls", Encoding.UTF8.GetBytes("\0\0\u0001\u001b[31m\uFFFD text\n"));
        yield return ("long-line-20k", Encoding.UTF8.GetBytes(new string('a', 20_000) + "\n"));
        yield return ("long-cmtrace", Encoding.UTF8.GetBytes(
            "<![LOG[" + new string('m', 5_000) + "]LOG]!><time=\"" + new string('9', 500) +
            "\" date=\"99-99-9999\" component=\"C\" context=\"\" type=\"999\" thread=\"-1\" file=\"f\">\n"));
        yield return ("long-logcat-numbers", Encoding.UTF8.GetBytes(
            "99-99 99:99:99.999999999  9999999999 9999999999 Z ::: " + new string('9', 500) + "\n"));
        yield return ("truncated-logcat", Encoding.UTF8.GetBytes("08-06 15:34:59.361  1341"));
        yield return ("truncated-cmtrace", Encoding.UTF8.GetBytes("<![LOG[unterminated]LOG]!><time=\"14:23"));
        yield return ("unclosed-csv", Encoding.UTF8.GetBytes("\"unterminated,field,with,comma\n"));
        yield return ("deep-json", Encoding.UTF8.GetBytes(
            "{\"log\":\"" + new string('[', 200) + new string(']', 200) + "\",\"stream\":\"stdout\",\"time\":\"2026-01-01T00:00:00Z\"}\n"));
        yield return ("malformed-json", Encoding.UTF8.GetBytes("{\"log\":\"x\"\n{\"time\":123}\n[1,2,3]\n"));
        yield return ("crlf-and-tabs", Encoding.UTF8.GetBytes("a\tb\r\nc\r\nd\r\n"));
        yield return ("w3c-and-log4net-garbage", Encoding.UTF8.GetBytes(
            "#Fields: date time c-ip cs-method cs-uri-stem sc-status\n2026-01-01\nWARN [x] y\n"));

        var random = new Random(20261217);
        for (int i = 0; i < 30; i++)
        {
            var bytes = new byte[random.Next(0, 600)];
            random.NextBytes(bytes);
            yield return ($"random-bytes-{i}", bytes);
        }

        for (int i = 0; i < 30; i++)
        {
            var sb = new StringBuilder();
            int lines = random.Next(1, 12);
            const string alphabet = "abcXYZ0123456789 ,;:\"[]{}()<>\\|/=+\t\r\n";
            for (int l = 0; l < lines; l++)
            {
                int length = random.Next(0, 80);
                for (int c = 0; c < length; c++) sb.Append(alphabet[random.Next(alphabet.Length)]);
                sb.Append('\n');
            }
            yield return ($"random-ascii-{i}", Encoding.UTF8.GetBytes(sb.ToString()));
        }
    }

    private static void AssertSinkCoherent(TestSink sink)
    {
        for (int i = 0; i < sink.Records.Count; i++)
        {
            Assert.True(sink.Records[i].LineNumber >= 1, "line number must be 1-based");
            _ = sink.Raw(i);
            _ = sink.Message(i);
            _ = sink.Category(i);
            _ = sink.Thread(i);
            _ = sink.Source(i);
        }
    }

    [Fact]
    public void SpanParsersSurviveMalformedAndMutatedInputs()
    {
        foreach (var parser in SpanParsers())
        {
            foreach (var (label, bytes) in Corpus())
            {
                try
                {
                    _ = parser.TryDetect(bytes);
                    var sink = new TestSink(bytes);
                    parser.ParseBlock(bytes, 0, 1, sink);
                    AssertSinkCoherent(sink);
                }
                catch (Exception ex)
                {
                    Assert.Fail($"{parser.Name} failed on {label}: {ex}");
                }
            }
        }
    }

    [Fact]
    public void LegacyParsersAndAdapterSurviveMalformedAndMutatedInputs()
    {
        foreach (var parser in LegacyParsers())
        {
            foreach (var (label, bytes) in Corpus())
            {
                try
                {
                    var adapter = new LegacyParserAdapter(parser);
                    _ = adapter.TryDetect(bytes);

                    var lines = Encoding.UTF8.GetString(bytes)
                        .Split('\n', StringSplitOptions.RemoveEmptyEntries)
                        .Select(l => l.TrimEnd('\r'))
                        .ToArray();
                    _ = parser.CanParse(lines.Take(10).ToArray());

                    var sink = new TestSink(bytes);
                    adapter.ParseBlock(bytes, 0, 1, sink);
                    AssertSinkCoherent(sink);
                }
                catch (Exception ex)
                {
                    Assert.Fail($"{parser.Name} failed on {label}: {ex}");
                }
            }
        }
    }

    [Fact]
    public async Task AllAnalyzersSurviveMalformedStoresLoadedThroughTheRealPipeline()
    {
        ILogParser[] parsers =
        [
            .. SpanParsers(),
            .. LegacyParsers(),
            new EvtxLogParser(),
        ];
        IRecordAnalyzer[] analyzers =
        [
            new KnownErrorPatternAnalyzer(),
            new RepeatedMessageAnalyzer(),
            new LogProfileAnalyzer(),
            new AndroidStabilityAnalyzer(),
            new AndroidPerformanceAnalyzer(),
            new AndroidResourceHealthAnalyzer(),
            new AndroidBatteryAnalyzer(),
            new AndroidSecurityAnalyzer(),
            new GodotScriptAnalyzer(),
            new GodotRuntimeAnalyzer(),
            new GodotPerformanceAnalyzer(),
        ];

        var inputs = Corpus().Where(c => c.Label is
            "newlines" or "invalid-utf8-binary" or "nul-and-controls" or
            "long-line-20k" or "truncated-logcat" or "truncated-cmtrace" or
            "unclosed-csv" or "deep-json" or "malformed-json" or "random-bytes-1" or "random-ascii-3");

        foreach (var (label, bytes) in inputs)
        {
            string path = Path.Combine(Path.GetTempPath(), $"mlv2-fuzz-{Guid.NewGuid():N}.log");
            File.WriteAllBytes(path, bytes);
            try
            {
                using var service = new LogService(
                    new ParserRegistry(parsers),
                    new AnalyzerRegistry([], analyzers.Select(a => (Func<IRecordAnalyzer>)(() => a)).ToArray()));
                await service.LoadFileAsync(path);

                new LogScanContext(service.Store).Run(analyzers);
                foreach (var analyzer in analyzers) _ = analyzer.Finish().ToList();
            }
            catch (Exception ex)
            {
                Assert.Fail($"Pipeline/analyzers failed on {label}: {ex}");
            }
            finally { try { File.Delete(path); } catch { /* best effort */ } }
        }
    }
}
