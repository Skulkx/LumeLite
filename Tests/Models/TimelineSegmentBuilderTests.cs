using LumeLite.Core.Models;
using LumeLite.Core.Storage;
using Xunit;

namespace LumeLite.Tests.Models;

/// <summary>
/// The bucket-to-segment mapping. Every case fills errors and warnings — and their focused
/// counterparts — with different numbers, so a swapped field pair fails instead of quietly
/// drawing the wrong band.
/// </summary>
public class TimelineSegmentBuilderTests
{
    private static readonly DateTime Base = new(2026, 7, 30, 8, 0, 0, DateTimeKind.Utc);

    private static TimelineBucket Bucket(int index, int count, int errors, int warnings,
                                         int focus = 0, int focusErrors = 0, int focusWarnings = 0,
                                         int outside = 0, int outsideErrors = 0, int outsideWarnings = 0)
        => new(Base.AddMinutes(index).Ticks, Base.AddMinutes(index + 1).Ticks,
               count, errors, warnings, focus, focusErrors, focusWarnings,
               outside, outsideErrors, outsideWarnings);

    [Fact]
    public void EmptyInputYieldsNoSegments()
        => Assert.Empty(TimelineSegmentBuilder.BuildSegments([]));

    [Fact]
    public void CountsAreCopiedFieldByField()
    {
        var segments = TimelineSegmentBuilder.BuildSegments(
            [Bucket(0, count: 100, errors: 7, warnings: 23)]);

        var s = Assert.Single(segments);
        Assert.Equal(0,   s.Index);
        Assert.Equal(100, s.Count);
        Assert.Equal(7,   s.ErrorCount);
        Assert.Equal(23,  s.WarningCount);
    }

    [Fact]
    public void FocusCountsAreCopiedFieldByField()
    {
        var segments = TimelineSegmentBuilder.BuildSegments(
            [Bucket(0, count: 100, errors: 7, warnings: 23,
                    focus: 40, focusErrors: 3, focusWarnings: 11)]);

        var s = Assert.Single(segments);
        Assert.Equal(40, s.FocusCount);
        Assert.Equal(3,  s.FocusErrorCount);
        Assert.Equal(11, s.FocusWarningCount);

        // The totals must stay untouched by the focused share sitting inside them.
        Assert.Equal(7,  s.ErrorCount);
        Assert.Equal(23, s.WarningCount);
    }

    [Fact]
    public void TimesAreConvertedFromUtcToLocal()
    {
        var segments = TimelineSegmentBuilder.BuildSegments([Bucket(0, 1, 0, 0)]);

        var s = Assert.Single(segments);
        Assert.Equal(Base.ToLocalTime(),                s.StartTime);
        Assert.Equal(Base.AddMinutes(1).ToLocalTime(),  s.EndTime);
    }

    [Fact]
    public void IndicesFollowThePositionInTheBucketArray()
    {
        var segments = TimelineSegmentBuilder.BuildSegments(
            [Bucket(0, 1, 0, 0), Bucket(1, 2, 0, 0), Bucket(2, 3, 0, 0)]);

        Assert.Equal(new[] { 0, 1, 2 }, segments.Select(s => s.Index));
    }

    [Fact]
    public void HeightRatiosScaleAgainstTheBusiestBucket()
    {
        var segments = TimelineSegmentBuilder.BuildSegments(
            [Bucket(0, count: 50, errors: 1, warnings: 2),
             Bucket(1, count: 200, errors: 3, warnings: 4)]);

        Assert.Equal(0.25, segments[0].HeightRatio, 6);
        Assert.Equal(1.0,  segments[1].HeightRatio, 6);
    }

    /// <summary>
    /// The chart stacks the focused share and the remainder into one bar, which only lines
    /// up while both ratios are measured against the same maximum.
    /// </summary>
    [Fact]
    public void FocusHeightRatioUsesTheSameMaximumAsHeightRatio()
    {
        var segments = TimelineSegmentBuilder.BuildSegments(
            [Bucket(0, count: 50,  errors: 1, warnings: 2, focus: 10, focusErrors: 1, focusWarnings: 0),
             Bucket(1, count: 200, errors: 3, warnings: 4, focus: 50, focusErrors: 0, focusWarnings: 2)]);

        Assert.Equal(10 / 200.0, segments[0].FocusHeightRatio, 6);
        Assert.Equal(50 / 200.0, segments[1].FocusHeightRatio, 6);
    }

