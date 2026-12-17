using LumeLite.Core.Models;
using LumeLite.Core.Services;
using LumeLite.WPF.ViewModels;
using Xunit;

namespace LumeLite.Tests.ViewModels;

public sealed class RecentFilesTests : IDisposable
{
    private readonly List<string> _paths = [];

    private string NewFile(string name)
    {
        string path = Path.Combine(Path.GetTempPath(), $"mlv2-recent-{Guid.NewGuid():N}-{name}");
        File.WriteAllText(path, "2026-12-15 10:00:00 INFO test\n");
        _paths.Add(path);
        return path;
    }

    public void Dispose()
    {
        foreach (string path in _paths)
        {
            try { File.Delete(path); } catch (IOException) { }
        }
    }

    [Fact]
    public void RememberRecentFile_KeepsNewestFirst_DeduplicatesAndCapsAtFive()
    {
        using var bed = TestBed.Create();
        var vm = bed.Vm;
        string[] files = Enumerable.Range(0, 6).Select(i => NewFile($"file{i}.log")).ToArray();

        foreach (string file in files)
            vm.RememberRecentFile(file);

        Assert.Equal(MainViewModel.MaxRecentFiles, vm.RecentFiles.Count);
        Assert.Equal(5, vm.RecentFiles.Count);
        Assert.Equal(Path.GetFileName(files[5]), vm.RecentFiles[0].DisplayName);
        Assert.Equal(Path.GetFileName(files[1]), vm.RecentFiles[^1].DisplayName);
        Assert.DoesNotContain(vm.RecentFiles, r =>
            string.Equals(r.FilePath, files[0], StringComparison.OrdinalIgnoreCase));

        // Re-opening an older entry moves it to the front instead of duplicating it.
        vm.RememberRecentFile(files[2]);

        Assert.Equal(5, vm.RecentFiles.Count);
        Assert.Equal(Path.GetFileName(files[2]), vm.RecentFiles[0].DisplayName);
        Assert.Equal(1, vm.RecentFiles.Count(r =>
            string.Equals(r.FilePath, files[2], StringComparison.OrdinalIgnoreCase)));
    }

    [Fact]
    public void RememberRecentFile_IgnoresMissingOrEmptyPaths()
    {
        using var bed = TestBed.Create();
        var vm = bed.Vm;

        vm.RememberRecentFile("");
        vm.RememberRecentFile(Path.Combine(Path.GetTempPath(), $"missing-{Guid.NewGuid():N}.log"));

        Assert.Empty(vm.RecentFiles);
    }

    [Fact]
    public void RestoreRecentFiles_DropsMissingPathsAndDuplicates_AndPreservesOrder()
    {
        using var bed = TestBed.Create();
        var vm = bed.Vm;
        string first = NewFile("first.log");
        string second = NewFile("second.log");
        string missing = Path.Combine(Path.GetTempPath(), $"mlv2-missing-{Guid.NewGuid():N}.log");

        vm.RestoreRecentFiles([missing, first, second, first, "", missing]);

        Assert.Equal(2, vm.RecentFiles.Count);
        Assert.Equal(Path.GetFileName(first), vm.RecentFiles[0].DisplayName);
        Assert.Equal(Path.GetFileName(second), vm.RecentFiles[1].DisplayName);
        Assert.Equal(second, vm.RecentFiles[1].FilePath);
    }

    [Fact]
    public void SessionService_RoundTripsRecentFiles_EvenWithUnsetWindowPosition()
    {
        string sessionPath = Path.Combine(Path.GetTempPath(), $"mlv2-session-{Guid.NewGuid():N}.json");
        try
        {
            var service = new SessionService(sessionPath);
            var session = new AppSession { RecentFiles = [@"C:\logs\a.log", @"C:\logs\b.log"] };

            service.Save(session);

            Assert.True(File.Exists(sessionPath));
            AppSession restored = new SessionService(sessionPath).Load();
            Assert.Equal(session.RecentFiles, restored.RecentFiles);
            Assert.True(double.IsNaN(restored.UiState.WindowLeft));
        }
        finally
        {
            try { File.Delete(sessionPath); } catch (IOException) { }
        }
    }
}
