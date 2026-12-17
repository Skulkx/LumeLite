using LumeLite.Core.Models;
using LumeLite.WPF.ViewModels;
using Xunit;

namespace LumeLite.Tests.ViewModels;

/// <summary>
/// The start screen and the analysis panel distinguish "no file open" from "no findings".
/// Both flags are computed from the public collections, so they must follow direct changes
/// to those collections and raise change notifications for the bindings.
/// </summary>
public class WorkspaceStateTests
{
    private static FileSourceViewModel NewSource(string name) => new(new LogSource
    {
        FilePath    = $@"C:\logs\{name}",
        DisplayName = name,
        ColorHex    = "#4FC3F7",
        ParserName  = "Test",
    });

    [Fact]
    public void EmptyWorkspaceFollowsTheLogSourceCollection()
    {
        using var bed = TestBed.Create();

        Assert.True(bed.Vm.IsEmptyWorkspace);
        Assert.False(bed.Vm.HasLogSources);

        // While a load is running, progress owns the screen instead of the start screen.
        bed.Vm.IsLoading = true;
        Assert.False(bed.Vm.IsEmptyWorkspace);
        bed.Vm.IsLoading = false;
        Assert.True(bed.Vm.IsEmptyWorkspace);

        var changes = new List<string?>();
        bed.Vm.PropertyChanged += (_, e) => changes.Add(e.PropertyName);

        bed.Vm.Sources.Add(NewSource("a.log"));

        Assert.False(bed.Vm.IsEmptyWorkspace);
        Assert.True(bed.Vm.HasLogSources);
        Assert.Contains(nameof(MainViewModel.IsEmptyWorkspace), changes);
        Assert.Contains(nameof(MainViewModel.HasLogSources), changes);

        bed.Vm.Sources.Clear();

        Assert.True(bed.Vm.IsEmptyWorkspace);
        Assert.False(bed.Vm.HasLogSources);
    }

    [Fact]
    public void ClosingTheSearchBarClearsTheQuery()
    {
        using var bed = TestBed.Create();

        bed.Vm.IsSearchBarVisible = true;
        bed.Vm.SearchText = "needle";
        bed.Vm.IsSearchBarVisible = false;

        Assert.False(bed.Vm.IsSearchBarVisible);
        Assert.Equal(string.Empty, bed.Vm.SearchText);
    }

    [Fact]
    public void SeverityPresetsAndClearAllUpdateTheActiveFilterState()
    {
        using var bed = TestBed.Create();

        Assert.Equal("Severity: All", bed.Vm.SeveritySummary);
        Assert.False(bed.Vm.HasNonDefaultSeverity);

        bed.Vm.SetSeverityPresetCommand.Execute("errors");

        Assert.Equal("Severity: Errors+", bed.Vm.SeveritySummary);
        Assert.True(bed.Vm.ShowErrors);
        Assert.True(bed.Vm.ShowCritical);
        Assert.False(bed.Vm.ShowWarnings);
        Assert.False(bed.Vm.ShowInfo);
        Assert.False(bed.Vm.ShowTrace);
        Assert.False(bed.Vm.ShowUnknown);
        Assert.True(bed.Vm.HasActiveFilters);

        bed.Vm.ClearAllFiltersCommand.Execute(null);

        Assert.Equal("Severity: All", bed.Vm.SeveritySummary);
        Assert.False(bed.Vm.HasActiveFilters);
    }
}
