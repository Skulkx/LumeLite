using System.Text;
using System.Threading.Tasks;
using LumeLite.Core.Models;
using LumeLite.Plugins.Parsers;
using LumeLite.Core.Storage;
using Xunit;

namespace LumeLite.Tests.Parsers;

public class LogcatParserSpanTests
{
    // Fester Referenzzeitpunkt, damit die Jahresregel nicht von der Systemuhr abhaengt.
    private readonly LogcatParser _parser = new(new DateTime(2026, 8, 10, 19, 50, 0));

    private TestSink Run(string content, int blockOffset = 0, int firstLine = 1)
    {
        var bytes = Encoding.UTF8.GetBytes(content);
        var sink  = new TestSink(bytes);
        _parser.ParseBlock(bytes, blockOffset, firstLine, sink);
        return sink;
    }

    private static long ExpectedUtc(int y, int mo, int d, int h, int mi, int se, int ms)
        => DateTime.SpecifyKind(new DateTime(y, mo, d, h, mi, se, ms), DateTimeKind.Local)
                   .ToUniversalTime().Ticks;

    [Fact]
    public void ParsesThreadtimeLineIntoAllFields()
    {
        var sink = Run("08-06 15:34:59.361  1341  1660 D BatteryService: level:74\n");

        Assert.Single(sink.Records);
        Assert.Equal(LogLevel.Debug, sink.Level(0));
        Assert.Equal("BatteryService", sink.Category(0));
        Assert.Equal("1660", sink.Thread(0));
        Assert.Equal("1341", sink.Source(0));       // PID liegt in SourceId
        Assert.Equal("level:74", sink.Message(0));
        Assert.Equal(ExpectedUtc(2026, 8, 6, 15, 34, 59, 361), sink.Records[0].TimestampUtcTicks);
        Assert.Equal(1, sink.Records[0].LineNumber);
    }

    [Fact]
    public void TrimsThePaddingLogcatAddsToShortTags()
    {
        var sink = Run("01-07 01:36:17.858   645   645 I vold    : Vold 3.0 firing up\n");

        Assert.Equal("vold", sink.Category(0));
        Assert.Equal("Vold 3.0 firing up", sink.Message(0));
    }

    [Theory]
    [InlineData('V', LogLevel.Trace)]
    [InlineData('D', LogLevel.Debug)]
    [InlineData('I', LogLevel.Info)]
    [InlineData('W', LogLevel.Warning)]
    [InlineData('E', LogLevel.Error)]
    [InlineData('F', LogLevel.Critical)]
    public void MapsEveryLogcatLevelCharacter(char c, LogLevel expected)
    {
        var sink = Run($"08-06 15:34:59.361  1341  1660 {c} Tag: text\n");
        Assert.Equal(expected, sink.Level(0));
    }

    [Fact]
    public void ParsesEveryLineOfAMultiLineBlock()
    {
        var sink = Run("08-06 15:34:59.361  1341  1660 D A: eins\n" +
                       "08-06 15:34:59.362  1341  1660 I B: zwei\n" +
                       "08-06 15:34:59.363  1341  1660 W C: drei\n");

        Assert.Equal(3, sink.Records.Count);
        Assert.Equal("A", sink.Category(0));
        Assert.Equal("C", sink.Category(2));
        Assert.Equal(3, sink.Records[2].LineNumber);
    }

    [Fact]
    public void HandlesCarriageReturnLineEndings()
    {
        var sink = Run("08-06 15:34:59.361  1341  1660 D A: eins\r\n");

        Assert.Single(sink.Records);
        Assert.Equal("eins", sink.Message(0));
    }

    [Fact]
    public void TryDetectAcceptsThreadtime()
        => Assert.True(_parser.TryDetect(
               Encoding.UTF8.GetBytes("08-06 15:34:59.361  1341  1660 D A: eins\n")));

    [Fact]
    public void TryDetectRejectsCmTrace()
        => Assert.False(_parser.TryDetect(
               Encoding.UTF8.GetBytes("<![LOG[hallo]LOG]!><time=\"1\" date=\"2\">\n")));

