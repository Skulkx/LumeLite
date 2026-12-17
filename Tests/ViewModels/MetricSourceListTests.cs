using System.Linq;
using System.Text;
using LumeLite.Core.Metrics;
using LumeLite.WPF.ViewModels;
using Xunit;

namespace LumeLite.Tests.ViewModels;

/// <summary>
/// Part B of the final fix wave: performance-log sources never showed up in the sidebar at
/// all — no file name, no colour, no close button, and the metric branch in CloseSource was
/// dead code because it expected a FileSourceViewModel a metric source never produces. These
/// tests cover the replacement: MainViewModel.MetricSources following the store, and
/// CloseMetricSourceCommand closing exactly the one card it was given.
/// </summary>
public class MetricSourceListTests : IDisposable
{
    private readonly List<string> _temp = new();

    private string WritePdhCsv(string counterName = "% Processor Time")
    {
        string p = Path.Combine(Path.GetTempPath(), $"mlv2-{Guid.NewGuid():N}.csv");
        File.WriteAllText(p,
            $"\"(PDH-CSV 4.0)\",\"\\\\PC\\Processor Information(_Total)\\{counterName}\"\n"
            + "\"08/03/2026 10:00:00.000\",\"12.5\"\n",
            new UTF8Encoding(false));
        _temp.Add(p);
        return p;
    }

    public void Dispose()
    {
        foreach (string p in _temp) { try { File.Delete(p); } catch { /* best effort */ } }
    }

    private static MetricSource SourceOver(string path)
    {
        var src = new MetricSource(path, Path.GetFileName(path), "#4FC3F7");
        var s = new MetricSeries("CPU", "", MetricUnit.Percent, 1);
        s.Append(100, 1f);
        src.Add(s);
        return src;
    }

    [Fact]
    public void TheCollectionIsEmptyBeforeAnySourceIsOpen()
    {
        using var bed = TestBed.Create();

        Assert.Empty(bed.Vm.MetricSources);
    }

    [Fact]
    public void TheCollectionFollowsTheStoreWhenASourceIsAdded()
    {
        using var bed = TestBed.Create();

        bed.Store.Add(SourceOver(@"C:\a.csv"));

        Assert.Single(bed.Vm.MetricSources);
        Assert.Equal(@"C:\a.csv", bed.Vm.MetricSources[0].FilePath);
    }

    [Fact]
    public void TheCollectionFollowsTheStoreWhenASourceIsRemoved()
    {
        using var bed = TestBed.Create();
        bed.Store.Add(SourceOver(@"C:\a.csv"));
        bed.Store.Add(SourceOver(@"C:\b.csv"));

        bed.Store.Remove(@"C:\a.csv");

        Assert.Single(bed.Vm.MetricSources);
        Assert.Equal(@"C:\b.csv", bed.Vm.MetricSources[0].FilePath);
    }

    [Fact]
    public void ClosingOneMetricSourceLeavesTheOtherInBothTheStoreAndTheCollection()
    {
        using var bed = TestBed.Create();
        bed.Store.Add(SourceOver(@"C:\a.csv"));
        bed.Store.Add(SourceOver(@"C:\b.csv"));

        var toClose = bed.Vm.MetricSources.Single(v => v.FilePath == @"C:\a.csv");
        bed.Vm.CloseMetricSourceCommand.Execute(toClose);

        Assert.Single(bed.Store.Sources);
        Assert.Equal(@"C:\b.csv", bed.Store.Sources[0].FilePath);
        Assert.Single(bed.Vm.MetricSources);
        Assert.Equal(@"C:\b.csv", bed.Vm.MetricSources[0].FilePath);
    }

    [Fact]
    public void ClosingAnAlreadyMissingMetricSourceIsHarmless()
    {
        using var bed = TestBed.Create();
        bed.Store.Add(SourceOver(@"C:\a.csv"));
        var vm = bed.Vm.MetricSources[0];

        bed.Store.Remove(@"C:\a.csv");          // closed from elsewhere first
        var exception = Record.Exception(() => bed.Vm.CloseMetricSourceCommand.Execute(vm));

        Assert.Null(exception);
    }

    /// <summary>
    /// Part B, point 5: PdhCsvMetricReader used to hand out "#4FC3F7" unconditionally, so two
    /// perflogs open together would show the same colour dot on both cards. The colour now
    /// comes from MainViewModel.TryLoadAsMetricSource, which knows how many metric sources are
    /// already open — the same pattern LogService.SourceColorHexes uses for log sources.
    /// </summary>
    [Fact]
    public void TheCardShowsTheCounterCountAndAPlaceholderBeforeAnyRowCarriesATimestamp()
    {
        var empty = new MetricSourceViewModel(new MetricSource(@"C:\empty.csv", "empty.csv", "#4FC3F7"));

        Assert.Equal(0, empty.CounterCount);
        Assert.Equal("no data", empty.TimeSpanText);
    }

    [Fact]
    public void TheCardCountsEveryCounterAndReportsATimeSpanOnceThereIsData()
    {
        var source = SourceOver(@"C:\a.csv");
        source.Add(new MetricSeries("Mem", "", MetricUnit.Bytes, 1));   // second counter

        var vm = new MetricSourceViewModel(source);

        Assert.Equal(2, vm.CounterCount);
        Assert.NotEqual("no data", vm.TimeSpanText);
    }

    [Fact]
    public void TwoMetricSourcesOpenedTogetherGetDifferentColours()
    {
        using var bed = TestBed.Create();
        string second = WritePdhCsv();

        Assert.True(bed.Vm.TryLoadAsMetricSource(bed.MetricPath));
        Assert.True(bed.Vm.TryLoadAsMetricSource(second));

        Assert.Equal(2, bed.Vm.MetricSources.Count);
        Assert.NotEqual(bed.Vm.MetricSources[0].ColorHex, bed.Vm.MetricSources[1].ColorHex);
    }

    /// <summary>
    /// Re-review finding: keying the colour off _metricStore.Sources.Count goes back down when
    /// a source closes, so A (slot 0), B (slot 1), close A, then open C hands C slot 1 again —
    /// the same colour B is still showing. LogService avoids exactly this with a monotonic
    /// _nextColorIndex that a closed source never gives back; TryLoadAsMetricSource now does
    /// the same with its own counter. Deliberately opens A and B, closes A, then opens C — a
    /// count-based fix would still pass "two sources opened together get different colours"
    /// above, since that test never closes anything in between.
    /// </summary>
    [Fact]
    public void AColourFreedByClosingASourceIsNotHandedToTheNextOneWhileAnotherStillUsesIt()
    {
        using var bed = TestBed.Create();
        string pathB = WritePdhCsv();
        string pathC = WritePdhCsv();

        Assert.True(bed.Vm.TryLoadAsMetricSource(bed.MetricPath));   // A — slot 0
        Assert.True(bed.Vm.TryLoadAsMetricSource(pathB));            // B — slot 1

        string colourB = bed.Vm.MetricSources.Single(v => v.FilePath == pathB).ColorHex;

        var cardA = bed.Vm.MetricSources.Single(v => v.FilePath == bed.MetricPath);
        bed.Vm.CloseMetricSourceCommand.Execute(cardA);               // A's slot 0 goes back into circulation

        Assert.True(bed.Vm.TryLoadAsMetricSource(pathC));             // C — must not reclaim B's colour

        string colourC = bed.Vm.MetricSources.Single(v => v.FilePath == pathC).ColorHex;

        Assert.NotEqual(colourB, colourC);
    }
}
