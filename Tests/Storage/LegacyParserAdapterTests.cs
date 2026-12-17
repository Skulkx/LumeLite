using System.Text;
using LumeLite.Core.Interfaces;
using LumeLite.Core.Models;
using LumeLite.Plugins.Parsers;
using LumeLite.Core.Storage;
using LumeLite.Tests;
using Xunit;

namespace LumeLite.Tests.Storage;

/// <summary>Stand-in for the string-based parsers, so the adapter is tested in isolation.</summary>
internal sealed class FakeLegacyParser : ILogParser
{
    private readonly Func<string, int, LogEntry?> _make;

    public FakeLegacyParser(Func<string, int, LogEntry?> make) => _make = make;

    public string Name => "Fake";
    public string Description => "test double";
    public IEnumerable<string> SupportedExtensions => new[] { ".log" };
    public bool CanParse(string[] firstLines) => firstLines.Any(l => l.StartsWith("FAKE", StringComparison.Ordinal));

    public IEnumerable<LogEntry> Parse(IEnumerable<string> lines, string sourceFile)
    {
        int n = 0;
        foreach (var line in lines)
        {
            n++;
            var e = _make(line, n);
            if (e != null) yield return e;
        }
    }
}

public class LegacyParserAdapterTests
{
    private static TestSink Run(ILogParser inner, string content, int blockOffset = 0, int firstLine = 1)
    {
        var bytes   = Encoding.UTF8.GetBytes(content);
        var sink    = new TestSink(bytes);
        var adapter = new LegacyParserAdapter(inner);
        adapter.ParseBlock(bytes, blockOffset, firstLine, sink);
        return sink;
    }

    [Fact]
    public void MessageThatIsSubstringOfRawUsesRelativeOffsets()
    {
        var inner = new FakeLegacyParser((line, n) => new LogEntry
        {
            RawLine = line, LineNumber = n, Message = "the message", Level = LogLevel.Warning
        });

        var s = Run(inner, "PREFIX the message SUFFIX\n");
        Assert.Equal("the message", s.Message(0));
        Assert.Equal(LogRecordFlags.None, (LogRecordFlags)s.Records[0].Flags);
        Assert.Equal(7, s.Records[0].MsgStart);
    }

    [Fact]
    public void MessageThatIsNotSubstringGoesToOverflow()
    {
        var inner = new FakeLegacyParser((line, n) => new LogEntry
        {
            RawLine = line, LineNumber = n, Message = "unescaped \"value\"", Level = LogLevel.Info
        });

        var s = Run(inner, "{\"msg\":\"unescaped \\\"value\\\"\"}\n");
        Assert.True(((LogRecordFlags)s.Records[0].Flags).HasFlag(LogRecordFlags.MsgInOverflow));
        Assert.Equal("unescaped \"value\"", s.Message(0));
    }

    [Fact]
    public void OverflowIndicesStayDistinctAcrossManyEntries()
    {
        var inner = new FakeLegacyParser((line, n) => new LogEntry
        {
            RawLine = line, LineNumber = n, Message = $"not-in-raw-{n}", Level = LogLevel.Info
        });

        var content = string.Concat(Enumerable.Range(0, 500).Select(i => $"line {i}\n"));
        var s = Run(inner, content);

        Assert.Equal(500, s.Records.Count);
        for (int i = 0; i < 500; i++) Assert.Equal($"not-in-raw-{i + 1}", s.Message(i));
    }

    [Fact]
    public void RawAlwaysPointsAtTheOriginalBytes()
    {
        var inner = new FakeLegacyParser((line, n) => new LogEntry
        {
            RawLine = line, LineNumber = n, Message = "x", Level = LogLevel.Info
        });

        var s = Run(inner, "first line\nsecond line\n");
        Assert.Equal("first line",  s.Raw(0));
        Assert.Equal("second line", s.Raw(1));
    }

    [Fact]
    public void LocalTimestampBecomesUtcTicks()
    {
        var local = new DateTime(2026, 7, 30, 14, 0, 0, DateTimeKind.Local);
        var inner = new FakeLegacyParser((line, n) => new LogEntry
        {
            RawLine = line, LineNumber = n, Message = line, Timestamp = local
        });

        var s = Run(inner, "x\n");
        Assert.Equal(local.ToUniversalTime().Ticks, s.Records[0].TimestampUtcTicks);
    }

    [Fact]
    public void UnspecifiedKindIsTreatedAsLocal()
    {
        var unspecified = new DateTime(2026, 7, 30, 14, 0, 0, DateTimeKind.Unspecified);
        var inner = new FakeLegacyParser((line, n) => new LogEntry
        {
            RawLine = line, LineNumber = n, Message = line, Timestamp = unspecified
        });

        var s = Run(inner, "x\n");
        var expected = DateTime.SpecifyKind(unspecified, DateTimeKind.Local).ToUniversalTime().Ticks;
        Assert.Equal(expected, s.Records[0].TimestampUtcTicks);
    }

