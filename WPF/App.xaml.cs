using System.IO;
using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using LumeLite.Core.Composition;
using LumeLite.Core.Metrics;
using LumeLite.Core.Plugins;
using LumeLite.Core.Services;
using LumeLite.WPF.Services;
using LumeLite.WPF.ViewModels;

namespace LumeLite.WPF;

/// <summary>
/// Interaction logic for App.xaml
/// </summary>
public partial class App : Application
{
    private ServiceProvider? _services;
    private IReadOnlyList<LoadedPlugin> _plugins = [];

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var sc = new ServiceCollection();

        // Parsers, analyzer factories and the shared LogService/SearchService. WPF and TUI use
        // the same list so formats cannot silently diverge between the front-ends.
        sc.AddLogViewerCore();

        // Core services (all singletons so state is shared across the app)
        sc.AddSingleton<HighlightService>();
        sc.AddSingleton<ExportService>();
        sc.AddSingleton<SessionService>();
        sc.AddSingleton<BookmarkService>();

        // Metrics live beside the log store, not inside it — they have to work with no log
        // file open at all.
        sc.AddSingleton<MetricStore>();
        sc.AddSingleton<PdhCsvMetricReader>();
        sc.AddSingleton<IProcessRunner, RelogProcessRunner>();
        sc.AddSingleton<IMetricReader>(p => p.GetRequiredService<PdhCsvMetricReader>());
        sc.AddSingleton<IMetricReader>(p => new BlgMetricReader(
            p.GetRequiredService<IProcessRunner>(),
            p.GetRequiredService<PdhCsvMetricReader>()));

        // ViewModel
        sc.AddSingleton<MainViewModel>();

        _services = sc.BuildServiceProvider();

        // Resolve the saved theme before the first window exists. Applying it afterwards
        // would clear and reload the merged dictionary under a live visual tree and force
        // every DynamicResource to resolve a second time.
        var savedSession = _services.GetRequiredService<SessionService>().Load();
        ThemeService.Apply(savedSession.UiState.IsLightTheme);

        var vm = _services.GetRequiredService<MainViewModel>();

        // Plugins live in plugins/<Name>/<Name>.dll next to the executable. They are optional:
        // a missing or broken plugin only means its feature is absent.
        var pluginHost = new PluginHost(_services, text => vm.StatusText = text, vm.OnSampled);
        _plugins = PluginLoader.LoadAll(Path.Combine(AppContext.BaseDirectory, "plugins"), pluginHost);

        // Anything on the command line is a file to open - that is what a shell passes when
        // the application is registered as the handler for a log file type. Options would
        // have to be filtered out here first; there are none yet.
        var win = new MainWindow(vm, pluginHost, e.Args);
        win.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        foreach (var plugin in _plugins.AsEnumerable().Reverse()) plugin.Dispose();
        _plugins = [];
        _services?.Dispose();
        base.OnExit(e);
    }
}
