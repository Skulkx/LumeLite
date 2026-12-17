using LumeLite.Core.Models;
using LumeLite.WPF.Controls;
using Xunit;

namespace LumeLite.Tests.Controls;

/// <summary>
/// Die Stapelgeometrie eines Timeline-Balkens. Sie steht als eigene Klasse da, weil der
/// gedimmte Abschnitt außerhalb der Auswahl auf der Oberkante des inneren Stapels aufsetzt:
/// würde diese Höhe an zwei Stellen unabhängig hergeleitet, wäre schon eine Abweichung von
/// einem Pixel als Fuge mitten im Balken sichtbar.
/// </summary>
public class BarStackGeometryTests
{
    private const double BarArea = 100;

    private static TimelineSegment Segment(int count, double ratio,
                                           int focus = 0, double focusRatio = 0,
                                           int outside = 0, double outsideRatio = 0)
        => new()
        {
            Count              = count,   HeightRatio        = ratio,
            FocusCount         = focus,   FocusHeightRatio   = focusRatio,
            OutsideCount       = outside, OutsideHeightRatio = outsideRatio,
        };

    [Fact]
    public void AnEmptySectionHasNoHeight()
        => Assert.Equal(0, BarStackGeometry.SectionHeight(0, 0, BarArea));

    /// <summary>Ein einzelner Fehler unter Tausenden darf nicht auf null Pixel schrumpfen.</summary>
    [Fact]
    public void AVanishinglySmallSectionStillGetsOnePixel()
        => Assert.Equal(1, BarStackGeometry.SectionHeight(1, 0.0001, BarArea));

    [Fact]
    public void ASectionScalesWithItsRatio()
        => Assert.Equal(25, BarStackGeometry.SectionHeight(50, 0.25, BarArea));

    [Fact]
    public void WithoutFocusTheInsideHeightIsTheWholeSelectedShare()
        => Assert.Equal(40, BarStackGeometry.InsideHeight(
                            Segment(count: 80, ratio: 0.4), BarArea, hasFocus: false));

    /// <summary>Liegt der ganze Bucket außerhalb, sitzt der gedimmte Abschnitt auf der Grundlinie.</summary>
    [Fact]
    public void AnEmptySelectionLeavesTheOutsideSectionOnTheBaseline()
        => Assert.Equal(0, BarStackGeometry.InsideHeight(
                            Segment(count: 0, ratio: 0, outside: 80, outsideRatio: 0.4),
                            BarArea, hasFocus: false));

    /// <summary>
    /// Mit Quellenfokus besteht der innere Stapel aus zwei Abschnitten; seine Oberkante ist
    /// deren Summe — einschließlich der Ein-Pixel-Untergrenzen, die beide einzeln bekommen.
    /// </summary>
    [Fact]
    public void WithFocusTheInsideHeightIsBothSectionsTogether()
    {
        var s = Segment(count: 80, ratio: 0.4, focus: 30, focusRatio: 0.15);
        Assert.Equal(15 + 25, BarStackGeometry.InsideHeight(s, BarArea, hasFocus: true));
    }

    /// <summary>
    /// Ein Fokus ohne einen einzigen Treffer in diesem Bucket darf die Oberkante nicht
    /// verschieben — sonst versetzte das Fokussieren einer Quelle die gedimmten Abschnitte.
    /// </summary>
    [Fact]
    public void AFocusWithNoRowsInThisBucketDoesNotMoveTheTop()
    {
        var s = Segment(count: 80, ratio: 0.4);

        Assert.Equal(BarStackGeometry.InsideHeight(s, BarArea, hasFocus: false),
                     BarStackGeometry.InsideHeight(s, BarArea, hasFocus: true));
    }

    /// <summary>
    /// Wenn ein einzelner fokussierter Eintrag neben vielen anderen klein wird, greift die
    /// Ein-Pixel-Untergrenze tatsächlich. Der gedimmte Abschnitt sitzt auf dieser
    /// angehobenen Oberkante auf; wird sie zweimal unabhängig hergeleitet, ist die Fuge
    /// im Balken garantiert.
    /// </summary>
    [Fact]
    public void WithFocusAndVanishinglySmallFocusedSectionSumDiffersFromNaiveCalc()
    {
        var s = Segment(count: 80, ratio: 0.4, focus: 1, focusRatio: 0.001);
        var withFocus = BarStackGeometry.InsideHeight(s, BarArea, hasFocus: true);
        var withoutFocus = BarStackGeometry.InsideHeight(s, BarArea, hasFocus: false);

        // Focused: max(1, 0.001 * 100) = 1.0
        // Rest: max(1, 0.399 * 100) = 39.9
        // Sum: 40.9
        Assert.Equal(40.9, withFocus, 6);
        Assert.True(withFocus > withoutFocus, "Sum with focus must exceed naive calc");
    }
}