    /// <summary>
    /// Regression: Die alte Regex "(?<tag>[^\s:][^:]*?)\s*:\s*" bricht wegen des faulen
    /// Quantors am ERSTEN Doppelpunkt. Tags dieser Bauart gibt es 1.514-mal im Referenzdump
    /// samples/real-S20fe-logcat.log; sie wurden alle zu "SDHMS" verstuemmelt.
    /// </summary>
    [Fact]
    public void KeepsTagsThatContainAColon()
    {
        var sink = Run("08-06 15:34:59.361  1341  1660 I SDHMS:BatteryStatsDBProvider: query ok\n");

        Assert.Equal("SDHMS:BatteryStatsDBProvider", sink.Category(0));
        Assert.Equal("query ok", sink.Message(0));
    }

    [Fact]
    public void SplitsAtTheTagColonEvenWhenTheMessageHasMore()
    {
        var sink = Run("08-10 19:50:16.052  2937  3321 E [SC]ConfigurationManager: " +
                       "/data/x.json: open failed: ENOENT\n");

        Assert.Equal("[SC]ConfigurationManager", sink.Category(0));
        Assert.Equal("/data/x.json: open failed: ENOENT", sink.Message(0));
    }

    /// <summary>
    /// Regression: "logcat -b all" haengt mehrere Puffer aneinander, jeder mit so einer
    /// Trennzeile. Sie ist der einzige Marker fuer den Pufferwechsel und darf nicht verloren
    /// gehen — der Zeitachsen-Analyzer aus Etappe 3 haengt daran.
    /// </summary>
    [Fact]
    public void KeepsBufferSeparatorsAsUnknownRecords()
    {
        var sink = Run("--------- beginning of system\n" +
                       "08-06 15:34:59.361  1341  1660 D A: eins\n");

        Assert.Equal(2, sink.Records.Count);
        Assert.Equal(LogLevel.Unknown, sink.Level(0));
        Assert.Equal("--------- beginning of system", sink.Raw(0));
        Assert.Equal("--------- beginning of system", sink.Message(0));
        Assert.False(sink.Records[0].HasTimestamp);
        Assert.Equal(LogLevel.Debug, sink.Level(1));
    }

    [Fact]
    public void ParsesBriefFormat()
    {
        var sink = Run("E/MyTag  (1234): NullPointerException in MainActivity\n");

        Assert.Single(sink.Records);
        Assert.Equal(LogLevel.Error, sink.Level(0));
        Assert.Equal("MyTag", sink.Category(0));
        Assert.Equal("1234", sink.Source(0));
        Assert.Equal("NullPointerException in MainActivity", sink.Message(0));
        Assert.False(sink.Records[0].HasTimestamp);   // brief traegt keinen Zeitstempel
    }

    [Fact]
    public void TryDetectAcceptsBrief()
        => Assert.True(_parser.TryDetect(Encoding.UTF8.GetBytes("E/MyTag  (1234): boom\n")));

    [Fact]
    public void KeepsUnrecognisedLinesInsteadOfDroppingThem()
    {
        var sink = Run("nur irgendein Text ohne Format\n");

        Assert.Single(sink.Records);
        Assert.Equal(LogLevel.Unknown, sink.Level(0));
        Assert.Equal("nur irgendein Text ohne Format", sink.Message(0));
    }

    /// <summary>
    /// SliceIndexer zerlegt eine Datei in Bloecke und ruft ParseBlock je Block mit dem
    /// absoluten Byte-Offset und der Zeilennummer des Blockanfangs. Beides muss auf dem
    /// Record landen, sonst zeigt die Detailansicht fremde Bytes.
    /// </summary>
    [Fact]
    public void RespectsBlockOffsetAndFirstLineNumber()
    {
        var sink = Run("08-06 15:34:59.361  1341  1660 D A: eins\n", blockOffset: 5000, firstLine: 42);

        Assert.Equal(42,   sink.Records[0].LineNumber);
        Assert.Equal(5000, sink.Records[0].RawOffset);
    }

