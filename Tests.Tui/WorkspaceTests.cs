using Microsoft.Extensions.DependencyInjection;
using LumeLite.Core.Composition;
using LumeLite.Core.Models;
using LumeLite.Core.Services;
using LumeLite.Core.Storage;
using LumeLite.TUI;
using Xunit;

namespace LumeLite.TuiTests;

public sealed class WorkspaceTests : IDisposable
{
    private readonly WorkspaceFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    private async Task<(string First, string Second)> LoadTwoFilesAsync()
    {
        string first = _fixture.WriteLog("app.log", SampleLogs.Mixed());
        string second = _fixture.WriteLog("api.log", SampleLogs.SecondFile());
        await _fixture.Workspace.LoadFilesAsync([first, second]);
        await _fixture.Workspace.WaitForIdleAsync();
        return (first, second);
    }

    [Fact]
    public async Task LoadFiles_ProducesSourcesRowsTimelineAndStatistics()
    {
        var (_, _) = await LoadTwoFilesAsync();
        var ws = _fixture.Workspace;

        Assert.Equal(2, ws.Sources.Count);
        Assert.Equal(9, ws.TotalCount);
        Assert.Equal(9, ws.FilteredCount);
        Assert.All(ws.Sources, s => Assert.True(s.IsVisible));
        Assert.Equal(9, ws.Statistics?.TotalEntries);
        Assert.False(ws.IsStatsComputing);
        Assert.NotEmpty(ws.TimelineBuckets);
        Assert.True(ws.FollowTail);
        Assert.Equal(8, ws.SelectedPosition);
        Assert.Equal("Unhandled exception", ws.SelectedEntry?.Message);
        Assert.Contains("app.log", ws.Sources[0].DisplayName);
        Assert.Equal("api.log", ws.Sources[1].DisplayName);
    }

    [Fact]
    public async Task Navigation_PausesFollowAndRestoresItAtEnd()
    {
        await LoadTwoFilesAsync();
        var ws = _fixture.Workspace;
        ws.SetLogViewportRows(3);

        ws.MoveSelection(-2);
        Assert.Equal(6, ws.SelectedPosition);
        Assert.False(ws.FollowTail);

        ws.GoToStart();
        Assert.Equal(0, ws.SelectedPosition);
        Assert.False(ws.FollowTail);

        ws.MoveSelection(5);
        Assert.Equal(5, ws.SelectedPosition);
        Assert.Equal(3, ws.ScrollTop);

        ws.MoveSelection(100);
        Assert.Equal(8, ws.SelectedPosition);
        Assert.False(ws.FollowTail);

        ws.GoToEnd();
        Assert.Equal(8, ws.SelectedPosition);
        Assert.True(ws.FollowTail);
    }

    [Fact]
    public async Task SourceVisibility_SoloAndRestore_AffectFilteredRows()
    {
        var (first, _) = await LoadTwoFilesAsync();
        var ws = _fixture.Workspace;

        await ws.ToggleSourceVisibilityAsync(first);
        await ws.WaitForIdleAsync();
        Assert.Equal(3, ws.FilteredCount);
        Assert.False(ws.Sources[0].IsVisible);

        await ws.ToggleSourceVisibilityAsync(first);
        await ws.WaitForIdleAsync();
        Assert.Equal(9, ws.FilteredCount);

        string second = ws.Sources[1].FilePath;
        await ws.ShowOnlySourceAsync(second);
        await ws.WaitForIdleAsync();
        Assert.Equal(3, ws.FilteredCount);
        Assert.False(ws.Sources[0].IsVisible);
        Assert.True(ws.Sources[1].IsVisible);
        Assert.Equal("api.log", ws.Sources[1].DisplayName);

        await ws.ShowOnlySourceAsync(second);
        await ws.WaitForIdleAsync();
        Assert.Equal(9, ws.FilteredCount);
        Assert.All(ws.Sources, s => Assert.True(s.IsVisible));
    }

    [Fact]
    public async Task FilterText_ExclusionAndLevels_CombineInOneResult()
    {
        await LoadTwoFilesAsync();
        var ws = _fixture.Workspace;

        await ws.SetFilterTextAsync("timeout");
        await ws.WaitForIdleAsync();
        Assert.Equal(2, ws.FilteredCount);
        Assert.All(Enumerable.Range(0, ws.FilteredCount).Select(ws.EntryAtPosition),
            e => Assert.Contains("Timeout", e!.Message, StringComparison.OrdinalIgnoreCase));

        await ws.SetFilterTextAsync("!timeout");
        await ws.WaitForIdleAsync();
        Assert.Equal(7, ws.FilteredCount);

        await ws.SetFilterTextAsync("");
        await ws.ToggleLevelAsync(LogLevel.Warning);
        await ws.WaitForIdleAsync();
        Assert.Equal(7, ws.FilteredCount);
        Assert.False(ws.IsLevelVisible(LogLevel.Warning));

        await ws.ToggleLevelAsync(LogLevel.Error);
        await ws.WaitForIdleAsync();
        Assert.Equal(4, ws.FilteredCount);
        Assert.False(ws.IsLevelVisible(LogLevel.Error));

        await ws.ClearAllFiltersAsync();
        await ws.WaitForIdleAsync();
        Assert.Equal(9, ws.FilteredCount);
        Assert.Equal(FilterSpec.AllLevels, ws.LevelMask);
        Assert.True(ws.IsLevelVisible(LogLevel.Warning));
    }

