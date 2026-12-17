using LumeLite.Core.Analyzers;
using LumeLite.Core.Metrics;
using LumeLite.Core.Models;
using LumeLite.Plugins.Parsers;
using LumeLite.Core.Services;
using LumeLite.WPF.ViewModels;
using Xunit;

namespace LumeLite.Tests.ViewModels;

/// <summary>
/// Focus rules only. Nothing here goes through LoadFileInternalAsync: OnSourcesChanged
/// dereferences Application.Current, which is null outside a running WPF application.
/// </summary>
public class SourceFocusTests
{
    private static MainViewModel NewViewModel()
    {
        var parserRegistry = new ParserRegistry(
            new Core.Interfaces.ILogParser[] { new UniversalTextLogParser() });
        var logService = new LogService(parserRegistry, new AnalyzerRegistry([]));

        var store = new MetricStore();

        return new MainViewModel(
            logService,
            new SessionService(),
            new SearchService(),
            new HighlightService(),
            new ExportService(),
            new BookmarkService(),
            store,
            Array.Empty<IMetricReader>(),
            parserRegistry);
    }

    private static FileSourceViewModel NewSource(string name) => new(new LogSource
    {
        FilePath    = $@"C:\logs\{name}",
        DisplayName = name,
        ColorHex    = "#4FC3F7",
        ParserName  = "Test",
    });

    [Fact]
    public void FocusStartsEmpty()
    {
        var vm = NewViewModel();

        Assert.Null(vm.FocusedSource);
        Assert.Null(vm.FocusedSourcePath);
        Assert.False(vm.HasFocusedSource);
    }

    [Fact]
    public void FocusingASourceExposesItsPath()
    {
        var vm  = NewViewModel();
        var src = NewSource("a.log");

        vm.FocusSourceCommand.Execute(src);

        Assert.Same(src, vm.FocusedSource);
        Assert.Equal(@"C:\logs\a.log", vm.FocusedSourcePath);
        Assert.True(vm.HasFocusedSource);
        Assert.True(src.IsFocused);
    }

    [Fact]
    public void FocusingTheSameSourceTwiceClearsIt()
    {
        var vm  = NewViewModel();
        var src = NewSource("a.log");

        vm.FocusSourceCommand.Execute(src);
        vm.FocusSourceCommand.Execute(src);

        Assert.Null(vm.FocusedSource);
        Assert.False(src.IsFocused);
    }

    [Fact]
    public void FocusMovesToTheOtherSourceAndClearsTheFirst()
    {
        var vm = NewViewModel();
        var a  = NewSource("a.log");
        var b  = NewSource("b.log");

        vm.FocusSourceCommand.Execute(a);
        vm.FocusSourceCommand.Execute(b);

        Assert.Same(b, vm.FocusedSource);
        Assert.False(a.IsFocused);
        Assert.True(b.IsFocused);
    }

    [Fact]
    public void AHiddenSourceCannotTakeTheFocus()
    {
        var vm  = NewViewModel();
        var src = NewSource("a.log");
        src.IsVisible = false;

        vm.FocusSourceCommand.Execute(src);

        Assert.Null(vm.FocusedSource);
    }

    [Fact]
    public void ClearFocusCommandResetsEverything()
    {
        var vm  = NewViewModel();
        var src = NewSource("a.log");

        vm.FocusSourceCommand.Execute(src);
        vm.ClearFocusCommand.Execute(null);

        Assert.Null(vm.FocusedSource);
        Assert.Null(vm.FocusedSourcePath);
        Assert.False(src.IsFocused);
    }

    [Fact]
    public void FocusingNullDoesNothing()
    {
        var vm = NewViewModel();

        vm.FocusSourceCommand.Execute(null);

        Assert.Null(vm.FocusedSource);
    }

    [Fact]
    public void HidingTheFocusedSourceDropsTheFocus()
    {
        var vm  = NewViewModel();
        var src = NewSource("a.log");

        vm.FocusSourceCommand.Execute(src);
        src.IsVisible = false;
        vm.ClearFocusIfHidden(src);

        Assert.Null(vm.FocusedSource);
        Assert.False(src.IsFocused);
    }

    [Fact]
    public void HidingAnUnfocusedSourceLeavesTheFocusAlone()
    {
        var vm      = NewViewModel();
        var focused = NewSource("a.log");
        var other   = NewSource("b.log");

        vm.FocusSourceCommand.Execute(focused);
        other.IsVisible = false;
        vm.ClearFocusIfHidden(other);

        Assert.Same(focused, vm.FocusedSource);
    }
}