    [Fact]
    public void WithoutFocusTheFocusRatioIsZero()
    {
        var segments = TimelineSegmentBuilder.BuildSegments(
            [Bucket(0, count: 80, errors: 5, warnings: 9)]);

        var s = Assert.Single(segments);
        Assert.Equal(0, s.FocusCount);
        Assert.Equal(0.0, s.FocusHeightRatio);
        Assert.Equal(1.0, s.HeightRatio, 6);
    }

    /// <summary>Buckets can be empty across the board — the ratio must not divide by zero.</summary>
    [Fact]
    public void AllEmptyBucketsGiveZeroRatios()
    {
        var segments = TimelineSegmentBuilder.BuildSegments([Bucket(0, 0, 0, 0), Bucket(1, 0, 0, 0)]);

        Assert.All(segments, s =>
        {
            Assert.Equal(0.0, s.HeightRatio);
            Assert.Equal(0.0, s.FocusHeightRatio);
        });
    }

    [Fact]
    public void OutsideCountsAreCopiedFieldByField()
    {
        var segments = TimelineSegmentBuilder.BuildSegments(
            [Bucket(0, count: 100, errors: 7, warnings: 23,
                    outside: 40, outsideErrors: 3, outsideWarnings: 11)]);

        var s = Assert.Single(segments);
        Assert.Equal(40, s.OutsideCount);
        Assert.Equal(3,  s.OutsideErrorCount);
        Assert.Equal(11, s.OutsideWarningCount);

        // Die Zahlen innerhalb der Auswahl bleiben davon unberührt.
        Assert.Equal(100, s.Count);
        Assert.Equal(7,   s.ErrorCount);
        Assert.Equal(23,  s.WarningCount);
    }

    /// <summary>
    /// Die Skala richtet sich nach der Gesamthöhe eines Buckets, nicht nach seinem selektierten
    /// Anteil — sonst stauchte oder streckte jede Auswahl das ganze Diagramm.
    /// </summary>
    [Fact]
    public void HeightRatiosScaleAgainstInsidePlusOutside()
    {
        var segments = TimelineSegmentBuilder.BuildSegments(
            [Bucket(0, count: 50,  errors: 1, warnings: 2,
                    outside: 150, outsideErrors: 3, outsideWarnings: 4),
             Bucket(1, count: 100, errors: 3, warnings: 4)]);

        // Der volle erste Bucket ist mit 50 + 150 = 200 der größte.
        Assert.Equal(50  / 200.0, segments[0].HeightRatio,        6);
        Assert.Equal(150 / 200.0, segments[0].OutsideHeightRatio, 6);
        Assert.Equal(100 / 200.0, segments[1].HeightRatio,        6);
        Assert.Equal(0.0,         segments[1].OutsideHeightRatio, 6);
    }

    /// <summary>
    /// Die tragende Zusage des Entwurfs, direkt geprüft: dieselben Buckets, einmal mit und
    /// einmal ohne Auswahl, ergeben je Bucket exakt dieselbe Gesamthöhe. Beim Selektieren
    /// springt damit kein Balken — das Bild steht still und dimmt nur ab.
    /// </summary>
    [Fact]
    public void SelectingDoesNotChangeAnyBarsTotalHeight()
    {
        var unselected = TimelineSegmentBuilder.BuildSegments(
            [Bucket(0, count: 200, errors: 5, warnings: 6),
             Bucket(1, count: 80,  errors: 1, warnings: 2)]);

        // Dieselben Daten, aber eine Auswahl schneidet den ersten Bucket und lässt den zweiten
        // ganz draußen.
        var selected = TimelineSegmentBuilder.BuildSegments(
            [Bucket(0, count: 120, errors: 5, warnings: 6, outside: 80),
             Bucket(1, count: 0,   errors: 0, warnings: 0,
                    outside: 80, outsideErrors: 1, outsideWarnings: 2)]);

        for (int i = 0; i < unselected.Count; i++)
            Assert.Equal(unselected[i].HeightRatio,
                         selected[i].HeightRatio + selected[i].OutsideHeightRatio, 6);
    }

    [Fact]
    public void WithoutASelectionTheOutsideRatioIsZero()
    {
        var s = Assert.Single(TimelineSegmentBuilder.BuildSegments(
            [Bucket(0, count: 80, errors: 5, warnings: 9)]));

        Assert.Equal(0, s.OutsideCount);
        Assert.Equal(0.0, s.OutsideHeightRatio);
        Assert.Equal(1.0, s.HeightRatio, 6);
    }
}
