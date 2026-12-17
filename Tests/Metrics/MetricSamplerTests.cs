using LumeLite.Core.Metrics;
using LumeLite.Plugins.PerfCounterRecorder;
using Xunit;

namespace LumeLite.Tests.Metrics;

public class MetricSamplerTests
{
    /// <summary>Hands out a prepared reading per tick, so the test decides what the counters say.</summary>
    private sealed class FakeSource : ICounterSource
    {
        private readonly Queue<IReadOnlyList<CounterSample>> _readings = new();

        public int Reads { get; private set; }

        public FakeSource Returns(params CounterSample[] samples)
        {
            _readings.Enqueue(samples);
            return this;
        }

        public IReadOnlyList<CounterSample> ReadAll()
        {
            Reads++;
            return _readings.Count > 0 ? _readings.Dequeue() : [];
        }

        public IReadOnlyList<string> Unavailable => Array.Empty<string>();
        public int CounterCount => 1;
    }

    private static CounterSample Cpu(float value, bool isDelta = false)
        => new("% Processor Time", "_Total", MetricUnit.Percent, value, isDelta);

    private static CounterSample Mem(float value)
        => new("Committed Bytes", "", MetricUnit.Bytes, value, false);

    [Fact]
    public void ASamplerStartsIdle()
    {
        var sampler = new MetricSampler(new FakeSource(), new MetricStore());

        Assert.False(sampler.IsRecording);
        Assert.Null(sampler.Current);
    }

    [Fact]
    public void StartingAddsALiveSourceToTheStore()
    {
        var store = new MetricStore();
        var sampler = new MetricSampler(new FakeSource(), store);

        sampler.Start("Live (this PC)", "#FF64B5F6");

        Assert.True(sampler.IsRecording);
        Assert.Single(store.Sources);
        Assert.True(store.Sources[0].IsLive);
        Assert.Equal("Live (this PC)", store.Sources[0].DisplayName);
    }

    [Fact]
    public void ATickWritesOneValuePerCounter()
    {
        var source = new FakeSource().Returns(Cpu(12.5f), Mem(2048f));
        var store = new MetricStore();
        var sampler = new MetricSampler(source, store);
        sampler.Start("Live", "#FFFFFF");

        sampler.Tick(1000);

        var series = store.Sources[0].Series;
        Assert.Equal(2, series.Count);
        Assert.Equal("% Processor Time", series[0].Name);
        Assert.Equal(12.5f, series[0].ValueAt(0));
        Assert.Equal(2048f, series[1].ValueAt(0));
    }

    [Fact]
    public void TheSameCounterAcrossTicksLandsInOneSeries()
    {
        var source = new FakeSource().Returns(Cpu(10f)).Returns(Cpu(20f)).Returns(Cpu(30f));
        var store = new MetricStore();
        var sampler = new MetricSampler(source, store);
        sampler.Start("Live", "#FFFFFF");

        sampler.Tick(1000);
        sampler.Tick(2000);
        sampler.Tick(3000);

        Assert.Single(store.Sources[0].Series);
        Assert.Equal(3, store.Sources[0].Series[0].Count);
        Assert.Equal(30f, store.Sources[0].Series[0].ValueAt(2));
    }

    [Fact]
    public void TheFirstReadingOfADeltaCounterIsDropped()
    {
        // A per-second counter reports the change since the previous reading; the first one has
        // no predecessor and comes back as 0. Recording it would draw a dip that never happened.
        var source = new FakeSource()
            .Returns(new CounterSample("Disk Bytes/sec", "_Total", MetricUnit.BytesPerSecond, 0f, true))
            .Returns(new CounterSample("Disk Bytes/sec", "_Total", MetricUnit.BytesPerSecond, 5000f, true));
        var store = new MetricStore();
        var sampler = new MetricSampler(source, store);
        sampler.Start("Live", "#FFFFFF");

        sampler.Tick(1000);
        sampler.Tick(2000);

        var series = store.Sources[0].Series[0];
        Assert.Equal(1, series.Count);
        Assert.Equal(5000f, series.ValueAt(0));
        Assert.Equal(2000, series.TickAt(0));
    }

    [Fact]
    public void ANonDeltaCounterKeepsItsFirstReadingEvenWhenItIsZero()
    {
        var source = new FakeSource().Returns(Cpu(0f));
        var store = new MetricStore();
        var sampler = new MetricSampler(source, store);
        sampler.Start("Live", "#FFFFFF");

        sampler.Tick(1000);

        Assert.Equal(1, store.Sources[0].Series[0].Count);
    }

    [Fact]
    public void ACounterThatAppearsLaterGetsItsOwnSeries()
    {
        // The GPU instance list is only re-enumerated every 30 s, so a counter can join mid-run.
        var source = new FakeSource().Returns(Cpu(10f)).Returns(Cpu(20f), Mem(4096f));
        var store = new MetricStore();
        var sampler = new MetricSampler(source, store);
        sampler.Start("Live", "#FFFFFF");

        sampler.Tick(1000);
        sampler.Tick(2000);

        Assert.Equal(2, store.Sources[0].Series.Count);
        Assert.Equal(1, store.Sources[0].Series[1].Count);
        Assert.Equal(2000, store.Sources[0].Series[1].TickAt(0));
    }

