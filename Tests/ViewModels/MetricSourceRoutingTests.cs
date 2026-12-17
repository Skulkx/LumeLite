using LumeLite.Core.Metrics;
using Xunit;

namespace LumeLite.Tests.ViewModels;

/// <summary>
/// The span the timeline draws has to be the union of both stores. Without it a recording
/// with no log file open would leave the timeline empty and unzoomable.
/// </summary>
public class MetricSourceRoutingTests
{
    private static MetricSource SourceOver(string path, DateTime fromUtc, DateTime toUtc)
    {
        var src = new MetricSource(path, System.IO.Path.GetFileName(path), "#4FC3F7");
        var s = new MetricSeries("CPU", "", MetricUnit.Percent, 2);
        s.Append(fromUtc.Ticks, 1f);
        s.Append(toUtc.Ticks,   2f);
        src.Add(s);
        return src;
    }

    [Fact]
    public void WithoutAnySourceTheSpanIsEmpty()
    {
        using var bed = TestBed.Create();

        Assert.Equal(0, bed.Vm.DataStartUtcTicks);
        Assert.Equal(0, bed.Vm.DataEndUtcTicks);
    }

    [Fact]
    public void AMetricSourceAloneDefinesTheSpan()
    {
        using var bed = TestBed.Create();
        var from = new DateTime(2026, 8, 3, 10, 0, 0, DateTimeKind.Utc);
        var to   = new DateTime(2026, 8, 3, 11, 0, 0, DateTimeKind.Utc);

        bed.Store.Add(SourceOver(@"C:\a.csv", from, to));

        Assert.Equal(from.Ticks, bed.Vm.DataStartUtcTicks);
        Assert.Equal(to.Ticks,   bed.Vm.DataEndUtcTicks);
    }

    [Fact]
    public void TwoMetricSourcesWidenTheSpanToTheirUnion()
    {
        using var bed = TestBed.Create();
        bed.Store.Add(SourceOver(@"C:\a.csv", new DateTime(2026, 8, 3, 10, 0, 0, DateTimeKind.Utc),
                                              new DateTime(2026, 8, 3, 11, 0, 0, DateTimeKind.Utc)));
        bed.Store.Add(SourceOver(@"C:\b.csv", new DateTime(2026, 8, 3,  9, 0, 0, DateTimeKind.Utc),
                                              new DateTime(2026, 8, 3, 10, 30, 0, DateTimeKind.Utc)));

        Assert.Equal(new DateTime(2026, 8, 3,  9, 0, 0, DateTimeKind.Utc).Ticks, bed.Vm.DataStartUtcTicks);
        Assert.Equal(new DateTime(2026, 8, 3, 11, 0, 0, DateTimeKind.Utc).Ticks, bed.Vm.DataEndUtcTicks);
    }

    [Fact]
    public void ClosingEveryMetricSourceEmptiesTheSpanAgain()
    {
        using var bed = TestBed.Create();
        bed.Store.Add(SourceOver(@"C:\a.csv", new DateTime(2026, 8, 3, 10, 0, 0, DateTimeKind.Utc),
                                              new DateTime(2026, 8, 3, 11, 0, 0, DateTimeKind.Utc)));

        bed.Store.Clear();

        Assert.Equal(0, bed.Vm.DataStartUtcTicks);
        Assert.Equal(0, bed.Vm.DataEndUtcTicks);
    }

    [Fact]
    public void AMetricFileIsRoutedToTheMetricStoreAndNotToTheLogStore()
    {
        using var bed = TestBed.Create();

        Assert.True(bed.Vm.TryLoadAsMetricSource(bed.MetricPath));

        Assert.Single(bed.Store.Sources);
        Assert.Equal(0, bed.Vm.TotalEntryCount);
    }

    [Fact]
    public void APlainLogFileIsNotClaimedByAnyMetricReader()
    {
        using var bed = TestBed.Create(logContent: "2026-08-03 10:00:00 INFO hello\n");

        Assert.False(bed.Vm.TryLoadAsMetricSource(bed.LogPath!));
        Assert.Empty(bed.Store.Sources);
    }

    /// <summary>
    /// A1: the log path already refuses re-opening a path it already holds
    /// (LogService.LoadFileAsync, `if (_sources.ContainsKey(filePath)) return 0;`); the metric
    /// path used to call MetricStore.Add unconditionally, doubling the chip, the memory, and
    /// leaving MetricStore.Remove — keyed on path — only able to drop the first of the two.
    /// </summary>
    [Fact]
    public void ReopeningTheSameMetricSourcePathIsRefused()
    {
        using var bed = TestBed.Create();

        Assert.True(bed.Vm.TryLoadAsMetricSource(bed.MetricPath));
        Assert.True(bed.Vm.TryLoadAsMetricSource(bed.MetricPath));

        Assert.Single(bed.Store.Sources);
    }

    [Fact]
    public void ReopeningTheSameMetricSourceStillClaimsTheFileRatherThanFallingThroughToTheLogPath()
    {
        using var bed = TestBed.Create();
        bed.Vm.TryLoadAsMetricSource(bed.MetricPath);

        bool claimed = bed.Vm.TryLoadAsMetricSource(bed.MetricPath);

        Assert.True(claimed);
        Assert.Equal(0, bed.Vm.TotalEntryCount);   // never fell through and got parsed as text
    }
}
