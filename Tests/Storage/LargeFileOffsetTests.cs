using System.Text;
using LumeLite.Core.Storage;
using LumeLite.Plugins.Parsers;
using Xunit;

namespace LumeLite.Tests.Storage;

/// <summary>
/// Parser block offsets are longs now; records pack the upper bits into Flags so a
/// 40-byte LogRecord can point past 2 GiB and 4 GiB.
/// </summary>
public class LargeFileOffsetTests
{
    private const long TenGiB = 10L * 1024 * 1024 * 1024;

    private static void AssertHighOffset(ISpanLogParser parser, string line, long blockOffset = TenGiB)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(line);
        var sink = new TestSink(bytes);
        parser.ParseBlock(bytes, blockOffset, 1, sink);

        Assert.NotEmpty(sink.Records);
        Assert.Equal(blockOffset, sink.Records[0].RawPosition);
        Assert.Equal(unchecked((int)(uint)blockOffset), sink.Records[0].RawOffset);
        Assert.True(sink.Records[0].RawLength > 0);
    }

    [Fact]
    public void CmTracePacksOffsetAboveFourGiB()
        => AssertHighOffset(new CmTraceLogParser(),
            "<![LOG[Message]LOG]!><time=\"14:23:45.000+000\" date=\"07-30-2026\" " +
            "component=\"CcmExec\" context=\"\" type=\"3\" thread=\"77\" file=\"f.cpp:1\">\n");

    [Fact]
    public void LogcatPacksOffsetAboveFourGiB()
        => AssertHighOffset(new LogcatParser(),
            "08-03 08:00:01.665  1341  1660 E Scheduler: Scheduled job failed: timeout after 74s\n");

    [Fact]
    public void UniversalTextPacksOffsetAboveFourGiB()
        => AssertHighOffset(new UniversalTextLogParser(),
            "2026-08-03 08:00:01.665 ERROR Something failed\n");

    [Fact]
    public void LegacyAdapterPacksOffsetAboveFourGiB()
    {
        var adapter = new LegacyParserAdapter(new StubLegacyParser());
        byte[] bytes = Encoding.UTF8.GetBytes("legacy line\n");
        var sink = new TestSink(bytes);
        adapter.ParseBlock(bytes, TenGiB, 1, sink);

        var rec = Assert.Single(sink.Records);
        Assert.Equal(TenGiB, rec.RawPosition);
        Assert.Equal(unchecked((int)(uint)TenGiB), rec.RawOffset);
        Assert.True(rec.MsgLength > 0);
    }

    private sealed class StubLegacyParser : LumeLite.Core.Interfaces.ILogParser
    {
        public string Name => "Stub";
        public string Description => "Stub";
        public IEnumerable<string> SupportedExtensions => [".log"];
        public bool CanParse(string[] firstLines) => true;

        public IEnumerable<LumeLite.Core.Models.LogEntry> Parse(IEnumerable<string> lines, string sourceFile)
            => lines.Select((line, index) => new LumeLite.Core.Models.LogEntry
            {
                LineNumber = index + 1,
                Message = line,
                RawLine = line,
                Level = LumeLite.Core.Models.LogLevel.Info,
            });
    }
}