    [Fact]
    public async Task Search_FindsWithinFilteredRows_NavigatesAndClears()
    {
        await LoadTwoFilesAsync();
        var ws = _fixture.Workspace;

        await ws.SetSearchAsync("timeout");
        await ws.WaitForIdleAsync();
        Assert.Equal(2, ws.SearchMatchCount);
        Assert.Equal(1, ws.SearchCurrentNumber);
        Assert.Contains("Timeout", ws.SelectedEntry!.Message, StringComparison.OrdinalIgnoreCase);
        Assert.False(ws.FollowTail);

        ws.SearchNext();
        Assert.Equal(2, ws.SearchCurrentNumber);
        Assert.Contains("Timeout", ws.SelectedEntry!.Message, StringComparison.OrdinalIgnoreCase);
        Assert.NotEqual(3, ws.SelectedPosition);

        ws.SearchNext();
        Assert.Equal(1, ws.SearchCurrentNumber);

        ws.SearchPrevious();
        Assert.Equal(2, ws.SearchCurrentNumber);

        await ws.SetFilterTextAsync("Db");
        await ws.WaitForIdleAsync();
        Assert.Equal(2, ws.FilteredCount);
        Assert.Equal(1, ws.SearchMatchCount);
        Assert.Equal("Timeout while connecting", ws.SelectedEntry!.Message);

        ws.ClearSearch();
        await ws.WaitForIdleAsync();
        Assert.Equal("", ws.SearchQuery);
        Assert.Equal(0, ws.SearchMatchCount);
        Assert.Equal(2, ws.FilteredCount);
    }

    [Fact]
    public async Task Timeline_SelectionFiltersByTime_AndEscapeClearsIt()
    {
        await LoadTwoFilesAsync();
        var ws = _fixture.Workspace;
        int total = ws.FilteredCount;

        ws.MoveTimelineCursor(-1, extendSelection: false);
        int cursor = ws.TimelineCursor;
        Assert.True(cursor > 0);
        Assert.False(ws.HasPendingTimeSelection);

        ws.MoveTimelineCursor(-1, extendSelection: true);
        Assert.True(ws.HasPendingTimeSelection);
        Assert.True(ws.PendingTimeRangeStart <= ws.PendingTimeRangeEnd);

        await ws.ApplyTimelineSelectionAsync();
        await ws.WaitForIdleAsync();
        Assert.True(ws.HasActiveTimeRange);
        Assert.InRange(ws.FilteredCount, 1, total - 1);
        Assert.False(ws.HasPendingTimeSelection);

        await ws.CancelTimelineSelectionOrClearFilterAsync();
        await ws.WaitForIdleAsync();
        Assert.False(ws.HasActiveTimeRange);
        Assert.Equal(total, ws.FilteredCount);
    }

    [Fact]
    public async Task Timeline_PendingSelectionCanBeCancelledWithoutChangingFilter()
    {
        await LoadTwoFilesAsync();
        var ws = _fixture.Workspace;

        ws.MoveTimelineCursor(-1, extendSelection: true);
        Assert.True(ws.HasPendingTimeSelection);

        await ws.CancelTimelineSelectionOrClearFilterAsync();
        Assert.False(ws.HasPendingTimeSelection);
        Assert.False(ws.HasActiveTimeRange);
        Assert.Equal(9, ws.FilteredCount);
    }

    [Fact]
    public async Task StatisticsLevelSelection_TogglesTheChosenLevel()
    {
        await LoadTwoFilesAsync();
        var ws = _fixture.Workspace;

        // Index 2 is Warning in the statistics pane order.
        ws.SelectStatLevel(2);
        Assert.Equal(LogLevel.Warning, ws.SelectableLevels[ws.StatLevelSelection]);

        await ws.ToggleSelectedLevelAsync();
        await ws.WaitForIdleAsync();
        Assert.False(ws.IsLevelVisible(LogLevel.Warning));
        Assert.Equal(7, ws.FilteredCount);

        await ws.ToggleSelectedLevelAsync();
        await ws.WaitForIdleAsync();
        Assert.True(ws.IsLevelVisible(LogLevel.Warning));
        Assert.Equal(9, ws.FilteredCount);
    }

    [Fact]
    public async Task StatsLines_ContainSummaryLevelsSourcesAndMessages()
    {
        await LoadTwoFilesAsync();
        var lines = TuiStatsLines.Build(_fixture.Workspace);

        Assert.Equal(5, lines.Count(l => l.Kind == TuiStatLineKind.Summary));
        Assert.Equal(7, lines.Count(l => l.Kind == TuiStatLineKind.Level));
        Assert.Equal(2, lines.Count(l => l.Kind == TuiStatLineKind.Source));
        Assert.Equal(3, lines.Count(l => l.Kind == TuiStatLineKind.Message));
        Assert.Contains(lines, l => l.Kind == TuiStatLineKind.Message && l.Text == "Timeout while connecting");
        Assert.All(lines.Where(l => l.Kind == TuiStatLineKind.Level), l => Assert.True(l.IsActive));
        Assert.Contains(lines, l => l.Kind == TuiStatLineKind.Summary && l.Text == "Gefiltert" && l.Value == "9");
    }

