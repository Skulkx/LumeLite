using LumeLite.Core.Models;
using Xunit;

namespace LumeLite.Tests.ViewModels;

/// <summary>
/// The row context menu's view-model side. Clipboard commands are deliberately not tested
/// here: the Windows clipboard needs an STA thread and a desktop session, neither of which a
/// headless test host provides.
/// </summary>
public class RowActionTests
{
    private static LogEntry Entry(int second = 0, string category = "CcmExec")
        => new()
        {
            Id         = 1,
            Timestamp  = new DateTime(2026, 8, 10, 10, 0, second, DateTimeKind.Local),
            Level      = LogLevel.Error,
            Message    = "boom",
            RawLine    = "2026-08-10 10:00:00 ERROR boom",
            Category   = category,
            SourceFile = @"C:\logs\a.log",
            LineNumber = 7,
        };

    [Fact]
    public void CategoryCommandsSetTheFilter()
    {
        using var bed = TestBed.Create();
        var entry = Entry();

        bed.Vm.FilterByCategoryCommand.Execute(entry);
        Assert.Equal("CcmExec", bed.Vm.FilterText);

        bed.Vm.ExcludeCategoryCommand.Execute(entry);
        Assert.Equal("!CcmExec", bed.Vm.FilterText);
    }

    [Fact]
    public void FocusTimeAroundEntryAddsOneMinuteRange()
    {
        using var bed = TestBed.Create();
        var entry = Entry();

        bed.Vm.FocusTimeAroundEntryCommand.Execute(entry);

        Assert.True(bed.Vm.HasTimeRangeFilter);
        var range = Assert.Single(bed.Vm.ActiveTimeRanges);
        Assert.Equal(TimeSpan.FromMinutes(1).Ticks,
                     range.EndUtcTicks - range.StartUtcTicks);
    }

    [Fact]
    public void ShowDetailsSelectsTheEntryAndPinsThePanel()
    {
        using var bed = TestBed.Create();
        var entry = Entry();

        bed.Vm.ShowDetailsCommand.Execute(entry);

        Assert.Same(entry, bed.Vm.SelectedEntry);
        Assert.True(bed.Vm.PanelLayout.Detail.IsOpen);
    }

    [Fact]
    public void ToggleBookmarkRoundTrips()
    {
        using var bed = TestBed.Create();
        var entry = Entry();

        bed.Vm.ToggleBookmarkCommand.Execute(entry);
        Assert.True(bed.BookmarkService.IsBookmarked(entry.Id));

        bed.Vm.ToggleBookmarkCommand.Execute(entry);
        Assert.False(bed.BookmarkService.IsBookmarked(entry.Id));
    }

    [Fact]
    public async Task NeighborsCoverThirtySecondsAroundTheSelection()
    {
        using var bed = TestBed.Create(
            "2026-08-10 10:00:00.000 INFO first\n" +
            "2026-08-10 10:00:10.000 ERROR boom\n" +
            "2026-08-10 10:01:00.000 INFO later\n");

        await bed.LogService.LoadFileAsync(bed.LogPath!);
        Assert.Equal(3, bed.LogService.Store.TotalCount);

        bed.Vm.SelectedEntry = bed.LogService.Store.MaterializeAt(1);

        Assert.Contains(bed.Vm.NeighborEntries, e => e.Message == "boom");
        Assert.Contains(bed.Vm.NeighborEntries, e => e.Message == "first");
        Assert.DoesNotContain(bed.Vm.NeighborEntries, e => e.Message == "later");
    }
}
