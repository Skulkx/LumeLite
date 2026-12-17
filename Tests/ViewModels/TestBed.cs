using System.Text;
using LumeLite.Core.Analyzers;
using LumeLite.Core.Metrics;
using LumeLite.Core.Plugins;
using LumeLite.Core.Services;
using LumeLite.Plugins.Parsers;
using LumeLite.Plugins.PerfCounterRecorder;
using LumeLite.WPF.ViewModels;

namespace LumeLite.Tests.ViewModels;

/// <summary>
/// A MainViewModel built the way tests may touch it: constructed, but never driven through a
/// path that dereferences Application.Current via LoadFileInternalAsync. LogService and
/// BookmarkService are exposed directly so a test can raise their events (LoadProgressChanged,
/// SourcesChanged, BookmarksChanged) on a MainViewModel that is actually subscribed, without a
/// running WPF Application - the handlers for those events must tolerate that. Everything it
/// writes to disk is cleaned up on dispose.
/// </summary>
internal sealed class TestBed : IDisposable
{
    /// <summary>Hands out one fixed reading, so a recording produces data without real counters.</summary>
    private sealed class StubCounterSource : ICounterSource
    {
        private float _value = 10f;

        public IReadOnlyList<CounterSample> ReadAll()
            => [new CounterSample("% Processor Time", "_Total", MetricUnit.Percent, _value++, false)];

        public IReadOnlyList<string> Unavailable => Array.Empty<string>();
        public int CounterCount => 1;
    }

    /// <summary>Enough of a service provider for the recorder plugin to resolve the metric store.</summary>
    private sealed class StoreServices : IServiceProvider
    {
        private readonly MetricStore _store;

        public StoreServices(MetricStore store) => _store = store;

        public object? GetService(Type serviceType)
            => serviceType == typeof(MetricStore) ? _store : null;
    }

    private readonly List<string> _temp = new();

    private TestBed(MainViewModel vm, MetricStore store, LogService logService,
                     BookmarkService bookmarkService, PluginHost host,
                     PerfCounterRecorderPlugin plugin,
                     string metricPath, string? logPath)
    {
        Vm = vm; Store = store; LogService = logService; BookmarkService = bookmarkService;
        Host = host; Plugin = plugin; Sampler = plugin.Sampler!;
        MetricPath = metricPath; LogPath = logPath;
        _temp.Add(metricPath);
        if (logPath is not null) _temp.Add(logPath);
    }

    public MainViewModel   Vm              { get; }
    public MetricStore     Store           { get; }
    public LogService      LogService      { get; }
    public BookmarkService BookmarkService { get; }
    public PluginHost      Host            { get; }
    public PerfCounterRecorderPlugin Plugin { get; }
    public MetricSampler   Sampler         { get; }
    public IPluginToolbarItem ToolbarItem  => Host.ToolbarItems[0];
    public string          MetricPath      { get; }
    public string?         LogPath         { get; }

    public static TestBed Create(string? logContent = null, ICounterSource? counterSource = null)
    {
        var parserRegistry = new ParserRegistry(
            new Core.Interfaces.ILogParser[] { new UniversalTextLogParser() });
        var logService = new LogService(parserRegistry, new AnalyzerRegistry([]));

        var bookmarkService = new BookmarkService();
        var store   = new MetricStore();
        var readers = new IMetricReader[] { new PdhCsvMetricReader() };

        string metricPath = Write(
            "\"(PDH-CSV 4.0)\",\"\\\\PC\\Memory\\Available MBytes\"\n"
            + "\"08/03/2026 10:00:00.000\",\"2048\"\n", ".csv");

        string? logPath = logContent is null ? null : Write(logContent, ".log");

        var vm = new MainViewModel(
            logService,
            new SessionService(),
            new SearchService(),
            new HighlightService(),
            new ExportService(),
            bookmarkService,
            store,
            readers,
            parserRegistry);

        var host = new PluginHost(new StoreServices(store), text => vm.StatusText = text, vm.OnSampled);
        var plugin = new PerfCounterRecorderPlugin(counterSource ?? new StubCounterSource());
        plugin.Initialize(host);

        return new TestBed(vm, store, logService, bookmarkService, host, plugin, metricPath, logPath);
    }

    private static string Write(string content, string extension)
    {
        string p = Path.Combine(Path.GetTempPath(), $"mlv2-{Guid.NewGuid():N}{extension}");
        File.WriteAllText(p, content, new UTF8Encoding(false));
        return p;
    }

    public void Dispose()
    {
        Plugin.Shutdown();
        foreach (string p in _temp) { try { File.Delete(p); } catch { /* best effort */ } }
    }
}