    [Fact]
    public async Task ClosingSource_RemovesItsRowsAndKeepsWorkspaceUsable()
    {
        var (first, _) = await LoadTwoFilesAsync();
        var ws = _fixture.Workspace;

        ws.RemoveSource(first);

        // Before the replacement filter pass finishes, no row may still point at the disposed slice.
        Assert.InRange(ws.FilteredCount, 0, 3);
        for (int i = 0; i < ws.FilteredCount; i++)
        {
            LogEntry? entry = ws.EntryAtPosition(i);
            Assert.NotNull(entry);
            Assert.Equal("api.log", entry!.SourceFileName);
        }
        Assert.True(ws.SelectedEntry is null || ws.SelectedEntry.SourceFileName == "api.log");

        await ws.WaitForIdleAsync();

        Assert.Single(ws.Sources);
        Assert.Equal(3, ws.FilteredCount);
        Assert.Equal(3, ws.TotalCount);
        Assert.DoesNotContain(Enumerable.Range(0, ws.FilteredCount).Select(ws.EntryAtPosition),
            e => e!.SourceFileName == "app.log");

        ws.RemoveSource(ws.Sources[0].FilePath);
        await ws.WaitForIdleAsync();
        Assert.Empty(ws.Sources);
        Assert.Equal(0, ws.FilteredCount);
        Assert.Null(ws.SelectedEntry);
    }

    [Fact]
    public async Task MissingFile_IsReportedWithoutBreakingExistingSources()
    {
        string first = _fixture.WriteLog("app.log", SampleLogs.Mixed());
        await _fixture.Workspace.LoadFilesAsync([first, Path.Combine(Path.GetTempPath(), "does-not-exist-xyz.log")]);
        await _fixture.Workspace.WaitForIdleAsync();

        Assert.Single(_fixture.Workspace.Sources);
        Assert.Equal(6, _fixture.Workspace.FilteredCount);
        Assert.Contains("nicht gefunden", _fixture.Workspace.StatusMessage);
    }

    [Fact]
    public async Task TogglingLive_FlipsSourceState()
    {
        string first = _fixture.WriteLog("app.log", SampleLogs.Mixed());
        await _fixture.Workspace.LoadFilesAsync([first]);
        await _fixture.Workspace.WaitForIdleAsync();
        var ws = _fixture.Workspace;

        Assert.False(ws.Sources[0].IsLive);
        ws.ToggleLive(first);
        Assert.True(ws.Sources[0].IsLive);
        ws.ToggleLive(first);
        Assert.False(ws.Sources[0].IsLive);
    }

    [Fact]
    public async Task LiveTail_AppendsRows_FollowsWhenAtEnd_AndKeepsPausedSelection()
    {
        string first = _fixture.WriteLog("app.log", SampleLogs.Mixed());
        await _fixture.Workspace.LoadFilesAsync([first]);
        await _fixture.Workspace.WaitForIdleAsync();
        var ws = _fixture.Workspace;
        ws.ToggleLive(first);

        _fixture.Append(first, "2026-12-15 10:00:30,000 INFO [Web] - Live one");
        await WaitUntilAsync(() => ws.TotalCount == 7 && ws.FilteredCount == 7 && !ws.IsFiltering, 8_000);
        await ws.WaitForIdleAsync();
        Assert.True(ws.FollowTail);
        Assert.Equal("Live one", ws.SelectedEntry?.Message);

        ws.MoveSelection(-1);
        Assert.False(ws.FollowTail);
        string selectedBeforeAppend = ws.SelectedEntry!.Message;

        _fixture.Append(first, "2026-12-15 10:00:31,000 WARN [Web] - Live two");
        await WaitUntilAsync(() => ws.TotalCount == 8 && ws.FilteredCount == 8 && !ws.IsFiltering, 8_000);
        await ws.WaitForIdleAsync();
        Assert.False(ws.FollowTail);
        Assert.Equal(1, ws.PendingNewCount);
        Assert.Equal(selectedBeforeAppend, ws.SelectedEntry?.Message);

        ws.GoToEnd();
        Assert.True(ws.FollowTail);
        Assert.Equal(0, ws.PendingNewCount);
        Assert.Equal("Live two", ws.SelectedEntry?.Message);
        ws.ToggleLive(first);
    }

    // ── Recent Files und TUI-Sitzung ────────────────────────────────────────────────────

