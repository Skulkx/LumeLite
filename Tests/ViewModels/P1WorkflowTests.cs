using LumeLite.Core.Models;
using LumeLite.Core.Services;
using LumeLite.Core.Storage;
using LumeLite.WPF.ViewModels;
using Xunit;

namespace LumeLite.Tests.ViewModels;

public sealed class P1WorkflowTests : IDisposable
{
    private readonly List<string> _extra = new();

    public void Dispose()
    {
        foreach (string path in _extra)
        {
            try { File.Delete(path); } catch (IOException) { }
        }
    }

    private const string FiveLines =
        "2026-12-16 10:00:00 INFO boot\n" +
        "2026-12-16 10:00:01 WARN warn\n" +
        "2026-12-16 10:00:02 ERROR boom1\n" +
        "2026-12-16 10:00:03 ERROR boom2\n" +
        "2026-12-16 10:00:04 INFO done\n";

    [Fact]
    public async Task PreviousAndNextError_JumpWithinTheFilteredRows()
    {
        using var bed = TestBed.Create(FiveLines);
        await bed.LogService.LoadFileAsync(bed.LogPath!);
        await bed.Vm.RunFilterAsync();

        var vm = bed.Vm;
        vm.SelectedEntry = vm.FilteredEntries[0];

        vm.NextErrorCommand.Execute(null);
        Assert.Equal("boom1", vm.SelectedEntry?.Message);

        vm.NextErrorCommand.Execute(null);
        Assert.Equal("boom2", vm.SelectedEntry?.Message);

        // No later error in the filtered set: selection stays put.
        vm.NextErrorCommand.Execute(null);
        Assert.Equal("boom2", vm.SelectedEntry?.Message);

        vm.PreviousErrorCommand.Execute(null);
        Assert.Equal("boom1", vm.SelectedEntry?.Message);

        // Filtering out errors leaves no error to jump to.
        vm.ShowErrors = false;
        vm.ShowCritical = false;
        await vm.RunFilterAsync();
        vm.SelectedEntry = vm.FilteredEntries[0];
        vm.NextErrorCommand.Execute(null);
        Assert.Equal("boot", vm.SelectedEntry?.Message);
    }

    [Fact]
    public async Task SelectionBulkCommands_AndFilterResetKeepStateConsistent()
    {
        using var bed = TestBed.Create(FiveLines);
        await bed.LogService.LoadFileAsync(bed.LogPath!);
        await bed.Vm.RunFilterAsync();

        var vm = bed.Vm;
        var first = vm.FilteredEntries[2];
        var second = vm.FilteredEntries[3];

        vm.SetSelectedEntries([first, second]);
        Assert.Equal(2, vm.SelectedEntryCount);
        Assert.True(vm.HasSelectedEntries);
        Assert.Contains("selected", vm.ExportButtonContent);
        Assert.Contains("selected", vm.ExportCsvMenuHeader);

        vm.ToggleBookmarkSelectionCommand.Execute(null);
        Assert.True(bed.BookmarkService.IsBookmarked(first.Id));
        Assert.True(bed.BookmarkService.IsBookmarked(second.Id));

        vm.ToggleBookmarkSelectionCommand.Execute(null);
        Assert.False(bed.BookmarkService.IsBookmarked(first.Id));
        Assert.False(bed.BookmarkService.IsBookmarked(second.Id));

        bool cleared = false;
        vm.ClearListSelectionRequested += () => cleared = true;
        vm.ClearSelectionCommand.Execute(null);
        Assert.True(cleared);
        Assert.Equal(0, vm.SelectedEntryCount);
        Assert.Equal("💾 Export ▾", vm.ExportButtonContent);

        vm.SetSelectedEntries([first]);
        vm.FilterText = "boom1";
        await vm.RunFilterAsync();
        Assert.Equal(0, vm.SelectedEntryCount);
    }

    [Fact]
    public async Task ExportToFile_WithSelection_WritesOnlySelectedRowsAndMetadata()
    {
        using var bed = TestBed.Create(FiveLines);
        await bed.LogService.LoadFileAsync(bed.LogPath!);
        var vm = bed.Vm;
        var source = new FileSourceViewModel(new LogSource
        {
            FilePath = bed.LogPath!,
            DisplayName = "test.log",
            ColorHex = "#FF64B5F6",
            ParserName = "Universal Text",
            EntryCount = 5,
        });
        vm.Sources.Add(source);

        vm.FilterText = "boom";
        await vm.RunFilterAsync();
        vm.ShowDebug = false;
        vm.FocusSourceCommand.Execute(source);
        vm.ApplyTimelineSelection(new DateTime(2026, 12, 16, 10, 0, 0),
                                  new DateTime(2026, 12, 16, 10, 0, 4));

        ExportMetadata metadata = vm.BuildExportMetadata(isSelection: true, exportedCount: 1);
        Assert.Equal("boom", metadata.FilterText);
        Assert.Equal("Severity: Custom", metadata.Severity);
        Assert.Contains("time:", metadata.TimeRange);
        Assert.Equal("test.log", metadata.FocusedSource);
        Assert.Equal(["test.log"], metadata.Sources);
        Assert.Equal(1, metadata.ExportedCount);
        Assert.Equal(2, metadata.ShownCount);
        Assert.Equal(5, metadata.TotalCount);
        Assert.True(metadata.IsSelection);

        vm.SetSelectedEntries([vm.FilteredEntries[1]]);
        string path = Path.Combine(Path.GetTempPath(), $"mlv2-p1-export-{Guid.NewGuid():N}.csv");
        _extra.Add(path);
        await vm.ExportToFileAsync(path, ExportFormat.Csv, selectionOnly: true);

        string text = await File.ReadAllTextAsync(path);
        Assert.Contains("# Filter: boom", text);
        Assert.Contains("# Sources: test.log", text);
        Assert.Contains("1 selected of 2 shown, 5 total", text);
        Assert.Contains("boom2", text);
        Assert.DoesNotContain("boom1", text);
    }

