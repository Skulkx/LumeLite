using LumeLite.Core.Metrics;
using Xunit;

namespace LumeLite.Tests.Metrics;

public class MetricStoreTests
{
    private static MetricSource SourceOver(string path, long from, long to)
    {
        var src = new MetricSource(path, System.IO.Path.GetFileName(path), "#4FC3F7");
        var s = new MetricSeries("CPU", "_Total", MetricUnit.Percent, 2);
        s.Append(from, 1f);
        s.Append(to,   2f);
        src.Add(s);
        return src;
    }

    [Fact]
    public void AnEmptyStoreHasNoData()
    {
        var store = new MetricStore();
        Assert.False(store.HasData);
        Assert.Empty(store.Sources);
    }

    [Fact]
    public void TheSpanIsTheUnionOverAllSources()
    {
        var store = new MetricStore();
        store.Add(SourceOver(@"C:\a.csv", 300, 500));
        store.Add(SourceOver(@"C:\b.csv", 100, 200));

        Assert.True(store.HasData);
        Assert.Equal(100, store.MinUtcTicks);
        Assert.Equal(500, store.MaxUtcTicks);
    }

    [Fact]
    public void ASourceWithoutSamplesDoesNotWidenTheSpan()
    {
        var store = new MetricStore();
        store.Add(SourceOver(@"C:\a.csv", 300, 500));
        store.Add(new MetricSource(@"C:\empty.csv", "empty.csv", "#FFFFFF"));

        Assert.Equal(300, store.MinUtcTicks);
        Assert.Equal(500, store.MaxUtcTicks);
    }

    [Fact]
    public void AddingASourceRaisesChanged()
    {
        var store = new MetricStore();
        int raised = 0;
        store.Changed += () => raised++;

        store.Add(SourceOver(@"C:\a.csv", 1, 2));

        Assert.Equal(1, raised);
    }

    [Fact]
    public void RemovingASourceDropsItAndRaisesChanged()
    {
        var store = new MetricStore();
        store.Add(SourceOver(@"C:\a.csv", 100, 200));
        store.Add(SourceOver(@"C:\b.csv", 300, 500));
        int raised = 0;
        store.Changed += () => raised++;

        Assert.True(store.Remove(@"C:\a.csv"));

        Assert.Single(store.Sources);
        Assert.Equal(300, store.MinUtcTicks);
        Assert.Equal(1, raised);
    }

    [Fact]
    public void RemovingAnUnknownPathChangesNothing()
    {
        var store = new MetricStore();
        store.Add(SourceOver(@"C:\a.csv", 100, 200));
        int raised = 0;
        store.Changed += () => raised++;

        Assert.False(store.Remove(@"C:\nope.csv"));

        Assert.Single(store.Sources);
        Assert.Equal(0, raised);
    }

    [Fact]
    public void PathComparisonIgnoresCase()
    {
        var store = new MetricStore();
        store.Add(SourceOver(@"C:\Logs\A.csv", 100, 200));

        Assert.True(store.Remove(@"c:\logs\a.csv"));
    }

    [Fact]
    public void ClearEmptiesTheStoreAndRaisesChangedOnce()
    {
        var store = new MetricStore();
        store.Add(SourceOver(@"C:\a.csv", 100, 200));
        store.Add(SourceOver(@"C:\b.csv", 300, 500));
        int raised = 0;
        store.Changed += () => raised++;

        store.Clear();

        Assert.Empty(store.Sources);
        Assert.False(store.HasData);
        Assert.Equal(1, raised);
    }

    [Fact]
    public void ClearingAnEmptyStoreRaisesNothing()
    {
        var store = new MetricStore();
        int raised = 0;
        store.Changed += () => raised++;

        store.Clear();

        Assert.Equal(0, raised);
    }

    [Fact]
    public void TheSourceSpanFollowsItsWidestSeries()
    {
        var src = new MetricSource(@"C:\a.csv", "a.csv", "#4FC3F7");
        var cpu = new MetricSeries("CPU", "", MetricUnit.Percent, 2);
        cpu.Append(200, 1f);
        cpu.Append(400, 1f);
        var mem = new MetricSeries("Mem", "", MetricUnit.Bytes, 2);
        mem.Append(100, 1f);
        mem.Append(300, 1f);
        src.Add(cpu);
        src.Add(mem);

        Assert.Equal(100, src.StartUtcTicks);
        Assert.Equal(400, src.EndUtcTicks);
    }

    [Fact]
    public void ThePaletteWrapsInsteadOfRunningOut()
    {
        Assert.Equal(MetricPalette.Colors[0], MetricPalette.ColorAt(0));
        Assert.Equal(MetricPalette.Colors[0], MetricPalette.ColorAt(MetricPalette.Colors.Length));
        Assert.Equal(MetricPalette.Colors[1], MetricPalette.ColorAt(MetricPalette.Colors.Length + 1));
    }

    /// <summary>
    /// Regression: Die Zahl stand frueher an zwei Stellen — in der Palette und als eigene
    /// Konstante im ViewModel. Wer nur eine aendert, bekommt entweder ungenutzte Farben oder
    /// Kurven, die keine Farbe mehr abbekommen.
    /// </summary>
    [Fact]
    public void TheCeilingFollowsThePaletteLength()
        => Assert.Equal(MetricPalette.Colors.Length, WPF.ViewModels.MainViewModel.MaxVisibleSeries);

    /// <summary>
    /// Regression: Zwei Kurven in derselben Farbe sind schlimmer als eine Kurve, die nicht
    /// gezeichnet wird — darauf beruht die ganze Slot-Vergabe. Ein Kopierfehler beim Erweitern
    /// der Palette haette genau diesen Fall geschaffen.
    /// </summary>
    [Fact]
    public void EveryPaletteColourIsDistinct()
        => Assert.Equal(MetricPalette.Colors.Length, MetricPalette.Colors.Distinct().Count());

    [Fact]
    public void ThePaletteHasRoomForTwelveCurves()
        => Assert.Equal(12, MetricPalette.Colors.Length);

    [Fact]
    public void SeriesColoursStayDistinctBeyondTheCurveCeiling()
    {
        // There can be more chips than curves drawn at once - a recording with several GPU
        // engines plus an Android log easily exceeds twelve series. Each chip still needs its
        // own stable colour so selecting it never collides with another chip's colour.
        var colours = Enumerable.Range(0, 40).Select(MetricPalette.SeriesColorAt).ToList();

        Assert.Equal(colours.Count, colours.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        for (int i = 0; i < MetricPalette.Colors.Length; i++)
            Assert.Equal(MetricPalette.Colors[i], MetricPalette.SeriesColorAt(i));
    }
}