    /// <summary>
    /// Zwei sequenzielle Laeufe ueber denselben Block muessen Feld fuer Feld dasselbe liefern —
    /// belegt deterministische Zustandsverschleppung zwischen Aufrufen, aber keine Datenrennen.
    /// Fuer echte Nebenlaeufigkeit siehe <see cref="ParallelParsingYieldsTheSameRecordsAsSequential"/>.
    /// </summary>
    [Fact]
    public void ParsingTheSameBlockTwiceYieldsIdenticalRecords()
    {
        const string content = "--------- beginning of main\n" +
                               "08-06 15:34:59.361  1341  1660 D A: eins\n" +
                               "01-07 01:36:17.858   645   645 I vold    : zwei\n" +
                               "E/MyTag  (1234): drei\n";

        var a = Run(content);
        var b = Run(content);

        Assert.Equal(a.Records.Count, b.Records.Count);
        for (int i = 0; i < a.Records.Count; i++)
        {
            Assert.Equal(a.Records[i].TimestampUtcTicks, b.Records[i].TimestampUtcTicks);
            Assert.Equal(a.Records[i].RawOffset,  b.Records[i].RawOffset);
            Assert.Equal(a.Records[i].RawLength,  b.Records[i].RawLength);
            Assert.Equal(a.Records[i].LineNumber, b.Records[i].LineNumber);
            Assert.Equal(a.Records[i].Level,      b.Records[i].Level);
            Assert.Equal(a.Message(i),  b.Message(i));
            Assert.Equal(a.Category(i), b.Category(i));
            Assert.Equal(a.Thread(i),   b.Thread(i));
            Assert.Equal(a.Source(i),   b.Source(i));
        }
    }

    /// <summary>
    /// ParseBlock laeuft aus Parallel.For und darf keinen Instanzzustand mutieren. Anders als
    /// <see cref="ParsingTheSameBlockTwiceYieldsIdenticalRecords"/> (sequenziell, faengt nur
    /// deterministische Zustandsverschleppung) parst dieser Test denselben Block aus acht
    /// Threads gleichzeitig auf derselben Parser-Instanz und vergleicht jedes Ergebnis Feld fuer
    /// Feld gegen einen sequenziellen Referenzlauf — das faengt echte Datenrennen.
    /// </summary>
    [Fact]
    public void ParallelParsingYieldsTheSameRecordsAsSequential()
    {
        const string content = "--------- beginning of main\n" +
                               "08-06 15:34:59.361  1341  1660 D A: eins\n" +
                               "01-07 01:36:17.858   645   645 I vold    : zwei\n" +
                               "E/MyTag  (1234): drei\n";

        var reference = Run(content);
        var bytes     = Encoding.UTF8.GetBytes(content);
        var results   = new TestSink[8];

        Parallel.For(0, results.Length, i =>
        {
            var sink = new TestSink(bytes);
            _parser.ParseBlock(bytes, 0, 1, sink);
            results[i] = sink;
        });

        foreach (var actual in results)
        {
            Assert.Equal(reference.Records.Count, actual.Records.Count);
            for (int i = 0; i < reference.Records.Count; i++)
            {
                Assert.Equal(reference.Records[i].TimestampUtcTicks, actual.Records[i].TimestampUtcTicks);
                Assert.Equal(reference.Records[i].RawOffset,  actual.Records[i].RawOffset);
                Assert.Equal(reference.Records[i].RawLength,  actual.Records[i].RawLength);
                Assert.Equal(reference.Records[i].LineNumber, actual.Records[i].LineNumber);
                Assert.Equal(reference.Records[i].Level,      actual.Records[i].Level);
                Assert.Equal(reference.Message(i),  actual.Message(i));
                Assert.Equal(reference.Category(i), actual.Category(i));
                Assert.Equal(reference.Thread(i),   actual.Thread(i));
                Assert.Equal(reference.Source(i),   actual.Source(i));
            }
        }
    }

    /// <summary>
    /// Die Default-Implementierung von FindRecordBoundary schneidet am naechsten Zeilenumbruch.
    /// Fuer Logcat ist das richtig, weil eine Zeile ein Record ist — anders als bei CMTrace,
    /// das dafuer einen Override braucht.
    /// </summary>
    [Fact]
    public void RecordBoundaryLandsAfterTheNextNewline()
    {
        var bytes = Encoding.UTF8.GetBytes("08-06 15:34:59.361  1341  1660 D A: eins\n" +
                                           "08-06 15:34:59.362  1341  1660 D B: zwei\n");
        int boundary = ((ISpanLogParser)_parser).FindRecordBoundary(bytes, 10);

        Assert.Equal(41, boundary);   // direkt hinter dem ersten \n
    }
}