    [Fact]
    public async Task AnalysisFindings_AreGroupedBySourceAndFilteredBySeverity()
    {
        using var bed = TestBed.Create(FiveLines);
        await bed.LogService.LoadFileAsync(bed.LogPath!);
        string secondPath = Path.Combine(Path.GetTempPath(), $"mlv2-p1-source-{Guid.NewGuid():N}.log");
        _extra.Add(secondPath);
        await File.WriteAllTextAsync(secondPath,
            "2026-12-16 10:00:05 WARN other-source-warning\n");
        await bed.LogService.LoadFileAsync(secondPath);

        string firstSource = Path.GetFileName(bed.LogPath!);
        string secondSource = Path.GetFileName(secondPath);
        var entries = Enumerable.Range(0, bed.LogService.Store.TotalCount)
            .Select(i => bed.LogService.Store.MaterializeAt(i))
            .ToList();
        LogEntry firstEntry = entries.First(e => e.SourceFileName == firstSource);
        LogEntry secondEntry = entries.First(e => e.SourceFileName == secondSource);

        var vm = bed.Vm;
        vm.ApplyAnalysisResults(
        [
            new AnalysisResult
            {
                AnalyzerName = "Test", Title = "critical A", Description = "desc",
                Severity = LogLevel.Critical, RelatedEntryIds = [firstEntry.Id],
            },
            new AnalysisResult
            {
                AnalyzerName = "Test", Title = "error A", Description = "desc",
                Severity = LogLevel.Error, RelatedEntryIds = [firstEntry.Id],
            },
            new AnalysisResult
            {
                AnalyzerName = "Test", Title = "warning B", Description = "desc",
                Severity = LogLevel.Warning, RelatedEntryIds = [secondEntry.Id],
            },
            new AnalysisResult
            {
                AnalyzerName = "Test", Title = "info general", Description = "desc",
                Severity = LogLevel.Info,
            },
        ]);

        Assert.Equal(4, vm.AnalysisResults.Count);
        Assert.Equal(3, vm.AnalysisGroups.Count);
        Assert.True(vm.HasVisibleAnalysisFindings);

        var firstGroup = Assert.Single(vm.AnalysisGroups,
            g => g.Findings.Any(f => f.Title == "critical A"));
        Assert.Equal(firstSource, firstGroup.SourceName);
        Assert.Equal(2, firstGroup.Findings.Count);
        Assert.All(firstGroup.Findings, f => Assert.NotEqual("—", f.TimestampText));
        Assert.Contains(vm.AnalysisGroups, g => g.SourceName == "General");

        vm.SetAnalysisSeverityFilterCommand.Execute("critical");
        var criticalGroup = Assert.Single(vm.AnalysisGroups);
        Assert.Equal(2, criticalGroup.Findings.Count);
        Assert.All(criticalGroup.Findings, f => Assert.True(f.Severity.IsAtLeastError()));

        vm.SetAnalysisSeverityFilterCommand.Execute("warning");
        var warningGroup = Assert.Single(vm.AnalysisGroups);
        Assert.Equal(secondSource, warningGroup.SourceName);
        Assert.Equal("warning B", Assert.Single(warningGroup.Findings).Title);

        vm.SetAnalysisSeverityFilterCommand.Execute("all");
        Assert.Equal(3, vm.AnalysisGroups.Count);
    }

    [Fact]
    public void DetailHeaderBookmarkState_TracksSelectionAndToggle()
    {
        using var bed = TestBed.Create();
        var vm = bed.Vm;
        var entry = new LogEntry
        {
            Id = RowRef.Pack(0, 0), Message = "boom", RawLine = "line",
            SourceFile = @"C:\logs\a.log", LineNumber = 1,
        };

        vm.SelectedEntry = entry;
        Assert.False(vm.IsSelectedEntryBookmarked);

        vm.ToggleBookmarkCommand.Execute(entry);
        Assert.True(vm.IsSelectedEntryBookmarked);

        vm.ToggleBookmarkCommand.Execute(entry);
        Assert.False(vm.IsSelectedEntryBookmarked);
    }
}
