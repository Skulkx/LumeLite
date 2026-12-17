using LumeLite.Core.Metrics;
using LumeLite.Plugins.PerfCounterRecorder;
using Xunit;

namespace LumeLite.Tests.ViewModels;

public class RecordingTests
{
    [Fact]
    public void RecordingStartsOff()
    {
        using var bed = TestBed.Create();
        Assert.False(bed.Plugin.IsRecording);
        Assert.False(bed.ToolbarItem.IsChecked);
    }

    [Fact]
    public void TheSwitchStartsARecordingAndAddsALiveSource()
    {
        using var bed = TestBed.Create();

        bed.ToolbarItem.Command.Execute(null);

        Assert.True(bed.Plugin.IsRecording);
        Assert.True(bed.ToolbarItem.IsChecked);
        Assert.Single(bed.Store.Sources);
        Assert.True(bed.Store.Sources[0].IsLive);
    }

    [Fact]
    public void TheSwitchStopsAgainAndKeepsTheRecording()
    {
        using var bed = TestBed.Create();
        bed.ToolbarItem.Command.Execute(null);

        bed.ToolbarItem.Command.Execute(null);

        Assert.False(bed.Plugin.IsRecording);
        Assert.False(bed.ToolbarItem.IsChecked);
        Assert.Single(bed.Store.Sources);
    }

    [Fact]
    public void RecordingWorksWithNoLogFileOpen()
    {
        // The whole point of a separate switch: metrics without a log, a log tail without metrics.
        using var bed = TestBed.Create();

        bed.ToolbarItem.Command.Execute(null);

        Assert.Empty(bed.Vm.Sources);
        Assert.Single(bed.Vm.MetricSources);
    }

    [Fact]
    public void TheRecordingSourceGetsACardAndACounterOfItsOwn()
    {
        using var bed = TestBed.Create();

        bed.ToolbarItem.Command.Execute(null);

        Assert.Single(bed.Vm.MetricSources);
        Assert.False(string.IsNullOrWhiteSpace(bed.Vm.MetricSources[0].DisplayName));
    }

    [Fact]
    public void AViewPinnedToTheRightEdgeFollowsTheData()
    {
        // Same rule as the log tail: sitting at the right edge means "keep following".
        using var bed = TestBed.Create();
        bed.ToolbarItem.Command.Execute(null);
        bed.Sampler.Tick(new DateTime(2026, 8, 6, 10, 0, 0, DateTimeKind.Utc).Ticks);
        bed.Vm.OnSampled();

        long firstEnd = bed.Vm.DataEndUtcTicks;

        bed.Sampler.Tick(new DateTime(2026, 8, 6, 10, 0, 5, DateTimeKind.Utc).Ticks);
        bed.Vm.OnSampled();

        Assert.True(bed.Vm.DataEndUtcTicks > firstEnd);
        Assert.Equal(bed.Vm.DataEndUtcTicks, bed.Vm.ViewEndUtcTicks);
    }

    [Fact]
    public void AViewScrolledLeftStaysWhereTheUserPutIt()
    {
        using var bed = TestBed.Create();
        bed.ToolbarItem.Command.Execute(null);
        var start = new DateTime(2026, 8, 6, 10, 0, 0, DateTimeKind.Utc);
        bed.Sampler.Tick(start.Ticks);
        bed.Sampler.Tick(start.AddSeconds(60).Ticks);
        bed.Vm.OnSampled();

        // Pin an explicit window that does not touch the right edge.
        bed.Vm.SetViewWindow(start.Ticks, start.AddSeconds(30).Ticks);
        long pinnedEnd = bed.Vm.ViewEndUtcTicks;

        bed.Sampler.Tick(start.AddSeconds(120).Ticks);
        bed.Vm.OnSampled();

        Assert.Equal(pinnedEnd, bed.Vm.ViewEndUtcTicks);
    }

