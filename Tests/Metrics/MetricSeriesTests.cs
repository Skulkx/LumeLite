using LumeLite.Core.Metrics;
using Xunit;

namespace LumeLite.Tests.Metrics;

public class MetricSeriesTests
{
    private static MetricSeries Series(int capacity = 8)
        => new("CPU", "_Total", MetricUnit.Percent, capacity);

    private static MetricSeries Filled(params (long Ticks, float Value)[] samples)
    {
        var s = new MetricSeries("CPU", "_Total", MetricUnit.Percent, samples.Length);
        foreach (var (t, v) in samples) s.Append(t, v);
        return s;
    }

    [Fact]
    public void AnEmptySeriesHasNoSpan()
    {
        var s = Series();
        Assert.Equal(0, s.Count);
        Assert.Equal(0, s.StartUtcTicks);
        Assert.Equal(0, s.EndUtcTicks);
    }

    [Fact]
    public void AppendedValuesAreReadBackInOrder()
    {
        var s = Filled((100, 1f), (200, 2f), (300, 3f));

        Assert.Equal(3, s.Count);
        Assert.Equal(100, s.TickAt(0));
        Assert.Equal(300, s.TickAt(2));
        Assert.Equal(2f,  s.ValueAt(1));
        Assert.Equal(100, s.StartUtcTicks);
        Assert.Equal(300, s.EndUtcTicks);
    }

    [Fact]
    public void ASampleOlderThanTheLastOneIsRejected()
    {
        var s = Filled((200, 1f));
        s.Append(100, 9f);

        Assert.Equal(1, s.Count);
        Assert.Equal(200, s.EndUtcTicks);
    }

    [Fact]
    public void PastCapacityTheOldestSampleIsOverwritten()
    {
        var s = Series(capacity: 3);
        for (int i = 1; i <= 5; i++) s.Append(i * 100, i);

        Assert.Equal(3, s.Count);
        Assert.Equal(300, s.TickAt(0));
        Assert.Equal(500, s.TickAt(2));
        Assert.Equal(3f,  s.ValueAt(0));
        Assert.Equal(300, s.StartUtcTicks);
        Assert.Equal(500, s.EndUtcTicks);
    }

    [Fact]
    public void TheWindowRangeCoversExactlyTheSamplesInside()
    {
        var s = Filled((100, 1f), (200, 2f), (300, 3f), (400, 4f), (500, 5f));

        var (start, end) = s.WindowRange(200, 400);

        Assert.Equal(1, start);
        Assert.Equal(4, end);          // exclusive
    }

    [Fact]
    public void TheWindowRangeReachesOneSampleBeyondEachEdge()
    {
        // Without the outer samples the drawn line would stop at the window border
        // instead of leaving it, and every curve would look like it began on screen.
        var s = Filled((100, 1f), (200, 2f), (300, 3f), (400, 4f), (500, 5f));

        var (start, end) = s.WindowRange(250, 350);

        Assert.Equal(1, start);        // 200, just before the window
        Assert.Equal(4, end);          // 400, just after it
    }

    [Fact]
    public void AWindowEntirelyBesideTheDataIsEmpty()
    {
        var s = Filled((100, 1f), (200, 2f));

        var (start, end) = s.WindowRange(900, 1000);

        Assert.Equal(end, start);
    }

    [Fact]
    public void TheIntervalIsEstimatedFromTheMedianGap()
    {
        // One outlier must not move the estimate — it is used as the gap threshold.
        var s = Filled((0, 1f), (100, 1f), (200, 1f), (5000, 1f), (5100, 1f));

        Assert.Equal(100, s.EstimatedIntervalTicks);
    }

    [Fact]
    public void ASingleSampleHasNoInterval()
        => Assert.Equal(0, Filled((100, 1f)).EstimatedIntervalTicks);
}