    [Fact]
    public void NullTimestampBecomesNoTimestamp()
    {
        var inner = new FakeLegacyParser((line, n) => new LogEntry
        {
            RawLine = line, LineNumber = n, Message = line, Timestamp = null
        });

        Assert.False(Run(inner, "x\n").Records[0].HasTimestamp);
    }

    [Fact]
    public void InternsCategoryThreadAndSource()
    {
        var inner = new FakeLegacyParser((line, n) => new LogEntry
        {
            RawLine = line, LineNumber = n, Message = line,
            Category = "MyCat", ThreadId = "42", Source = "file.cs:1"
        });

        var s = Run(inner, "x\n");
        Assert.Equal("MyCat",     s.Category(0));
        Assert.Equal("42",        s.Thread(0));
        Assert.Equal("file.cs:1", s.Source(0));
    }

    [Fact]
    public void NullFieldsInternAsEmpty()
    {
        var inner = new FakeLegacyParser((line, n) => new LogEntry
        {
            RawLine = line, LineNumber = n, Message = line, Category = null, ThreadId = null, Source = null
        });

        var s = Run(inner, "x\n");
        Assert.Equal(string.Empty, s.Category(0));
        Assert.Equal(string.Empty, s.Thread(0));
    }

    [Fact]
    public void RespectsBlockOffsetAndFirstLineNumber()
    {
        var inner = new FakeLegacyParser((line, n) => new LogEntry
        {
            RawLine = line, LineNumber = n, Message = line
        });

        var s = Run(inner, "a\nb\n", blockOffset: 900, firstLine: 30);
        Assert.Equal(900, s.Records[0].RawOffset);
        Assert.Equal(30,  s.Records[0].LineNumber);
        Assert.Equal(902, s.Records[1].RawOffset);
        Assert.Equal(31,  s.Records[1].LineNumber);
    }

    [Fact]
    public void SkippedLinesDoNotShiftRemainingRecords()
    {
        // JsonLinesParser drops malformed lines; the survivors must keep their positions
        var inner = new FakeLegacyParser((line, n) =>
            line.StartsWith("bad", StringComparison.Ordinal)
                ? null
                : new LogEntry { RawLine = line, LineNumber = n, Message = line });

        var s = Run(inner, "good one\nbad line\ngood two\n");
        Assert.Equal(2, s.Records.Count);
        Assert.Equal("good one", s.Raw(0));
        Assert.Equal("good two", s.Raw(1));
        Assert.Equal(1, s.Records[0].LineNumber);
        Assert.Equal(3, s.Records[1].LineNumber);
    }

    [Fact]
    public void DelegatesMetadataToInnerParser()
    {
        var inner   = new FakeLegacyParser((line, n) => null);
        var adapter = new LegacyParserAdapter(inner);

        Assert.Equal("Fake", adapter.Name);
        Assert.Equal(inner.Description, adapter.Description);
        Assert.Equal(inner.SupportedExtensions, adapter.SupportedExtensions);
        Assert.Same(inner, adapter.Inner);
        Assert.True(adapter.CanParse(new[] { "FAKE line" }));
        Assert.False(adapter.CanParse(new[] { "other" }));
    }

    [Fact]
    public void TryDetectAsksTheInnerParser()
    {
        var adapter = new LegacyParserAdapter(new FakeLegacyParser((line, n) => null));
        Assert.True(adapter.TryDetect(Encoding.UTF8.GetBytes("FAKE header\nmore\n")));
        Assert.False(adapter.TryDetect(Encoding.UTF8.GetBytes("nothing here\n")));
    }

    [Fact]
    public void HandlesEmptyBlock()
        => Assert.Empty(Run(new FakeLegacyParser((line, n) => new LogEntry { RawLine = line, LineNumber = n }), "").Records);

    /// <summary>End-to-end with a real parser: adapter -> slice -> Materialize.</summary>
    [Fact]
    public void RoundTripsARealParserThroughASlice()
    {
        var path = Path.Combine(Path.GetTempPath(), $"mlv2-{Guid.NewGuid():N}.log");
        File.WriteAllText(path, "Jan 15 10:30:45 myhost sshd[1234]: accepted password\n", new UTF8Encoding(false));
        try
        {
            using var mapped = MappedLogFile.Open(path);
            using var slice  = new LogFileSlice(0, path, mapped, "Syslog");
            var adapter = new LegacyParserAdapter(new SyslogParser());
            adapter.ParseBlock(mapped.Span, 0, 1, slice);

            Assert.Equal(1, slice.Count);
            var e = slice.Materialize(0);
            Assert.Equal("Jan 15 10:30:45 myhost sshd[1234]: accepted password", e.RawLine);
            Assert.Contains("accepted password", e.Message);
            Assert.Equal(path, e.SourceFile);
        }
        finally { try { File.Delete(path); } catch { /* best effort */ } }
    }
}
