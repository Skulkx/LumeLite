using System.Globalization;
using System.Text;
using LumeLite.Core.Models;
using LumeLite.Plugins.Parsers;
using LumeLite.Tests;
using Xunit;

namespace LumeLite.Tests.Parsers;

public class UniversalTextLogParserSpanTests
{
    private readonly UniversalTextLogParser _parser = new();

    private TestSink Run(string content, int blockOffset = 0, int firstLine = 1)
    {
        var bytes = Encoding.UTF8.GetBytes(content);
        var sink  = new TestSink(bytes);
        _parser.ParseBlock(bytes, blockOffset, firstLine, sink);
        return sink;
    }

    private static DateTime Utc(long ticks) => new(ticks, DateTimeKind.Utc);

    /// <summary>
    /// Records store UTC. A log line carries wall-clock time with no zone, which the
    /// parser reads as local — so the expected tick value is that local time converted,
    /// not the literal digits from the line.
    /// </summary>
    private static DateTime ExpectedUtc(int y, int mo, int d, int h, int mi, int se, int ms = 0)
        => DateTime.SpecifyKind(new DateTime(y, mo, d, h, mi, se, ms), DateTimeKind.Local)
                   .ToUniversalTime();

    [Fact]
    public void ParsesIso8601Timestamp()
    {
        var s = Run("2026-07-30 14:23:45.123 INFO Service started\n");
        Assert.True(s.Records[0].HasTimestamp);
        var dt = Utc(s.Records[0].TimestampUtcTicks);
        Assert.Equal(ExpectedUtc(2026, 7, 30, 14, 23, 45, 123), dt);
    }

    [Fact]
    public void ParsesIso8601WithTSeparator()
    {
        var s = Run("2026-07-30T14:23:45 ERROR boom\n");
        Assert.Equal(ExpectedUtc(2026, 7, 30, 14, 23, 45), Utc(s.Records[0].TimestampUtcTicks));
    }

    [Fact]
    public void ParsesSlashDateFormat()
    {
        var s = Run("07/30/2026 14:23:45 WARN careful\n");
        Assert.Equal(ExpectedUtc(2026, 7, 30, 14, 23, 45), Utc(s.Records[0].TimestampUtcTicks));
    }

    [Fact]
    public void ParsesDottedGermanDateFormat()
    {
        var s = Run("30.07.2026 14:23:45 INFO hallo\n");
        Assert.Equal(ExpectedUtc(2026, 7, 30, 14, 23, 45), Utc(s.Records[0].TimestampUtcTicks));
    }

    [Fact]
    public void ParsesTimeOnlyFormat()
    {
        var s = Run("14:23:45.500 DEBUG tick\n");
        Assert.True(s.Records[0].HasTimestamp);
        // The record holds UTC; the line stated a local wall-clock time, so compare there.
        var dt = Utc(s.Records[0].TimestampUtcTicks).ToLocalTime();
        Assert.Equal(14,  dt.Hour);
        Assert.Equal(23,  dt.Minute);
        Assert.Equal(45,  dt.Second);
        Assert.Equal(500, dt.Millisecond);
    }

    [Theory]
    [InlineData("TRACE",       LogLevel.Trace)]
    [InlineData("VERBOSE",     LogLevel.Trace)]
    [InlineData("DEBUG",       LogLevel.Debug)]
    [InlineData("INFO",        LogLevel.Info)]
    [InlineData("INFORMATION", LogLevel.Info)]
    [InlineData("WARN",        LogLevel.Warning)]
    [InlineData("WARNING",     LogLevel.Warning)]
    [InlineData("ERROR",       LogLevel.Error)]
    [InlineData("ERR",         LogLevel.Error)]
    [InlineData("CRIT",        LogLevel.Critical)]
    [InlineData("CRITICAL",    LogLevel.Critical)]
    [InlineData("FATAL",       LogLevel.Critical)]
    public void DetectsLevelKeyword(string keyword, LogLevel expected)
    {
        var s = Run($"2026-07-30 14:23:45 {keyword} something happened\n");
        Assert.Equal(expected, s.Level(0));
    }

    [Fact]
    public void LevelDetectionIsCaseInsensitive()
    {
        Assert.Equal(LogLevel.Error, Run("2026-07-30 14:23:45 error boom\n").Level(0));
        Assert.Equal(LogLevel.Error, Run("2026-07-30 14:23:45 Error boom\n").Level(0));
    }

    [Fact]
    public void LevelMustBeAWholeWord()
    {
        // "ERRORLEVEL" must not register as ERROR
        var s = Run("2026-07-30 14:23:45 ERRORLEVEL=0 continuing\n");
        Assert.Equal(LogLevel.Unknown, s.Level(0));
    }

    [Fact]
    public void MessageIsTrimmedAfterTheLevelToken()
    {
        var s = Run("2026-07-30 14:23:45 INFO: Service started\n");
        Assert.Equal("Service started", s.Message(0));
    }

