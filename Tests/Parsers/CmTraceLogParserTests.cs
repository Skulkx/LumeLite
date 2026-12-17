using System.Text;
using LumeLite.Core.Models;
using LumeLite.Plugins.Parsers;
using LumeLite.Core.Storage;
using LumeLite.Tests;
using Xunit;

namespace LumeLite.Tests.Parsers;

public class CmTraceLogParserTests
{
    private readonly CmTraceLogParser _parser = new();

    private TestSink Run(string content, int blockOffset = 0, int firstLine = 1)
    {
        var bytes = Encoding.UTF8.GetBytes(content);
        var sink  = new TestSink(bytes);
        _parser.ParseBlock(bytes, blockOffset, firstLine, sink);
        return sink;
    }

    private const string SingleLine =
        "<![LOG[Successfully completed the action]LOG]!><time=\"14:23:45.123+000\" date=\"07-30-2026\" " +
        "component=\"CcmExec\" context=\"\" type=\"1\" thread=\"4512\" file=\"execreqmgr.cpp:1234\">\n";

    [Fact]
    public void ParsesSingleLineEntry()
    {
        var s = Run(SingleLine);
        Assert.Single(s.Records);
        Assert.Equal("Successfully completed the action", s.Message(0));
        Assert.Equal("CcmExec",             s.Category(0));
        Assert.Equal("4512",                s.Thread(0));
        Assert.Equal("execreqmgr.cpp:1234", s.Source(0));
        Assert.Equal(LogLevel.Info,         s.Level(0));
        Assert.Equal(1,                     s.Records[0].LineNumber);
        Assert.True(s.Records[0].HasTimestamp);
    }

    [Fact]
    public void ParsedTimestampIsCorrect()
    {
        var s = Run(SingleLine);
        var dt = new DateTime(s.Records[0].TimestampUtcTicks, DateTimeKind.Utc);
        Assert.Equal(new DateTime(2026, 7, 30, 14, 23, 45, 123, DateTimeKind.Utc), dt);
    }

    [Fact]
    public void ParsesMultiLineEntryAsSingleRecord()
    {
        var s = Run("<![LOG[line one\nline two\nline three]LOG]!><time=\"14:23:45.123+000\" date=\"07-30-2026\" " +
                    "component=\"C\" context=\"\" type=\"3\" thread=\"1\" file=\"f.cpp:1\">\n");
        Assert.Single(s.Records);
        Assert.Equal("line one\nline two\nline three", s.Message(0));
        Assert.Equal(LogLevel.Error, s.Level(0));
    }

    [Fact]
    public void RawSpansTheWholeMultiLineEntry()
    {
        var s = Run("<![LOG[a\nb]LOG]!><time=\"1:0:0.0+000\" date=\"07-30-2026\" component=\"C\" " +
                    "context=\"\" type=\"1\" thread=\"1\" file=\"f\">\n");
        Assert.StartsWith("<![LOG[a", s.Raw(0));
        Assert.EndsWith(">",          s.Raw(0));
    }

    [Theory]
    [InlineData("1", LogLevel.Info)]
    [InlineData("2", LogLevel.Warning)]
    [InlineData("3", LogLevel.Error)]
    [InlineData("9", LogLevel.Info)]
    [InlineData("",  LogLevel.Info)]
    public void MapsTypeToLevel(string type, LogLevel expected)
    {
        var s = Run($"<![LOG[m]LOG]!><time=\"1:0:0.0+000\" date=\"07-30-2026\" component=\"C\" " +
                    $"context=\"\" type=\"{type}\" thread=\"1\" file=\"f\">\n");
        Assert.Equal(expected, s.Level(0));
    }

    [Fact]
    public void ParsesDollarDollarFallback()
    {
        var s = Run("Installation started $$<CcmExec><07-30-2026 14:23:45.123+000><thread=4512>\n");
        Assert.Single(s.Records);
        Assert.Equal("Installation started", s.Message(0));
        Assert.Equal("CcmExec", s.Category(0));
        Assert.Equal("4512",    s.Thread(0));
    }

    /// <summary>Regression: the date group was matched but never read, so Timestamp was always null.</summary>
    [Fact]
    public void DollarDollarFallbackExtractsTimestamp()
    {
        var s = Run("Installation started $$<CcmExec><07-30-2026 14:23:45.123+000><thread=4512>\n");
        Assert.True(s.Records[0].HasTimestamp);
        Assert.Equal(new DateTime(2026, 7, 30, 14, 23, 45, 123, DateTimeKind.Utc),
                     new DateTime(s.Records[0].TimestampUtcTicks, DateTimeKind.Utc));
    }

    /// <summary>Regression: ParseCmTraceLine returned null on mismatch and the caller dropped the line.</summary>
    [Fact]
    public void KeepsUnrecognisedLinesInsteadOfDroppingThem()
    {
        var s = Run("this is not CMTrace at all\n" + SingleLine);
        Assert.Equal(2, s.Records.Count);
        Assert.Equal("this is not CMTrace at all", s.Message(0));
        Assert.Equal(LogLevel.Unknown, s.Level(0));
        Assert.False(s.Records[0].HasTimestamp);
    }