    [Fact]
    public void ACounterThatVanishesLeavesAGapInsteadOfAZero()
    {
        var source = new FakeSource().Returns(Cpu(10f), Mem(1f)).Returns(Cpu(20f));
        var store = new MetricStore();
        var sampler = new MetricSampler(source, store);
        sampler.Start("Live", "#FFFFFF");

        sampler.Tick(1000);
        sampler.Tick(2000);

        Assert.Equal(1, store.Sources[0].Series[1].Count);   // Mem got no second value
        Assert.Equal(2, store.Sources[0].Series[0].Count);
    }

    [Fact]
    public void TickingWhileStoppedReadsNothing()
    {
        var source = new FakeSource().Returns(Cpu(10f));
        var sampler = new MetricSampler(source, new MetricStore());

        sampler.Tick(1000);

        Assert.Equal(0, source.Reads);
    }

    [Fact]
    public void StoppingFreezesTheSourceButLeavesItInTheStore()
    {
        var source = new FakeSource().Returns(Cpu(10f)).Returns(Cpu(20f));
        var store = new MetricStore();
        var sampler = new MetricSampler(source, store);
        sampler.Start("Live", "#FFFFFF");
        sampler.Tick(1000);

        sampler.Stop();
        sampler.Tick(2000);

        Assert.False(sampler.IsRecording);
        Assert.Single(store.Sources);
        Assert.Equal(1, store.Sources[0].Series[0].Count);
    }

    [Fact]
    public void StartingAgainAddsASecondSourceRatherThanAppendingToTheFirst()
    {
        // Two recordings are two things to compare; folding them into one series would draw a
        // straight line across the gap between them.
        var source = new FakeSource().Returns(Cpu(10f)).Returns(Cpu(20f));
        var store = new MetricStore();
        var sampler = new MetricSampler(source, store);

        sampler.Start("Run 1", "#FFFFFF");
        sampler.Tick(1000);
        sampler.Stop();

        sampler.Start("Run 2", "#000000");
        sampler.Tick(2000);

        Assert.Equal(2, store.Sources.Count);
        Assert.Equal("Run 2", sampler.Current!.DisplayName);
    }

    [Fact]
    public void EachTickRaisesSampled()
    {
        var source = new FakeSource().Returns(Cpu(10f)).Returns(Cpu(20f));
        var sampler = new MetricSampler(source, new MetricStore());
        int raised = 0;
        sampler.Sampled += () => raised++;
        sampler.Start("Live", "#FFFFFF");

        sampler.Tick(1000);
        sampler.Tick(2000);

        Assert.Equal(2, raised);
    }

    [Fact]
    public void ASourceThatThrowsEndsTheRecordingInsteadOfTearingDownTheCaller()
    {
        // ICounterSource promises not to throw, but a broken implementation must not take the
        // application's timer with it.
        var sampler = new MetricSampler(new ThrowingSource(), new MetricStore());
        sampler.Start("Live", "#FFFFFF");

        sampler.Tick(1000);   // must not throw

        Assert.False(sampler.IsRecording);
    }

    private sealed class ThrowingSource : ICounterSource
    {
        public IReadOnlyList<CounterSample> ReadAll() => throw new InvalidOperationException("boom");
        public IReadOnlyList<string> Unavailable => Array.Empty<string>();
        public int CounterCount => 1;
    }

    [Fact]
    public void ADeltaCounterThatReappearsAfterAGapDropsItsFirstReadingAgain()
    {
        // Task 3 recreates PerformanceCounter handles when the GPU instance list is refreshed.
        // A freshly opened handle for a rate counter has no baseline and reports the same
        // worthless zero as any counter's very first reading - the drop must retrigger.
        var source = new FakeSource()
            .Returns(new CounterSample("Disk Bytes/sec", "_Total", MetricUnit.BytesPerSecond, 1000f, true))
            .Returns()
            .Returns(new CounterSample("Disk Bytes/sec", "_Total", MetricUnit.BytesPerSecond, 2000f, true))
            .Returns(new CounterSample("Disk Bytes/sec", "_Total", MetricUnit.BytesPerSecond, 3000f, true));
        var store = new MetricStore();
        var sampler = new MetricSampler(source, store);
        sampler.Start("Live", "#FFFFFF");

        sampler.Tick(1000);   // first ever reading: dropped
        sampler.Tick(2000);   // gap: counter absent
        sampler.Tick(3000);   // reappears: dropped again, no baseline across the gap
        sampler.Tick(4000);   // has a predecessor now: recorded

        Assert.Single(store.Sources[0].Series);   // still the same series, not a second one
        var series = store.Sources[0].Series[0];
        Assert.Equal(1, series.Count);
        Assert.Equal(3000f, series.ValueAt(0));
        Assert.Equal(4000, series.TickAt(0));
    }

    [Fact]
    public void AGaugeThatReappearsAfterAGapKeepsItsValueFromBeforeAndAfter()
    {
        // Same gap pattern as the delta test above, but a gauge has no notion of a baseline,
        // so the gap must not cost it a reading the way it costs a delta counter one.
        var source = new FakeSource()
            .Returns(Cpu(10f))
            .Returns()
            .Returns(Cpu(30f));
        var store = new MetricStore();
        var sampler = new MetricSampler(source, store);
        sampler.Start("Live", "#FFFFFF");

        sampler.Tick(1000);
        sampler.Tick(2000);
        sampler.Tick(3000);

        Assert.Single(store.Sources[0].Series);
        var series = store.Sources[0].Series[0];
        Assert.Equal(2, series.Count);
        Assert.Equal(10f, series.ValueAt(0));
        Assert.Equal(30f, series.ValueAt(1));
        Assert.Equal(3000, series.TickAt(1));
    }
}
