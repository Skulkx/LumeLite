using LumeLite.Core.Metrics;
using LumeLite.WPF.Controls;
using Xunit;

namespace LumeLite.Tests.Metrics;

public class MetricScaleTests
{
    private static MetricSeries Of(MetricUnit unit, params float[] values)
    {
        var s = new MetricSeries("x", "", unit, values.Length);
        for (int i = 0; i < values.Length; i++) s.Append(i * 100, values[i]);
        return s;
    }

    [Fact]
    public void APercentSeriesUsesTheFixedZeroToHundredScale()
    {
        var (min, max) = MetricScale.RangeFor(Of(MetricUnit.Percent, 5f, 40f), 0, 2);

        Assert.Equal(0f,   min);
        Assert.Equal(100f, max);
    }

    [Fact]
    public void APercentSeriesAboveHundredFallsBackToItsOwnMaximum()
    {
        // Summed over GPU engines a utilisation can exceed 100; clipping it at 100 would
        // hide exactly the peak the recording was made for.
        var (min, max) = MetricScale.RangeFor(Of(MetricUnit.Percent, 5f, 260f), 0, 2);

        Assert.Equal(0f,   min);
        Assert.Equal(260f, max);
    }

    [Fact]
    public void EveryOtherUnitScalesToTheWindowMaximum()
    {
        var (min, max) = MetricScale.RangeFor(Of(MetricUnit.Bytes, 1000f, 4000f), 0, 2);

        Assert.Equal(0f,    min);
        Assert.Equal(4000f, max);
    }

    [Fact]
    public void OnlyTheSamplesInsideTheRangeCount()
    {
        var (_, max) = MetricScale.RangeFor(Of(MetricUnit.Bytes, 10f, 20f, 9000f), 0, 2);

        Assert.Equal(20f, max);
    }

    [Fact]
    public void AFlatSeriesStillGetsAHeightToDrawIn()
    {
        // Without a floor the curve would divide by a zero-height range.
        var (min, max) = MetricScale.RangeFor(Of(MetricUnit.Bytes, 7f, 7f), 0, 2);

        Assert.Equal(0f, min);
        Assert.True(max > min);
    }

    [Fact]
    public void AnEmptyRangeIsSafeToAskAbout()
    {
        var (min, max) = MetricScale.RangeFor(Of(MetricUnit.Bytes, 1f), 0, 0);

        Assert.True(max > min);
    }

    [Fact]
    public void NegativeValuesPullTheMinimumDown()
    {
        var (min, max) = MetricScale.RangeFor(Of(MetricUnit.Count, -5f, 10f), 0, 2);

        Assert.Equal(-5f, min);
        Assert.Equal(10f, max);
    }

    // ── column overload (A6 fix): must agree with the raw-sample overload it replaces on the
    // draw path, so MetricOverlay never scales a curve differently just because it now reads
    // the downsampled columns instead of walking the visible samples a second time. ──

    [Fact]
    public void TheColumnOverloadMatchesTheSampleOverloadForTheSameData()
    {
        var series = Of(MetricUnit.Bytes, 10f, 4000f, 1000f, 20f);
        var (start, end) = series.WindowRange(0, 400);
        var columns = MetricDownsampler.Reduce(series, 0, 400, left: 0, width: 400);

        var fromSamples = MetricScale.RangeFor(series, start, end);
        var fromColumns = MetricScale.RangeFor(series.Unit, columns);

        Assert.Equal(fromSamples, fromColumns);
    }

    [Fact]
    public void TheColumnOverloadAppliesThePercentPinningRule()
    {
        var series = Of(MetricUnit.Percent, 5f, 40f);
        var columns = MetricDownsampler.Reduce(series, 0, 200, left: 0, width: 200);

        var (min, max) = MetricScale.RangeFor(series.Unit, columns);

        Assert.Equal(0f,   min);
        Assert.Equal(100f, max);
    }

    [Fact]
    public void TheColumnOverloadIgnoresGapColumns()
    {
        // A gap far wider than the estimated sample interval forces MetricDownsampler to emit
        // a HasValue=false column between the two runs; that column's Min/Max are both 0 and
        // must not pull the real range down to include zero.
        var series = new MetricSeries("x", "", MetricUnit.Bytes, 4);
        series.Append(0,             500f);
        series.Append(1_000_000,     600f);
        series.Append(50_000_000,    9000f);
        series.Append(50_100_000,    9500f);

        var (start, end) = series.WindowRange(0, 60_000_000);
        var columns = MetricDownsampler.Reduce(series, 0, 60_000_000, left: 0, width: 600);

        // At least one gap column must actually be present, or this test would pass without
        // ever exercising the HasValue guard it is meant to check.
        Assert.Contains(columns, c => !c.HasValue);

        var fromSamples = MetricScale.RangeFor(series, start, end);
        var fromColumns = MetricScale.RangeFor(series.Unit, columns);

        Assert.Equal(fromSamples, fromColumns);
        // 0f, not 500f: RangeFor never lets the floor rise above zero unless a genuinely
        // negative sample pulls it down — the same convention "EveryOtherUnitScalesToTheWindow-
        // Maximum" above already relies on. What this test checks is that a gap column's own
        // (0, 0) does not additionally drag the *maximum* down, which is the failure mode a
        // naive "average every column's Min/Max, gap or not" implementation would have.
        Assert.Equal(0f,    fromColumns.Min);
        Assert.Equal(9500f, fromColumns.Max);
    }

