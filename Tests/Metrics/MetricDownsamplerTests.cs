using LumeLite.Core.Metrics;
using Xunit;

namespace LumeLite.Tests.Metrics;

public class MetricDownsamplerTests
{
    private static MetricSeries Ramp(int count, long step = 100)
    {
        var s = new MetricSeries("CPU", "", MetricUnit.Percent, count);
        for (int i = 0; i < count; i++) s.Append(i * step, i);
        return s;
    }

    [Fact]
    public void AnEmptySeriesYieldsNoColumns()
    {
        var s = new MetricSeries("CPU", "", MetricUnit.Percent, 4);
        Assert.Empty(MetricDownsampler.Reduce(s, 0, 1000, 0, 100));
    }

    [Fact]
    public void AWindowBesideTheDataYieldsNoColumns()
        => Assert.Empty(MetricDownsampler.Reduce(Ramp(10), 5000, 6000, 0, 100));

    [Fact]
    public void FewerValuesThanPixelsGivesOneColumnPerValue()
    {
        var s = Ramp(5);                                  // ticks 0,100,…,400

        var cols = MetricDownsampler.Reduce(s, 0, 400, 0, 500);

        Assert.Equal(5, cols.Count);
        Assert.All(cols, c => Assert.True(c.HasValue));
        Assert.Equal(0f, cols[0].Avg);
        Assert.Equal(4f, cols[4].Avg);
        // One value per column, so the band has no height.
        Assert.All(cols, c => Assert.Equal(c.Min, c.Max));
    }

    [Fact]
    public void ManyValuesAreFoldedOntoPixelColumnsWithMinMaxAndAverage()
    {
        // 100 samples across 10 pixels -> 10 samples per column.
        var s = Ramp(100);

        var cols = MetricDownsampler.Reduce(s, 0, 9900, 0, 10);

        Assert.Equal(10, cols.Count);
        Assert.Equal(0f,   cols[0].Min);
        Assert.Equal(9f,   cols[0].Max);
        Assert.Equal(4.5f, cols[0].Avg, 3);
        Assert.Equal(90f,  cols[9].Min);
        Assert.Equal(99f,  cols[9].Max);
    }

    [Fact]
    public void TheSpikeInsideAColumnSurvivesAsTheMaximum()
    {
        // Exactly what averaging alone would swallow: one bad second in an hour.
        var s = new MetricSeries("CPU", "", MetricUnit.Percent, 100);
        for (int i = 0; i < 100; i++) s.Append(i * 100, i == 55 ? 100f : 2f);

        var cols = MetricDownsampler.Reduce(s, 0, 9900, 0, 10);

        Assert.Equal(100f, cols[5].Max);
        Assert.Equal(2f,   cols[5].Min);
    }

    [Fact]
    public void AGapLongerThanThreeIntervalsBreaksTheLine()
    {
        var s = new MetricSeries("CPU", "", MetricUnit.Percent, 8);
        foreach (long t in new long[] { 0, 100, 200, 900, 1000, 1100 }) s.Append(t, 5f);

        var cols = MetricDownsampler.Reduce(s, 0, 1100, 0, 12);

        Assert.Contains(cols, c => !c.HasValue);
        // The break sits between the two blocks, not at either end.
        Assert.True(cols[0].HasValue);
        Assert.True(cols[^1].HasValue);
    }

    [Fact]
    public void AnOrdinaryIntervalIsNotTreatedAsAGap()
    {
        var cols = MetricDownsampler.Reduce(Ramp(20), 0, 1900, 0, 40);
        Assert.All(cols, c => Assert.True(c.HasValue));
    }

    [Fact]
    public void ColumnsAreOrderedLeftToRightAndSitInsideThePlot()
    {
        var cols = MetricDownsampler.Reduce(Ramp(50), 0, 4900, 20, 100);

        Assert.True(cols[0].X >= 20);
        Assert.True(cols[^1].X <= 120);
        for (int i = 1; i < cols.Count; i++) Assert.True(cols[i].X >= cols[i - 1].X);
    }

    [Fact]
    public void AZeroWidthPlotIsRefusedRatherThanDividedBy()
        => Assert.Empty(MetricDownsampler.Reduce(Ramp(10), 0, 900, 0, 0));
}