    [Fact]
    public void KeepsMalformedLogTagInsteadOfDroppingIt()
    {
        var s = Run("<![LOG[broken]LOG]!><time=\"garbage\" date=\"nope\">\n");
        Assert.Single(s.Records);
        Assert.False(s.Records[0].HasTimestamp);
        Assert.Equal("broken", s.Message(0));
    }

    /// <summary>Regression: the multi-line buffer was never flushed at end of file.</summary>
    [Fact]
    public void EmitsUnterminatedBlockAtEndOfFile()
    {
        var s = Run(SingleLine + "<![LOG[truncated because the file was rotating");
        Assert.Equal(2, s.Records.Count);
        Assert.Contains("truncated", s.Message(1));
    }

    [Fact]
    public void IgnoresBlankLines()
    {
        var s = Run("\n\n" + SingleLine + "\n\n");
        Assert.Single(s.Records);
    }

    [Fact]
    public void HandlesCrLfLineEndings()
    {
        var s = Run(SingleLine.Replace("\n", "\r\n") + SingleLine.Replace("\n", "\r\n"));
        Assert.Equal(2, s.Records.Count);
        Assert.Equal("Successfully completed the action", s.Message(0));
        Assert.DoesNotContain('\r', s.Message(0));
    }

    [Fact]
    public void AssignsSequentialLineNumbers()
    {
        var s = Run(SingleLine + SingleLine + SingleLine);
        Assert.Equal(new[] { 1, 2, 3 }, s.Records.Select(r => r.LineNumber));
    }

    [Fact]
    public void CountsMultiLineEntryTowardsFollowingLineNumbers()
    {
        var s = Run("<![LOG[a\nb]LOG]!><time=\"1:0:0.0+000\" date=\"07-30-2026\" component=\"C\" " +
                    "context=\"\" type=\"1\" thread=\"1\" file=\"f\">\n" + SingleLine);
        Assert.Equal(1, s.Records[0].LineNumber);
        Assert.Equal(3, s.Records[1].LineNumber);   // the multi-line entry occupied lines 1 and 2
    }

    [Fact]
    public void RespectsBlockOffsetAndFirstLineNumber()
    {
        var s = Run(SingleLine, blockOffset: 1000, firstLine: 50);
        Assert.Equal(1000, s.Records[0].RawOffset);
        Assert.Equal(50,   s.Records[0].LineNumber);
    }

    [Fact]
    public void HandlesEmptyComponentAndThread()
    {
        var s = Run("<![LOG[m]LOG]!><time=\"1:0:0.0+000\" date=\"07-30-2026\" component=\"\" " +
                    "context=\"\" type=\"1\" thread=\"\" file=\"\">\n");
        Assert.Equal(string.Empty, s.Category(0));
        Assert.Equal(string.Empty, s.Thread(0));
    }

    [Fact]
    public void HandlesMessageContainingAngleBrackets()
    {
        var s = Run("<![LOG[value <foo> and >bar<]LOG]!><time=\"1:0:0.0+000\" date=\"07-30-2026\" " +
                    "component=\"C\" context=\"\" type=\"1\" thread=\"1\" file=\"f\">\n");
        Assert.Single(s.Records);
        Assert.Equal("value <foo> and >bar<", s.Message(0));
    }

    [Fact]
    public void HandlesEmptyInput()
    {
        Assert.Empty(Run("").Records);
        Assert.Empty(Run("\n\n\n").Records);
    }

    [Fact]
    public void ParsesFileWithoutTrailingNewline()
    {
        var s = Run(SingleLine.TrimEnd('\n'));
        Assert.Single(s.Records);
        Assert.Equal("Successfully completed the action", s.Message(0));
    }

    [Fact]
    public void MixesFormatsInOneFile()
    {
        var s = Run(SingleLine +
                    "plain text line\n" +
                    "Something $$<Comp><07-30-2026 15:00:00.000+000><thread=99>\n" +
                    SingleLine);
        Assert.Equal(4, s.Records.Count);
        Assert.Equal(LogLevel.Info,    s.Level(0));
        Assert.Equal(LogLevel.Unknown, s.Level(1));
        Assert.Equal("Comp",           s.Category(2));
        Assert.Equal(LogLevel.Info,    s.Level(3));
    }

    [Fact]
    public void CanParseAndTryDetectStillWork()
    {
        Assert.True(_parser.CanParse(new[] { SingleLine }));
        Assert.True(_parser.TryDetect(Encoding.UTF8.GetBytes(SingleLine)));
        Assert.True(_parser.TryDetect(Encoding.UTF8.GetBytes("x $$<C><07-30-2026 1:0:0.0+000><thread=1>")));
        Assert.False(_parser.TryDetect(Encoding.UTF8.GetBytes("Jan 15 10:30:45 host sshd[1]: hi")));
    }

    /// <summary>The legacy string API stays for LegacyParserAdapter and existing callers.</summary>
    [Fact]
    public void LegacyStringParseStillWorks()
    {
        var entries = _parser.Parse(new[] { SingleLine.TrimEnd('\n') }, "test.log").ToList();
        Assert.Single(entries);
        Assert.Equal("Successfully completed the action", entries[0].Message);
    }
}