    [Fact]
    public void RememberRecentFile_KeepsNewestFirst_DedupesCaseInsensitively_AndCapsAtFive()
    {
        var ws = _fixture.Workspace;
        string[] files = Enumerable.Range(0, 6)
            .Select(i => _fixture.WriteLog($"file{i}.log", SampleLogs.Mixed()))
            .ToArray();

        foreach (string file in files)
            ws.RememberRecentFile(file);

        Assert.Equal(TuiWorkspace.MaxRecentFiles, ws.RecentFiles.Count);
        Assert.Equal(5, ws.RecentFiles.Count);
        Assert.Equal("file5.log", ws.RecentFiles[0].DisplayName);
        Assert.Equal("file1.log", ws.RecentFiles[^1].DisplayName);
        Assert.DoesNotContain(ws.RecentFiles, r => SamePath(r.FilePath, files[0]));

        // Erneutes Öffnen eines älteren Eintrags rückt ihn nach vorne, statt ihn zu duplizieren.
        ws.RememberRecentFile(files[2]);

        Assert.Equal(5, ws.RecentFiles.Count);
        Assert.Equal("file2.log", ws.RecentFiles[0].DisplayName);
        Assert.Single(ws.RecentFiles, r => SamePath(r.FilePath, files[2]));

        // Die Groß-/Kleinschreibung des Pfads spielt keine Rolle.
        ws.RememberRecentFile(files[2].ToUpperInvariant());
        Assert.Equal(5, ws.RecentFiles.Count);
        Assert.Single(ws.RecentFiles, r => SamePath(r.FilePath, files[2]));
    }

    [Fact]
    public void RememberRecentFile_IgnoresMissingAndEmptyPaths()
    {
        var ws = _fixture.Workspace;

        ws.RememberRecentFile("");
        ws.RememberRecentFile("   ");
        ws.RememberRecentFile(Path.Combine(_fixture.TempDirectory, $"missing-{Guid.NewGuid():N}.log"));

        Assert.Empty(ws.RecentFiles);
    }

    [Fact]
    public void RestoreRecentFiles_DropsMissingAndDuplicatePaths_KeepsOrderAndCapsAtFive()
    {
        var ws = _fixture.Workspace;
        string[] existing = Enumerable.Range(0, 7).Select(i => _fixture.WriteLog($"r{i}.log")).ToArray();
        string missing = Path.Combine(_fixture.TempDirectory, "missing.log");

        ws.RestoreRecentFiles([missing, existing[0], existing[1], existing[0], "", missing,
                               existing[2], existing[3], existing[4], existing[5], existing[6]]);

        Assert.Equal(["r0.log", "r1.log", "r2.log", "r3.log", "r4.log"], ws.RecentFiles.Select(r => r.DisplayName));
        Assert.Equal(existing[1], ws.RecentFiles[1].FilePath);
    }

    [Fact]
    public async Task LoadFilesAsync_RemembersLoadedFiles_NewestFirst()
    {
        string first = _fixture.WriteLog("first.log", SampleLogs.Mixed());
        string second = _fixture.WriteLog("second.log", SampleLogs.SecondFile());

        await _fixture.Workspace.LoadFilesAsync([first, second]);

        Assert.Equal(["second.log", "first.log"], _fixture.Workspace.RecentFiles.Select(r => r.DisplayName));
    }

    [Fact]
    public async Task LoadRecentFileAsync_OpensTheFile_AndMovesItToFront()
    {
        string first = _fixture.WriteLog("first.log", SampleLogs.Mixed());
        string second = _fixture.WriteLog("second.log", SampleLogs.SecondFile());
        var ws = _fixture.Workspace;
        ws.RestoreRecentFiles([first, second]);

        await ws.LoadRecentFileAsync(first);
        await ws.WaitForIdleAsync();

        Assert.Equal(["first.log", "second.log"], ws.RecentFiles.Select(r => r.DisplayName));
        Assert.Single(ws.Sources);
        Assert.Equal(6, ws.TotalCount);
    }

    [Fact]
    public async Task LoadRecentFileAsync_RemovesADeletedPath_AndReportsIt()
    {
        string existing = _fixture.WriteLog("existing.log", SampleLogs.Mixed());
        string deleted = _fixture.WriteLog("deleted.log", SampleLogs.Mixed());
        var ws = _fixture.Workspace;
        ws.RememberRecentFile(deleted);
        ws.RememberRecentFile(existing);
        File.Delete(deleted);

        await ws.LoadRecentFileAsync(deleted);

        Assert.Equal(["existing.log"], ws.RecentFiles.Select(r => r.DisplayName));
        Assert.Contains("nicht gefunden", ws.StatusMessage);
        Assert.Empty(ws.Sources);
        Assert.Null(ws.PendingSource);
    }

    [Fact]
    public void Session_RoundTripsRecentFiles_ThroughTheTuiSessionFile_NeverTheWpfOne()
    {
        string directory = Path.Combine(Path.GetTempPath(), "mlv2-tui-session", Guid.NewGuid().ToString("N"));
        string tuiSession = Path.Combine(directory, "tui-session.json");
        string wpfSession = Path.Combine(directory, "session.json");
        try
        {
            Directory.CreateDirectory(directory);
            string first = Path.Combine(directory, "first.log");
            string second = Path.Combine(directory, "second.log");
            File.WriteAllLines(first, SampleLogs.Mixed());
            File.WriteAllLines(second, SampleLogs.SecondFile());

            using (var opener = new WorkspaceFixture(tuiSession, null))
            {
                opener.Workspace.RememberRecentFile(first);
                opener.Workspace.RememberRecentFile(second);
                Assert.False(File.Exists(tuiSession));
                // Dispose speichert die Sitzung.
            }

            Assert.True(File.Exists(tuiSession), "Die TUI-Sitzungsdatei muss beim Dispose entstehen.");
            Assert.False(File.Exists(wpfSession), "Die TUI darf die WPF-session.json nicht anlegen.");
            Assert.EndsWith(Path.Combine("LumeLite", "tui-session.json"), TuiWorkspace.DefaultSessionFilePath);
            Assert.NotEqual(new SessionService().SessionFilePath, TuiWorkspace.DefaultSessionFilePath);

            using var restorer = new WorkspaceFixture(tuiSession, null);
            Assert.Equal(tuiSession, restorer.Workspace.SessionFilePath);
            Assert.Equal(["second.log", "first.log"], restorer.Workspace.RecentFiles.Select(r => r.DisplayName));
        }
        finally
        {
            try { Directory.Delete(directory, recursive: true); }
            catch (IOException) { }
        }
    }