    // ── the folding path ──────────────────────────────────────────────────────────────────
    // Everything above hands Reduce fewer samples than pixels, so it emits one column per
    // sample and nothing is ever merged. That is the easy half. The overload only earns its
    // keep on the other half — many samples folded into one pixel — and that is precisely
    // where a wrong implementation could lose an extreme, because only the column's Min/Max
    // still carry it. These tests force `end - start > columns`.

    /// <summary>Samples one tick apart, so a narrow plot has to fold many into each column.</summary>
    private static MetricSeries Dense(MetricUnit unit, params float[] values)
    {
        var s = new MetricSeries("x", "", unit, values.Length);
        for (int i = 0; i < values.Length; i++) s.Append(i + 1, values[i]);
        return s;
    }

    private static float[] Flat(int count, float value, params (int At, float Value)[] spikes)
    {
        var values = new float[count];
        Array.Fill(values, value);
        foreach (var (at, v) in spikes) values[at] = v;
        return values;
    }

    [Fact]
    public void WithManySamplesPerColumnBothOverloadsStillAgree()
    {
        // 500 samples across 10 pixels — 50 per column.
        var series = Dense(MetricUnit.Bytes, Flat(500, 100f, (137, 9000f), (312, -40f)));
        var columns = MetricDownsampler.Reduce(series, 1, 500, left: 0, width: 10);

        Assert.True(columns.Count < 500, "Reduce must fold here, or this test proves nothing");

        var (start, end) = series.WindowRange(1, 500);

        Assert.Equal(MetricScale.RangeFor(series, start, end),
                     MetricScale.RangeFor(series.Unit, columns));
    }

    [Fact]
    public void AnExtremeBuriedInsideAFoldedColumnSurvives()
    {
        // The spike sits mid-column, never on a boundary: only that column's Max still holds
        // it. Averaging the column away — or reading Avg instead of Max — loses it silently,
        // and the curve would be scaled as if the peak had never been recorded.
        var series = Dense(MetricUnit.Bytes, Flat(400, 10f, (215, 7777f)));
        var columns = MetricDownsampler.Reduce(series, 1, 400, left: 0, width: 8);

        var (_, max) = MetricScale.RangeFor(series.Unit, columns);

        Assert.Equal(7777f, max);
    }

    [Fact]
    public void ANegativeExtremeInsideAFoldedColumnAlsoSurvives()
    {
        var series = Dense(MetricUnit.Count, Flat(400, 10f, (98, -333f)));
        var columns = MetricDownsampler.Reduce(series, 1, 400, left: 0, width: 8);

        var (min, _) = MetricScale.RangeFor(series.Unit, columns);

        Assert.Equal(-333f, min);
    }

    [Fact]
    public void PercentPinningHoldsOnTheFoldingPathToo()
    {
        var series = Dense(MetricUnit.Percent, Flat(300, 12f, (150, 45f)));
        var columns = MetricDownsampler.Reduce(series, 1, 300, left: 0, width: 6);

        var (min, max) = MetricScale.RangeFor(series.Unit, columns);

        Assert.Equal(0f,   min);
        Assert.Equal(100f, max);
    }

    [Fact]
    public void APercentPeakAboveHundredBreaksThePinningOnTheFoldingPathToo()
    {
        // Summed GPU engine utilisation goes past 100; the pinning has to yield to it here
        // exactly as it does on the per-sample path.
        var series = Dense(MetricUnit.Percent, Flat(300, 12f, (150, 260f)));
        var columns = MetricDownsampler.Reduce(series, 1, 300, left: 0, width: 6);

        var (_, max) = MetricScale.RangeFor(series.Unit, columns);

        Assert.Equal(260f, max);
    }

    [Fact]
    public void AGapBetweenTwoFoldedRunsChangesNothingAboutTheRange()
    {
        // Both blocks are dense enough to fold, and the pause between them is wide enough to
        // force a gap column — the two conditions this suite never combined before.
        var series = new MetricSeries("x", "", MetricUnit.Bytes, 400);
        for (int i = 0; i < 200; i++) series.Append(i + 1, 100f + i);
        for (int i = 0; i < 200; i++) series.Append(5_000_000 + i, 3000f + i);

        var columns = MetricDownsampler.Reduce(series, 1, 5_000_200, left: 0, width: 12);

        Assert.Contains(columns, c => !c.HasValue);

        var (start, end) = series.WindowRange(1, 5_000_200);

        Assert.Equal(MetricScale.RangeFor(series, start, end),
                     MetricScale.RangeFor(series.Unit, columns));
        Assert.Equal(3199f, MetricScale.RangeFor(series.Unit, columns).Max);
    }
}
