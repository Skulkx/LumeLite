using LumeLite.Core.Metrics;
using LumeLite.WPF.Controls;
using LumeLite.WPF.ViewModels;
using Xunit;

namespace LumeLite.Tests.ViewModels;

/// <summary>
/// The legend is rebuilt from scratch on every store change, and its selection and colours
/// have to survive that — a crashing rebuild takes every future store change down with it
/// (Task 8 review, Befund 1), and a naive rebuild would recolour curves the user never
/// touched, or let one past the ceiling, when two series share a display name (Befund 4 and
/// its own follow-up review).
/// </summary>
public class MetricLegendTests
{
    private static MetricSource SourceNamed(string filePath, string displayName, string seriesName)
    {
        var src = new MetricSource(filePath, displayName, "#4FC3F7");
        src.Add(new MetricSeries(seriesName, "", MetricUnit.Percent, 1));
        return src;
    }

    /// <summary>Four series so a default preselection (first three, no pattern matches "A"…"D")
    /// leaves one — D — free to select later.</summary>
    private static MetricSource FourSeries()
    {
        var src = new MetricSource(@"C:\perf.csv", "perf.csv", "#4FC3F7");
        foreach (string name in new[] { "A", "B", "C", "D" })
            src.Add(new MetricSeries(name, "", MetricUnit.Count, 1));
        return src;
    }

    [Fact]
    public void TwoSourcesWithTheSameDisplayNameDoNotCrashTheLegend()
    {
        // Two test runs of the same tool, or the same file pulled from two machines, land in
        // different folders but keep the same file name — MetricSource.DisplayName alone
        // cannot tell them apart.
        //
        // The collision itself only lands in MetricSeriesList once both sources have gone
        // through a rebuild — the first Add rebuilds from an empty list, the second rebuilds
        // from a list holding just the first source's one entry, neither of which has a
        // duplicate yet. The old ToDictionary call only saw the colliding pair, and so only
        // threw, on a THIRD rebuild that started from the now-duplicate list. Two Adds alone
        // would have left this test green even on the old, broken code — hence the third
        // store operation below.
        using var bed = TestBed.Create();

        var exception = Record.Exception(() =>
        {
            bed.Store.Add(SourceNamed(@"C:\run1\perf.csv", "perf.csv", "CPU"));
            bed.Store.Add(SourceNamed(@"C:\run2\perf.csv", "perf.csv", "CPU"));
            bed.Store.Add(SourceNamed(@"C:\run3\other.csv", "other.csv", "Memory"));
        });

        Assert.Null(exception);
        Assert.Equal(3, bed.Vm.MetricSeriesList.Count);
    }

    [Fact]
    public void DeselectingTheMiddleSeriesLeavesTheThirdsColourUnchanged()
    {
        using var bed = TestBed.Create();
        bed.Store.Add(FourSeries());                 // preselects the first three: A, B, C

        var middle = bed.Vm.MetricSeriesList[1];
        var third  = bed.Vm.MetricSeriesList[2];
        string thirdColourBefore = third.ColorHex;

        middle.IsSelected = false;

        Assert.Equal(thirdColourBefore, third.ColorHex);
    }

    [Fact]
    public void SelectingAnInactiveSeriesKeepsItsOwnColourAndLeavesTheOthersAlone()
    {
        using var bed = TestBed.Create();
        bed.Store.Add(FourSeries());                 // preselects the first three: A, B, C

        var first   = bed.Vm.MetricSeriesList[0];
        var middle  = bed.Vm.MetricSeriesList[1];
        var third   = bed.Vm.MetricSeriesList[2];
        var fourth  = bed.Vm.MetricSeriesList[3];     // D - not preselected
        string firstBefore  = first.ColorHex;
        string thirdBefore  = third.ColorHex;
        string fourthBefore = fourth.ColorHex;

        middle.IsSelected = false;
        fourth.IsSelected = true;

        Assert.Equal(fourthBefore, fourth.ColorHex);
        Assert.Equal(firstBefore, first.ColorHex);
        Assert.Equal(thirdBefore, third.ColorHex);

        fourth.IsSelected = false;
        Assert.Equal(fourthBefore, fourth.ColorHex);
    }

    [Fact]
    public void SelectingChipsBeyondTwelveSeriesIsNotRefusedWhileFewerThanTwelveCurvesAreOn()
    {
        // Regression: chips whose palette index wrapped onto a colour another selected chip
        // already held were refused as "more than 12" even when only a handful were selected.
        using var bed = TestBed.Create();
        var android = new MetricSource(@"C:\battery.csv", "battery.txt", "#4FC3F7");
        foreach (string name in new[] { "Battery Level", "Temperature", "Voltage", "Current" })
            android.Add(new MetricSeries(name, "", MetricUnit.Count, 1));
        var live = new MetricSource("live://x", "Live", "#4FC3F7");
        for (int i = 1; i <= 16; i++)
            live.Add(new MetricSeries($"Counter {i}", "", MetricUnit.Count, 1));
        bed.Store.Add(android);
        bed.Store.Add(live);

        var chips = bed.Vm.MetricSeriesList;
        foreach (var chip in chips) chip.IsSelected = false;
        var coloursBefore = chips.Select(c => c.ColorHex).ToList();

        int[] picks = [0, 1, 4, 8, 12, 13, 16, 17, 19];
        foreach (int index in picks)
        {
            chips[index].IsSelected = true;
            Assert.Equal(coloursBefore[index], chips[index].ColorHex);
        }

        var visible = ((ITimelineHost)bed.Vm).VisibleSeries;
        Assert.Equal(picks.Length, visible.Count);
        Assert.Empty(bed.Vm.MetricLimitHint);
    }

    [Fact]
    public void SeriesSharingADisplayNameGetDistinctColoursAndRespectTheCeiling()
    {
        // More duplicate-named, selected series than the palette has slots. Keyed on file path
        // plus display name, every one of these collided onto the very first one's dictionary
        // entry: it reused that slot and colour outright, without ever going through slot
        // assignment or the ceiling check — turning "at most N curves" into "as many curves
        // as are selected". Keyed on the MetricSeries instance, none of them collide, so each
        // goes through assignment (and refusal, once the ceiling is reached) on its own.
        using var bed = TestBed.Create();
        var src = new MetricSource(@"C:\perf.csv", "perf.csv", "#4FC3F7");
        for (int i = 0; i < MainViewModel.MaxVisibleSeries + 2; i++)
            src.Add(new MetricSeries("CPU", "", MetricUnit.Percent, 1));
        bed.Store.Add(src);

        foreach (var vm in bed.Vm.MetricSeriesList) vm.IsSelected = true;

        var visible = ((ITimelineHost)bed.Vm).VisibleSeries;

        Assert.Equal(MainViewModel.MaxVisibleSeries, visible.Count);
        Assert.Equal(visible.Count, visible.Select(v => v.ColorHex).Distinct().Count());
    }
}