    [Fact]
    public void MessageStripsSeparatorsAfterLevel()
    {
        Assert.Equal("go", Run("2026-07-30 14:23:45 INFO - go\n").Message(0));
        Assert.Equal("go", Run("2026-07-30 14:23:45 INFO | go\n").Message(0));
    }

    [Fact]
    public void FallsBackToWholeLineWhenNoLevelPresent()
    {
        var s = Run("just some text without markers\n");
        Assert.Single(s.Records);
        Assert.Equal("just some text without markers", s.Message(0));
        Assert.Equal(LogLevel.Unknown, s.Level(0));
        Assert.False(s.Records[0].HasTimestamp);
    }

    [Fact]
    public void SkipsBlankLines()
    {
        var s = Run("\n   \n2026-07-30 14:23:45 INFO x\n\n");
        Assert.Single(s.Records);
    }

    [Fact]
    public void HandlesCrLf()
    {
        var s = Run("2026-07-30 14:23:45 INFO one\r\n2026-07-30 14:23:46 INFO two\r\n");
        Assert.Equal(2, s.Records.Count);
        Assert.DoesNotContain('\r', s.Message(0));
    }

    [Fact]
    public void AssignsSequentialLineNumbers()
    {
        var s = Run("a\nb\nc\n");
        Assert.Equal(new[] { 1, 2, 3 }, s.Records.Select(r => r.LineNumber));
    }

    [Fact]
    public void BlankLinesStillAdvanceLineNumbers()
    {
        var s = Run("a\n\nc\n");
        Assert.Equal(new[] { 1, 3 }, s.Records.Select(r => r.LineNumber));
    }

    [Fact]
    public void RespectsBlockOffsetAndFirstLineNumber()
    {
        var s = Run("hello\n", blockOffset: 500, firstLine: 42);
        Assert.Equal(500, s.Records[0].RawOffset);
        Assert.Equal(42,  s.Records[0].LineNumber);
    }

    [Fact]
    public void ParsesLineWithoutTrailingNewline()
    {
        var s = Run("2026-07-30 14:23:45 INFO last line");
        Assert.Single(s.Records);
        Assert.Equal("last line", s.Message(0));
    }

    [Fact]
    public void HandlesEmptyInput() => Assert.Empty(Run("").Records);

    /// <summary>Same regression guard as CMTrace: timestamps must not depend on the machine's locale.</summary>
    [Theory]
    [InlineData("de-DE")]
    [InlineData("en-US")]
    [InlineData("ja-JP")]
    [InlineData("th-TH")]
    public void IsCultureIndependent(string culture)
    {
        var prev = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
            var s = Run("2026-07-30 14:23:45.123 INFO x\n");
            Assert.Equal(ExpectedUtc(2026, 7, 30, 14, 23, 45, 123), Utc(s.Records[0].TimestampUtcTicks));
        }
        finally { CultureInfo.CurrentCulture = prev; }
    }

    /// <summary>
    /// Regression: TryBuild used to store the local wall-clock ticks straight into
    /// TimestampUtcTicks. LogFileSlice.Materialize reads that field back as UTC and
    /// converts to local, so every entry came out shifted by the local offset, and files
    /// parsed here sat hours away from CMTrace and JSON sources on the merged timeline.
    /// </summary>
    [Fact]
    public void StoresUtcNotLocalWallClockTicks()
    {
        var s = Run("2026-07-30 14:23:45.123 INFO x\n");

        long offset = TimeZoneInfo.Local
            .GetUtcOffset(new DateTime(2026, 7, 30, 14, 23, 45)).Ticks;
        long localWallClock = new DateTime(2026, 7, 30, 14, 23, 45, 123).Ticks;

        Assert.Equal(localWallClock - offset, s.Records[0].TimestampUtcTicks);

        // ...and reading it back the way the UI does returns the time in the line.
        var shown = new DateTime(s.Records[0].TimestampUtcTicks, DateTimeKind.Utc).ToLocalTime();
        Assert.Equal(new DateTime(2026, 7, 30, 14, 23, 45, 123), shown);
    }

    [Fact]
    public void TryDetectAlwaysAcceptsSinceItIsTheFallback()
    {
        Assert.True(_parser.TryDetect(Encoding.UTF8.GetBytes("anything at all")));
        Assert.True(_parser.CanParse(new[] { "anything at all" }));
    }

    /// <summary>ParseLevel stays public: most other parsers use it as the canonical mapper.</summary>
    [Fact]
    public void LegacyParseLevelStillWorks()
    {
        Assert.Equal(LogLevel.Critical, UniversalTextLogParser.ParseLevel("FATAL"));
        Assert.Equal(LogLevel.Unknown,  UniversalTextLogParser.ParseLevel("NOPE"));
    }

    [Fact]
    public void LegacyStringParseStillWorks()
    {
        var entries = _parser.Parse(new[] { "2026-07-30 14:23:45 ERROR boom" }, "x.log").ToList();
        Assert.Single(entries);
        Assert.Equal(LogLevel.Error, entries[0].Level);
    }
}