    [Fact]
    public void Session_RestoreDropsPathsDeletedSinceTheLastSession()
    {
        string directory = Path.Combine(Path.GetTempPath(), "mlv2-tui-session", Guid.NewGuid().ToString("N"));
        string tuiSession = Path.Combine(directory, "tui-session.json");
        try
        {
            Directory.CreateDirectory(directory);
            string kept = Path.Combine(directory, "kept.log");
            string gone = Path.Combine(directory, "gone.log");
            File.WriteAllLines(kept, SampleLogs.Mixed());
            File.WriteAllLines(gone, SampleLogs.Mixed());
            new SessionService(tuiSession).Save(new AppSession { RecentFiles = [gone, kept] });
            File.Delete(gone);

            using var fixture = new WorkspaceFixture(tuiSession, null);

            Assert.Equal("kept.log", Assert.Single(fixture.Workspace.RecentFiles).DisplayName);
        }
        finally
        {
            try { Directory.Delete(directory, recursive: true); }
            catch (IOException) { }
        }
    }

    [Fact]
    public void Constructor_ResolvesFromTheServiceCollection_WithTheDefaultTuiSessionFile()
    {
        var services = new ServiceCollection();
        services.AddLogViewerCore();
        services.AddSingleton<TuiWorkspace>();
        // Bewusst nicht entsorgt: Dispose würde die echte TUI-Sitzungsdatei unter %APPDATA% schreiben.
        ServiceProvider provider = services.BuildServiceProvider();
        TuiWorkspace workspace = provider.GetRequiredService<TuiWorkspace>();

        Assert.Equal(TuiWorkspace.DefaultSessionFilePath, workspace.SessionFilePath);
        Assert.Equal("tui-session.json", Path.GetFileName(workspace.SessionFilePath));
    }

    // ── Beispiellogs ─────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task LoadSampleLogsAsync_LoadsOnlySortedSampleLogAndJsonFiles()
    {
        using var fixture = new WorkspaceFixture(null, null);
        fixture.WriteSampleLog("sample-b-json.json",
            @"{""@t"":""2026-12-15T10:00:00.000Z"",""@l"":""Info"",""@m"":""Json ready""}",
            @"{""@t"":""2026-12-15T10:00:05.000Z"",""@l"":""Error"",""@m"":""Json failed""}");
        fixture.WriteSampleLog("sample-a-universal.log", SampleLogs.Mixed());
        fixture.WriteSampleText("sample-c-notes.txt", "kein Log");
        fixture.WriteSampleLog("other.log", SampleLogs.SecondFile());

        await fixture.Workspace.LoadSampleLogsAsync();
        await fixture.Workspace.WaitForIdleAsync();

        Assert.Equal(fixture.SampleDirectory, fixture.Workspace.SampleLogDirectory);
        Assert.Equal(["sample-a-universal.log", "sample-b-json.json"],
            fixture.Workspace.Sources.Select(s => s.DisplayName));
        Assert.Equal(8, fixture.Workspace.TotalCount);
        Assert.Null(fixture.Workspace.PendingSource);
    }

    [Fact]
    public async Task LoadSampleLogsAsync_WithoutSamples_ReportsInsteadOfThrowing()
    {
        string missingDirectory = Path.Combine(Path.GetTempPath(), $"mlv2-missing-samples-{Guid.NewGuid():N}");
        using var fixture = new WorkspaceFixture(null, missingDirectory);
        var ws = fixture.Workspace;

        await ws.LoadSampleLogsAsync();

        Assert.Equal("Keine Beispiellogs gefunden.", ws.StatusMessage);
        Assert.Empty(ws.Sources);
        Assert.False(ws.IsLoading);
        Assert.Null(ws.PendingSource);

        // Auch ein leeres Verzeichnis ist kein Fehler.
        Directory.CreateDirectory(fixture.SampleDirectory);
        await ws.LoadSampleLogsAsync();
        Assert.Equal("Keine Beispiellogs gefunden.", ws.StatusMessage);
        Assert.Empty(ws.Sources);

        try { Directory.Delete(missingDirectory, recursive: true); }
        catch (IOException) { }
    }

    // ── Ladeplatzhalter ─────────────────────────────────────────────────────────────────