    [Fact]
    public void AnExplicitViewPinnedToTheRightEdgeFollowsTheDataToo()
    {
        // AViewPinnedToTheRightEdgeFollowsTheData above never calls SetViewWindow, so
        // HasExplicitView stays false throughout it and the wasFollowing/HasExplicitView block
        // in OnSampled never runs — that test passes even with the block deleted. This one pins
        // an explicit window whose end sits exactly at the current right edge (the same
        // situation the implicit case is meant to stand in for) and checks that a further tick
        // carries the end forward while keeping the window's width unchanged.
        using var bed = TestBed.Create();
        bed.ToolbarItem.Command.Execute(null);
        var start = new DateTime(2026, 8, 6, 10, 0, 0, DateTimeKind.Utc);
        bed.Sampler.Tick(start.Ticks);
        bed.Sampler.Tick(start.AddSeconds(30).Ticks);
        bed.Vm.OnSampled();

        // Explicit window flush with the data's right edge.
        bed.Vm.SetViewWindow(start.Ticks, start.AddSeconds(30).Ticks);
        long width = bed.Vm.ViewEndUtcTicks - bed.Vm.ViewStartUtcTicks;

        bed.Sampler.Tick(start.AddSeconds(40).Ticks);
        bed.Vm.OnSampled();

        Assert.Equal(bed.Vm.DataEndUtcTicks, bed.Vm.ViewEndUtcTicks);
        Assert.Equal(width, bed.Vm.ViewEndUtcTicks - bed.Vm.ViewStartUtcTicks);
    }

    /// <summary>Reports every counter unavailable, the way a session without the required group
    /// membership would — nothing ever opens.</summary>
    private sealed class AllCountersUnavailableSource : ICounterSource
    {
        public IReadOnlyList<CounterSample> ReadAll() => Array.Empty<CounterSample>();
        public IReadOnlyList<string> Unavailable => ["a", "b"];
        public int CounterCount => 2;
    }

    /// <summary>Opens some counters but not all — the "N of M" case.</summary>
    private sealed class SomeCountersUnavailableSource : ICounterSource
    {
        public IReadOnlyList<CounterSample> ReadAll()
            => [new CounterSample("% Processor Time", "_Total", MetricUnit.Percent, 10f, false)];
        public IReadOnlyList<string> Unavailable => ["a", "b"];
        public int CounterCount => 8;
    }

    [Fact]
    public void WhenNoCounterCouldBeOpenedTheRecordingDoesNotStart()
    {
        using var bed = TestBed.Create(counterSource: new AllCountersUnavailableSource());

        bed.ToolbarItem.Command.Execute(null);

        Assert.False(bed.Plugin.IsRecording);
        Assert.Empty(bed.Store.Sources);
        Assert.Contains("Performance Log Users", bed.Vm.StatusText);
    }

    /// <summary>Six plain counters so chips beyond the three preselected exist to click.</summary>
    private sealed class SixCountersSource : ICounterSource
    {
        public IReadOnlyList<CounterSample> ReadAll()
            => Enumerable.Range(1, 6)
                         .Select(i => new CounterSample($"Counter {i}", "", MetricUnit.Count, i, false))
                         .ToList();
        public IReadOnlyList<string> Unavailable => Array.Empty<string>();
        public int CounterCount => 6;
    }

    [Fact]
    public void ClickingCounterChipsWhileRecordingKeepsTheirIndicatorColours()
    {
        // Regression: during recording the colour used to be assigned from the selection, so
        // the first chip beside the three preselected ones always claimed palette slot 3 (red)
        // and every counter toggled on its own turned red.
        using var bed = TestBed.Create(counterSource: new SixCountersSource());
        bed.ToolbarItem.Command.Execute(null);
        bed.Sampler.Tick(new DateTime(2026, 8, 6, 10, 0, 0, DateTimeKind.Utc).Ticks);

        var chips = bed.Vm.MetricSeriesList;
        Assert.Equal(6, chips.Count);
        var coloursBefore = chips.Select(c => c.ColorHex).ToList();
        Assert.Equal(coloursBefore.Count, coloursBefore.Distinct().Count());
        Assert.True(chips[0].IsSelected && chips[1].IsSelected && chips[2].IsSelected);
        Assert.False(chips[3].IsSelected);

        for (int i = 3; i < chips.Count; i++)
        {
            chips[i].IsSelected = true;
            Assert.Equal(coloursBefore[i], chips[i].ColorHex);

            chips[i].IsSelected = false;
            Assert.Equal(coloursBefore[i], chips[i].ColorHex);
        }
    }

    [Fact]
    public void WhenSomeCountersAreMissingTheSourceSaysSo()
    {
        using var bed = TestBed.Create(counterSource: new SomeCountersUnavailableSource());

        bed.ToolbarItem.Command.Execute(null);

        Assert.True(bed.Plugin.IsRecording);
        Assert.Equal("2 of 8 counters unavailable", bed.Store.Sources[0].Note);
    }
}
