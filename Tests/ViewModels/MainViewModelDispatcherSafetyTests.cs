using LumeLite.Core.Models;
using Xunit;

namespace LumeLite.Tests.ViewModels;

/// <summary>
/// LogService.LoadFileAsync reports progress through a Progress&lt;T&gt;, which — with no
/// SynchronizationContext captured, exactly the situation in a test host — dispatches on a
/// thread-pool thread. Before this test existed, OnLoadProgress and OnSourcesChanged both
/// dereferenced Application.Current unconditionally; in a test host that is null, so the
/// resulting NullReferenceException surfaced on that thread-pool thread and took down the whole
/// test process rather than failing one test. It showed up as the suite's total varying between
/// runs (391, 466, 464 passed before abort) and was, for a while, mistaken for a stuck testhost
/// process. This test drives exactly that path — a MainViewModel wired to a real LogService,
/// loading a real file, without any WPF Application running — and would itself have crashed the
/// whole run before the guards were added.
/// </summary>
public class MainViewModelDispatcherSafetyTests
{
    [Fact]
    public async Task LoadingAFileThroughTheLogServiceDoesNotCrashWithoutARunningApplication()
    {
        using var bed = TestBed.Create(logContent: "2026-08-06 10:00:00 INFO hello\n");

        // Goes through LogService directly, as LoadFileInternalAsync itself dereferences
        // Application.Current for the WPF file dialog machinery and is out of bounds in tests.
        int count = await bed.LogService.LoadFileAsync(bed.LogPath!);

        Assert.True(count > 0);
    }

    [Fact]
    public void AddingABookmarkThroughTheBookmarkServiceDoesNotCrashWithoutARunningApplication()
    {
        using var bed = TestBed.Create();
        var entry = new LogEntry { Id = 1, Message = "hello", SourceFile = "a.log" };

        bed.BookmarkService.Add(entry);

        Assert.Single(bed.BookmarkService.Bookmarks);
    }
}