    [Fact]
    public async Task LoadFilesAsync_ShowsThePendingCardBeforeAwaiting_AndClearsItAfterwards()
    {
        string path = _fixture.WriteLog("app.log", SampleLogs.Mixed());
        var ws = _fixture.Workspace;
        var seen = new System.Collections.Concurrent.ConcurrentQueue<TuiPendingSource?>();
        ws.StateChanged += () => seen.Enqueue(ws.PendingSource);

        Task load = ws.LoadFilesAsync([path]);

        // Der Task hängt noch, doch die Karte steht schon.
        Assert.True(ws.IsLoading);
        TuiPendingSource pending = Assert.IsType<TuiPendingSource>(ws.PendingSource);
        Assert.True(SamePath(path, pending.FilePath));
        Assert.Equal("app.log", pending.DisplayName);
        Assert.Equal(0, pending.BytesRead);
        Assert.Equal(0, pending.TotalBytes);
        Assert.Equal(0, pending.EntriesParsed);
        Assert.Equal(0, pending.ProgressRatio);
        Assert.True(pending.IsIndeterminate);
        Assert.Contains(seen, p => p is not null && SamePath(path, p.FilePath));

        await load;
        await ws.WaitForIdleAsync();

        Assert.Null(ws.PendingSource);
        Assert.False(ws.IsLoading);
        Assert.Equal("app.log", ws.RecentFiles[0].DisplayName);
    }

    [Fact]
    public void PendingSource_TracksProgressForItsOwnFileOnly_AndRaisesStateChanged()
    {
        var ws = _fixture.Workspace;
        int changes = 0;
        ws.StateChanged += () => changes++;
        string path = Path.Combine(_fixture.TempDirectory, "app.log");

        // Ohne Karte gibt es nichts zu aktualisieren.
        ws.ApplyPendingProgress(new LoadProgress { FileName = "app.log", BytesRead = 50, TotalBytes = 200, EntriesParsed = 3 });
        Assert.Null(ws.PendingSource);
        Assert.Equal(0, changes);

        ws.BeginPendingSource(path);
        Assert.Equal(1, changes);
        Assert.Equal(new TuiPendingSource(path, 0, 0, 0), ws.PendingSource);

        // Die Meldung einer anderen Datei gehört nicht auf diese Karte.
        ws.ApplyPendingProgress(new LoadProgress { FileName = "other.log", BytesRead = 90, TotalBytes = 100, EntriesParsed = 9 });
        Assert.Equal(new TuiPendingSource(path, 0, 0, 0), ws.PendingSource);
        Assert.Equal(1, changes);

        ws.ApplyPendingProgress(new LoadProgress { FileName = "app.log", BytesRead = 50, TotalBytes = 200, EntriesParsed = 3 });
        TuiPendingSource pending = Assert.IsType<TuiPendingSource>(ws.PendingSource);
        Assert.Equal((50L, 200L, 3), (pending.BytesRead, pending.TotalBytes, pending.EntriesParsed));
        Assert.Equal(0.25, pending.ProgressRatio);
        Assert.False(pending.IsIndeterminate);
        Assert.Equal(2, changes);

        // Eine Meldung ohne Dateiname darf die Karte füllen; die vollständige Meldung reicht bis 100 %.
        ws.ApplyPendingProgress(new LoadProgress { BytesRead = 200, TotalBytes = 200, EntriesParsed = 7, IsComplete = true });
        Assert.Equal(1.0, ws.PendingSource!.ProgressRatio);
        Assert.Equal(7, ws.PendingSource.EntriesParsed);
        Assert.Equal(3, changes);

        ws.ClearPendingSource();
        Assert.Null(ws.PendingSource);
        Assert.Equal(4, changes);

        // Ohne Karte gibt es kein erneutes Ereignis.
        ws.ClearPendingSource();
        Assert.Equal(4, changes);
    }

    [Fact]
    public void TuiPendingSource_RatioIsClamped_AndIndeterminateWithoutTotalBytes()
    {
        Assert.Equal(0, new TuiPendingSource(@"C:\logs\a.log", 10, 0, 1).ProgressRatio);
        Assert.True(new TuiPendingSource(@"C:\logs\a.log", 10, 0, 1).IsIndeterminate);
        Assert.True(new TuiPendingSource(@"C:\logs\a.log", 10, -1, 1).IsIndeterminate);
        Assert.Equal(0, new TuiPendingSource(@"C:\logs\a.log", -5, 200, 0).ProgressRatio);
        Assert.Equal(0.5, new TuiPendingSource(@"C:\logs\a.log", 100, 200, 0).ProgressRatio);
        Assert.Equal(1, new TuiPendingSource(@"C:\logs\a.log", 300, 200, 0).ProgressRatio);
        Assert.False(new TuiPendingSource(@"C:\logs\a.log", 300, 200, 0).IsIndeterminate);
        Assert.Equal("a.log", new TuiPendingSource(@"C:\logs\a.log", 0, 0, 0).DisplayName);
    }

