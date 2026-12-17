using System.Text;
using LumeLite.Core.Analyzers;
using LumeLite.Core.Metrics;
using LumeLite.Core.Models;
using LumeLite.Plugins.Parsers;
using LumeLite.Core.Services;
using LumeLite.Core.Storage;
using LumeLite.WPF.ViewModels;
using Xunit;

namespace LumeLite.Tests.ViewModels;

/// <summary>
/// The seam between the focus state and the filter: <see cref="FocusSliceResolutionTests"/>
/// proves the engine fills the focus buckets for a given slice index, but nothing checked
/// that the view model puts the right index into the spec in the first place.
/// <para>
/// Sources are registered through <see cref="LogService"/> directly. LoadFileInternalAsync is
/// off limits here: it ends in OnSourcesChanged, which dereferences Application.Current.
/// </para>
/// </summary>
public class FocusSpecTests : IDisposable
{
    private readonly List<string> _temp = new();
    private readonly ParserRegistry _parserRegistry =
        new(new Core.Interfaces.ILogParser[] { new UniversalTextLogParser() });
    private readonly LogService _logService;

    public FocusSpecTests()
    {
        _logService = new LogService(_parserRegistry, new AnalyzerRegistry([]));
    }

    private MainViewModel NewViewModel()
    {
        var store = new MetricStore();

        return new MainViewModel(
            _logService,
            new SessionService(),
            new SearchService(),
            new HighlightService(),
            new ExportService(),
            new BookmarkService(),
            store,
            Array.Empty<IMetricReader>(),
            _parserRegistry);
    }

    private async Task<string> LoadFileAsync(string name)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < 5; i++)
            sb.AppendLine($"2026-07-30 08:0{i}:00 INFO  {name} line {i}");

        var path = Path.Combine(Path.GetTempPath(), $"mlv2-{Guid.NewGuid():N}.log");
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
        _temp.Add(path);

        await _logService.LoadFileAsync(path);
        return path;
    }

    private static FileSourceViewModel NewSource(string path) => new(new LogSource
    {
        FilePath    = path,
        DisplayName = Path.GetFileName(path),
        ColorHex    = "#4FC3F7",
        ParserName  = "Test",
    });

    public void Dispose()
    {
        _logService.Dispose();
        foreach (var p in _temp) { try { File.Delete(p); } catch { /* best effort */ } }
    }

    [Fact]
    public void WithoutFocusTheSpecCarriesNoSlice()
    {
        var spec = NewViewModel().BuildSpec();

        Assert.Equal(-1, spec.FocusedSliceIndex);
    }

    [Fact]
    public async Task TheFocusedSourceResolvesToItsSliceIndex()
    {
        string pathA = await LoadFileAsync("a");
        string pathB = await LoadFileAsync("b");

        var vm = NewViewModel();
        var a  = NewSource(pathA);
        var b  = NewSource(pathB);
        vm.Sources.Add(a);
        vm.Sources.Add(b);

        vm.FocusSourceCommand.Execute(b);

        int sliceB = _logService.GetSliceIndex(pathB);
        Assert.True(sliceB >= 0);
        Assert.Equal(sliceB, vm.BuildSpec().FocusedSliceIndex);

        // Moving the focus must move the spec with it, not merely stop being -1.
        vm.FocusSourceCommand.Execute(a);
        Assert.Equal(_logService.GetSliceIndex(pathA), vm.BuildSpec().FocusedSliceIndex);
    }

    /// <summary>
    /// Focus is not visibility: the focused slice stays in the visible mask, otherwise
    /// focusing would filter every other source away instead of dimming it.
    /// </summary>
    [Fact]
    public async Task FocusingLeavesTheVisibleMaskAlone()
    {
        string pathA = await LoadFileAsync("a");
        string pathB = await LoadFileAsync("b");

        var vm = NewViewModel();
        vm.Sources.Add(NewSource(pathA));
        var b = NewSource(pathB);
        vm.Sources.Add(b);

        ulong before = vm.BuildSpec().VisibleSliceMask;
        vm.FocusSourceCommand.Execute(b);

        Assert.Equal(before, vm.BuildSpec().VisibleSliceMask);
        Assert.NotEqual(0UL, before & (1UL << _logService.GetSliceIndex(pathA)));
    }

    [Fact]
    public async Task ClearingTheFocusPutsTheSpecBackToNoSlice()
    {
        string path = await LoadFileAsync("a");

        var vm  = NewViewModel();
        var src = NewSource(path);
        vm.Sources.Add(src);

        vm.FocusSourceCommand.Execute(src);
        Assert.NotEqual(-1, vm.BuildSpec().FocusedSliceIndex);

        vm.ClearFocusCommand.Execute(null);
        Assert.Equal(-1, vm.BuildSpec().FocusedSliceIndex);
    }

    /// <summary>A source that was never loaded has no slice; the spec must say "no focus".</summary>
    [Fact]
    public void AnUnloadedSourceLeavesTheSpecWithoutASlice()
    {
        var vm  = NewViewModel();
        var src = NewSource(@"C:\never-loaded.log");
        vm.Sources.Add(src);

        vm.FocusSourceCommand.Execute(src);

        Assert.Same(src, vm.FocusedSource);
        Assert.Equal(-1, vm.BuildSpec().FocusedSliceIndex);
    }
}
