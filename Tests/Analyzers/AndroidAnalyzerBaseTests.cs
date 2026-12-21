using LumeLite.Core.Analyzers;
using LumeLite.Plugins.Analyzers;
using LumeLite.Core.Models;
using LumeLite.Core.Storage;
using Xunit;

namespace LumeLite.Tests.Analyzers;

public class AndroidAnalyzerBaseTests
{
    /// <summary>Zaehlt nur Records, die das Gate passieren.</summary>
    private sealed class Probe : AndroidAnalyzerBase
    {
        public override string Name => "Probe";
        public int Seen;

        public override void OnRecord(in LogRecord rec, ReadOnlySpan<byte> raw,
                                      ReadOnlySpan<byte> message, LogScanContext ctx, int orderIndex)
        {
            if (!IsAndroid(ctx, orderIndex)) return;
            Seen++;
        }

        public override IEnumerable<AnalysisResult> Finish() => [];
    }

    /// <summary>Meldet, ob der Tag des ersten Records passt.</summary>
    private sealed class TagProbe : AndroidAnalyzerBase
    {
        private readonly string _tag;
        public TagProbe(string tag) => _tag = tag;

        public override string Name => "TagProbe";
        public int Matches;

        public override void OnRecord(in LogRecord rec, ReadOnlySpan<byte> raw,
                                      ReadOnlySpan<byte> message, LogScanContext ctx, int orderIndex)
        {
            if (!IsAndroid(ctx, orderIndex)) return;
            if (TagIs(ctx, orderIndex, in rec, _tag)) Matches++;
        }

        public override IEnumerable<AnalysisResult> Finish() => [];
    }

    [Fact]
    public void IgnoresRecordsFromNonLogcatSources()
    {
        var probe = new Probe();
        AnalyzerHarness.Run(probe, "2026-01-01 10:00:00 INFO not a logcat line\n");
        Assert.Equal(0, probe.Seen);
    }

    [Fact]
    public void SeesRecordsFromLogcatSources()
    {
        var probe = new Probe();
        AnalyzerHarness.RunLogcat(probe,
            "01-01 10:00:00.000  100  100 I Tag: hello\n" +
            "01-01 10:00:01.000  100  100 I Tag: world\n");
        Assert.Equal(2, probe.Seen);
    }

    [Fact]
    public void TagIsMatchesTheExactTagOnly()
    {
        var probe = new TagProbe("Watchdog");
        AnalyzerHarness.RunLogcat(probe,
            "01-01 10:00:00.000  100  100 I Watchdog: echt\n" +
            "01-01 10:00:01.000  100  100 I PackageWatchdog: nicht gemeint\n" +
            "01-01 10:00:02.000  100  100 I WatchdogHelper: auch nicht\n");

        Assert.Equal(1, probe.Matches);
    }

    [Fact]
    public void TagIsReportsNothingWhenTheTagNeverOccurs()
    {
        var probe = new TagProbe("tombstoned");
        AnalyzerHarness.RunLogcat(probe, "01-01 10:00:00.000  100  100 I Tag: nichts\n");
        Assert.Equal(0, probe.Matches);
    }

    [Fact]
    public void SignalCounterKeepsFirstOccurrenceAndCapsIdsAtFifty()
    {
        var c = new SignalCounter("Test", "needle");
        Assert.True(c.TryHit("a needle here"u8));
        Assert.False(c.TryHit("nothing"u8));

        for (int i = 0; i < 60; i++)
            c.Record(new LogRecord { LineNumber = i + 1, TimestampUtcTicks = LogRecord.NoTimestamp }, i);

        Assert.Equal(60, c.Count);
        Assert.Equal(50, c.Ids.Count);
        Assert.Equal(1,  c.FirstLineNumber);
    }

    [Fact]
    public void SignalCounterMatchesCaseInsensitively()
        => Assert.True(new SignalCounter("Test", "needle").TryHit("A NEEDLE HERE"u8));

    [Fact]
    public void SignalCounterWithoutLiteralsNeverHitsOnItsOwn()
        => Assert.False(new SignalCounter("Test").TryHit("anything at all"u8));
}