    [Fact]
    public async Task LoadProgressChanged_FeedsThePendingCardWhileTheFileIsIndexed()
    {
        string[] lines = Enumerable.Range(0, 60_000)
            .Select(i => $"2026-12-15 {i / 3600:00}:{i / 60 % 60:00}:{i % 60:00},000 INFO [Web] - Line {i}")
            .ToArray();
        string path = _fixture.WriteLog("big.log", lines);
        var ws = _fixture.Workspace;
        var snapshots = new System.Collections.Concurrent.ConcurrentBag<TuiPendingSource>();
        ws.StateChanged += () => { if (ws.PendingSource is { } p) snapshots.Add(p); };

        // Progress<T> schickt seine Meldungen in den beim Erzeugen gültigen SynchronizationContext
        // und verwirft sie ohne einen (wie in Tests). Dieser Kontext führt sie sofort aus, damit
        // die Meldungen noch während des Indexierens ankommen statt zufällig danach.
        SynchronizationContext? previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new InlineSynchronizationContext());
        Task load = ws.LoadFilesAsync([path]);
        SynchronizationContext.SetSynchronizationContext(previous);

        await load;
        await ws.WaitForIdleAsync();

        Assert.Contains(snapshots, p => p.TotalBytes > 0 && p.BytesRead > 0 && p.EntriesParsed > 0 && p.ProgressRatio > 0);
        Assert.Null(ws.PendingSource);
        Assert.Equal(60_000, ws.TotalCount);
    }

    [Fact]
    public async Task LoadFilesAsync_MissingFile_LeavesNoPendingCardBehind()
    {
        var ws = _fixture.Workspace;
        bool cardSeen = false;
        ws.StateChanged += () => cardSeen |= ws.PendingSource is not null;

        await ws.LoadFilesAsync([Path.Combine(_fixture.TempDirectory, "missing.log")]);

        Assert.False(cardSeen);
        Assert.Null(ws.PendingSource);
        Assert.False(ws.IsLoading);
        Assert.Contains("nicht gefunden", ws.StatusMessage);
    }

    [Fact]
    public async Task LoadFilesAsync_FailingLoad_ClearsThePendingCard_AndReportsTheError()
    {
        string path = _fixture.WriteLog("locked.log", SampleLogs.Mixed());
        var ws = _fixture.Workspace;

        // Die exklusiv geöffnete Datei lässt sich nicht mappen; LoadFileAsync wirft.
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
            await ws.LoadFilesAsync([path]);

        Assert.Null(ws.PendingSource);
        Assert.False(ws.IsLoading);
        Assert.Contains("locked.log", ws.StatusMessage);
        Assert.DoesNotContain("geladen", ws.StatusMessage);
        Assert.Empty(ws.Sources);
        Assert.Empty(ws.RecentFiles);
    }

    // ── Quellenfokus ─────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task SourceFocus_KeepsEveryRow_AndFillsTheFocusBuckets()
    {
        var (first, _) = await LoadTwoFilesAsync();
        var ws = _fixture.Workspace;

        await ws.ToggleSourceFocusAsync(first);

        Assert.True(ws.HasSourceFocus);
        Assert.True(SamePath(first, ws.FocusedSourcePath));
        Assert.Contains("app.log", ws.FocusedSourceDisplayName);

        // Fokus ist keine Sichtbarkeit: keine Zeile fehlt, keine Quelle ist ausgeblendet.
        Assert.Equal(9, ws.FilteredCount);
        Assert.All(ws.Sources, s => Assert.True(s.IsVisible));
        Assert.All(Enumerable.Range(0, ws.FilteredCount).Select(ws.EntryAtPosition), e => Assert.NotNull(e));

        Assert.Equal(6, ws.TimelineBuckets.Sum(b => b.FocusCount));
        Assert.Equal(2, ws.TimelineBuckets.Sum(b => b.FocusError));
        Assert.All(ws.TimelineBuckets, b => Assert.True(b.FocusCount <= b.Count));

        await ws.ClearSourceFocusAsync();

        Assert.False(ws.HasSourceFocus);
        Assert.Null(ws.FocusedSourcePath);
        Assert.Equal(string.Empty, ws.FocusedSourceDisplayName);
        Assert.Equal(9, ws.FilteredCount);
        Assert.Equal(0, ws.TimelineBuckets.Sum(b => b.FocusCount));
    }

    [Fact]
    public async Task SourceFocus_TogglingTheFocusedSourceAgainClearsIt()
    {
        var (first, _) = await LoadTwoFilesAsync();
        var ws = _fixture.Workspace;

        await ws.ToggleSourceFocusAsync(first);
        Assert.True(ws.HasSourceFocus);

        await ws.ToggleSourceFocusAsync(first);
        Assert.False(ws.HasSourceFocus);
        Assert.Equal(0, ws.TimelineBuckets.Sum(b => b.FocusCount));
    }

    [Fact]
    public async Task SourceFocus_MovesToTheNewlyFocusedSource()
    {
        var (first, second) = await LoadTwoFilesAsync();
        var ws = _fixture.Workspace;

        await ws.ToggleSourceFocusAsync(first);
        await ws.ToggleSourceFocusAsync(second);

        Assert.True(SamePath(second, ws.FocusedSourcePath));
        Assert.Contains("api.log", ws.FocusedSourceDisplayName);
        Assert.Equal(9, ws.FilteredCount);
        Assert.Equal(3, ws.TimelineBuckets.Sum(b => b.FocusCount));
    }

    [Fact]
    public async Task SourceFocus_CannotTargetAHiddenSource_AndKeepsTheCurrentFocus()
    {
        var (first, second) = await LoadTwoFilesAsync();
        var ws = _fixture.Workspace;
        await ws.ToggleSourceVisibilityAsync(first);
        await ws.WaitForIdleAsync();

        await ws.ToggleSourceFocusAsync(first);

        Assert.False(ws.HasSourceFocus);
        Assert.Contains("ausgeblendet", ws.StatusMessage);

        await ws.ToggleSourceFocusAsync(second);
        Assert.True(ws.HasSourceFocus);
        await ws.ToggleSourceFocusAsync(first);
        Assert.True(ws.HasSourceFocus);
        Assert.True(SamePath(second, ws.FocusedSourcePath));
    }

    [Fact]
    public async Task SourceFocus_IgnoresUnknownPaths_AndClearingWithoutFocusIsHarmless()
    {
        await LoadTwoFilesAsync();
        var ws = _fixture.Workspace;

        await ws.ClearSourceFocusAsync();
        Assert.False(ws.HasSourceFocus);

        await ws.ToggleSourceFocusAsync(Path.Combine(_fixture.TempDirectory, "unknown.log"));
        Assert.False(ws.HasSourceFocus);
    }

    [Fact]
    public async Task SourceFocus_IsClearedWhenTheFocusedSourceIsHidden()
    {
        var (first, _) = await LoadTwoFilesAsync();
        var ws = _fixture.Workspace;

        await ws.ToggleSourceFocusAsync(first);
        Assert.True(ws.HasSourceFocus);

        await ws.ToggleSourceVisibilityAsync(first);
        await ws.WaitForIdleAsync();
        Assert.False(ws.HasSourceFocus);
        Assert.Equal(0, ws.TimelineBuckets.Sum(b => b.FocusCount));

        // Erneutes Einblenden holt den Fokus nicht zurück.
        await ws.ToggleSourceVisibilityAsync(first);
        await ws.WaitForIdleAsync();
        Assert.False(ws.HasSourceFocus);
    }

    [Fact]
    public async Task SourceFocus_StaysWhenShownAlone_AndIsClearedWhenAnotherSourceIsShownAlone()
    {
        var (first, second) = await LoadTwoFilesAsync();
        var ws = _fixture.Workspace;

        // „Nur diese Quelle“ auf die fokussierte Quelle lässt den Fokus stehen.
        await ws.ToggleSourceFocusAsync(first);
        await ws.ShowOnlySourceAsync(first);
        await ws.WaitForIdleAsync();
        Assert.True(ws.HasSourceFocus);

        // „Nur diese Quelle“ auf eine andere blendet die fokussierte aus und löst den Fokus.
        await ws.ShowOnlySourceAsync(second);
        await ws.WaitForIdleAsync();
        Assert.False(ws.HasSourceFocus);
        Assert.Equal(3, ws.FilteredCount);

        await ws.ShowOnlySourceAsync(second);
        await ws.WaitForIdleAsync();
        Assert.False(ws.HasSourceFocus);
        Assert.Equal(9, ws.FilteredCount);
    }

    [Fact]
    public async Task SourceFocus_IsClearedWhenTheFocusedSourceIsClosed()
    {
        var (first, _) = await LoadTwoFilesAsync();
        var ws = _fixture.Workspace;

        await ws.ToggleSourceFocusAsync(first);
        ws.RemoveSource(first);

        Assert.False(ws.HasSourceFocus);
        await ws.WaitForIdleAsync();
        Assert.Equal(0, ws.TimelineBuckets.Sum(b => b.FocusCount));

        // Auch das Schließen über den Dienst selbst lässt den Fokus nicht verwaisen.
        string second = ws.Sources[0].FilePath;
        await ws.ToggleSourceFocusAsync(second);
        Assert.True(ws.HasSourceFocus);
        _fixture.LogService.RemoveSource(second);
        await ws.WaitForIdleAsync();
        Assert.False(ws.HasSourceFocus);
    }

    [Fact]
    public async Task ClearAllFilters_ClearsTheSourceFocusToo()
    {
        var (first, _) = await LoadTwoFilesAsync();
        var ws = _fixture.Workspace;
        await ws.ToggleSourceFocusAsync(first);
        Assert.True(ws.HasSourceFocus);

        await ws.ClearAllFiltersAsync();
        await ws.WaitForIdleAsync();

        Assert.False(ws.HasSourceFocus);
        Assert.Equal(0, ws.TimelineBuckets.Sum(b => b.FocusCount));
    }

    /// <summary>Führt gepostete Fortsetzungen sofort aus; siehe <see cref="LoadProgressChanged_FeedsThePendingCardWhileTheFileIsIndexed"/>.</summary>
    private sealed class InlineSynchronizationContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state) => d(state);
    }

    private static bool SamePath(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMilliseconds)
    {
        DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMilliseconds);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
                throw new TimeoutException($"Condition not reached within {timeoutMilliseconds} ms.");
            await Task.Delay(25);
        }
    }
}
