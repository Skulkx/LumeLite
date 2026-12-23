using LumeLite.Core.Interfaces;
using LumeLite.Core.Metrics;
using LumeLite.Core.Plugins;
using LumeLite.Core.Services;
using LumeLite.Core.Storage;
using LumeLite.Plugins.AnalyzerCommon;
using LumeLite.Plugins.Analyzers;
using LumeLite.Plugins.ParserCmTrace;
using LumeLite.Plugins.ParserLogcat;
using LumeLite.Plugins.Parsers;
using LumeLite.Plugins.PerfCounterRecorder;
using Xunit;

namespace LumeLite.Tests.Plugins;

public class PluginLoaderTests
{
    private sealed class TestHost : IPluginHost
    {
        public TestHost()
        {
            var store = new MetricStore();
            Services = new StoreProvider(store);
        }

        public IServiceProvider Services { get; }
        public List<IPluginToolbarItem> ToolbarItems { get; } = new();
        public List<ILogParser> Parsers { get; } = new();
        public List<Func<IRecordAnalyzer>> Analyzers { get; } = new();
        public List<string> Statuses { get; } = new();
        public int MetricRefreshes { get; private set; }

        public void AddToolbarItem(IPluginToolbarItem item) => ToolbarItems.Add(item);
        public void AddParser(ILogParser parser) => Parsers.Add(parser);
        public void AddRecordAnalyzer(Func<IRecordAnalyzer> factory) => Analyzers.Add(factory);
        public void SetStatus(string text) => Statuses.Add(text);
        public void NotifyMetricDataChanged() => MetricRefreshes++;

        private sealed class StoreProvider : IServiceProvider
        {
            private readonly MetricStore _store;
            public StoreProvider(MetricStore store) => _store = store;
            public object? GetService(Type serviceType)
                => serviceType == typeof(MetricStore) ? _store : null;
        }
    }

    private static string NewPluginRoot()
    {
        string root = Path.Combine(Path.GetTempPath(), $"mlv2-plugins-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        return root;
    }

    private static void DeleteQuietly(string directory)
    {
        try { Directory.Delete(directory, recursive: true); } catch { /* best effort */ }
    }

    [Fact]
    public void AMissingPluginsDirectoryLoadsNothingAndDoesNotThrow()
    {
        string root = Path.Combine(Path.GetTempPath(), $"mlv2-missing-{Guid.NewGuid():N}");

        var loaded = PluginLoader.LoadAll(root, new TestHost());

        Assert.Empty(loaded);
    }

    [Fact]
    public void ABrokenPluginIsSkippedAndReported()
    {
        string root = NewPluginRoot();
        try
        {
            string dir = Path.Combine(root, "Broken");
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "Broken.dll"), "not a managed assembly");

            var host = new TestHost();
            var loaded = PluginLoader.LoadAll(root, host);

            Assert.Empty(loaded);
            Assert.Empty(host.ToolbarItems);
            Assert.Contains(host.Statuses, s => s.Contains("Broken"));
        }
        finally { DeleteQuietly(root); }
    }

    [Fact]
    public void AParserPluginLoadsAndRegistersItsParsers()
    {
        string root = NewPluginRoot();
        try
        {
            string destination = Path.Combine(root, "ParserCmTrace");
            Directory.CreateDirectory(destination);
            string sourceDir = Path.GetDirectoryName(typeof(ParserCmTracePlugin).Assembly.Location)!;
            foreach (string file in Directory.EnumerateFiles(sourceDir))
            {
                string name = Path.GetFileName(file);
                if (name.Equals("ParserCmTrace.dll", StringComparison.OrdinalIgnoreCase)
                    || name.Equals("ParserCmTrace.deps.json", StringComparison.OrdinalIgnoreCase))
                    File.Copy(file, Path.Combine(destination, name));
            }

            var host = new TestHost();
            var loaded = PluginLoader.LoadAll(root, host);
            try
            {
                var plugin = Assert.Single(loaded);
                Assert.Equal("parser-cm-trace", plugin.Plugin.Id);
                Assert.Equal("1.0.0", plugin.Plugin.Version);
                Assert.Equal("CMTrace", Assert.Single(host.Parsers).Name);
                Assert.Equal(8, host.Analyzers.Count);
                string[] analyzerNames = host.Analyzers.Select(factory => factory().Name).ToArray();
                Assert.Contains("Task Sequence Failures", analyzerNames);
                Assert.Contains("Content Delivery", analyzerNames);
                Assert.Contains("Policy and Location Services", analyzerNames);
                Assert.Contains("Task Sequence Stalls", analyzerNames);
                Assert.Contains("Intune App Results", analyzerNames);
                Assert.Contains("Intune Script Errors", analyzerNames);
                Assert.Contains("Intune Content Delivery", analyzerNames);
                Assert.Contains("Intune Agent Health", analyzerNames);
            }
            finally
            {
                foreach (var plugin in loaded) plugin.Dispose();
            }
        }
        finally { DeleteQuietly(root); }
    }

    [Fact]
    public void PluginHostRegistersParsersInTheParserRegistry()
    {
        var registry = new ParserRegistry([]);
        var host = new PluginHost(new RegistryProvider(registry), _ => { }, () => { });

        host.AddParser(new CmTraceLogParser());

        Assert.Equal("CMTrace", Assert.Single(registry.Parsers).Name);
    }

    [Fact]
    public async Task RegisteredAnalyzerRunsThroughLogService()
    {
        string path = Path.Combine(Path.GetTempPath(), $"mlv2-analyzer-{Guid.NewGuid():N}.log");
        File.WriteAllText(path,
            "2026-01-01 10:00:00 ERROR OutOfMemoryException: cannot allocate memory\n");
        try
        {
            var analyzers = new AnalyzerRegistry([]);
            var host = new PluginHost(
                new RegistryProvider(new ParserRegistry([new UniversalTextLogParser()]), analyzers),
                _ => { }, () => { });
            host.AddRecordAnalyzer(() => new KnownErrorPatternAnalyzer());

            using var service = new LogService(
                new ParserRegistry([new UniversalTextLogParser()]), analyzers);
            await service.LoadFileAsync(path);

            var run = service.RunAnalysis(
                new LogScanContext(service.Store), service.GetSources());

            Assert.Contains(run.Results, r => r.AnalyzerName == "Known Error Patterns");
        }
        finally
        {
            try { File.Delete(path); } catch { /* best effort */ }
        }
    }

    [Fact]
    public void PluginHostRegistersAnalyzersInTheAnalyzerRegistry()
    {
        var analyzers = new AnalyzerRegistry([]);
        var host = new PluginHost(new RegistryProvider(new ParserRegistry([]), analyzers), _ => { }, () => { });

        host.AddRecordAnalyzer(() => new KnownErrorPatternAnalyzer());

        Func<IRecordAnalyzer> factory = Assert.Single(analyzers.RecordAnalyzers);
        Assert.IsType<KnownErrorPatternAnalyzer>(factory());
    }

    private sealed class RegistryProvider(IParserRegistry parsers, IAnalyzerRegistry? analyzers = null) : IServiceProvider
    {
        public object? GetService(Type serviceType)
            => serviceType == typeof(IParserRegistry) ? parsers
             : serviceType == typeof(IAnalyzerRegistry) ? analyzers
             : null;
    }

    [Fact]
    public void AParserPluginLoadsAndRegistersItsParsersAndAnalyzers()
    {
        string root = NewPluginRoot();
        try
        {
            string destination = Path.Combine(root, "ParserLogcat");
            Directory.CreateDirectory(destination);
            string sourceDir = Path.GetDirectoryName(typeof(ParserLogcatPlugin).Assembly.Location)!;
            foreach (string file in Directory.EnumerateFiles(sourceDir))
            {
                string name = Path.GetFileName(file);
                if (name.Equals("ParserLogcat.dll", StringComparison.OrdinalIgnoreCase)
                    || name.Equals("ParserLogcat.deps.json", StringComparison.OrdinalIgnoreCase))
                    File.Copy(file, Path.Combine(destination, name));
            }

            var host = new TestHost();
            var loaded = PluginLoader.LoadAll(root, host);
            try
            {
                Assert.Equal("parser-logcat", Assert.Single(loaded).Plugin.Id);
                Assert.Equal("Android Logcat", Assert.Single(host.Parsers).Name);
                Assert.Equal(5, host.Analyzers.Count);
                Assert.All(host.Analyzers, factory => Assert.NotNull(factory()));
            }
            finally
            {
                foreach (var plugin in loaded) plugin.Dispose();
            }
        }
        finally { DeleteQuietly(root); }
    }

    [Fact]
    public void TheCommonAnalyzerPluginLoadsAndRegistersItsAnalyzers()
    {
        string root = NewPluginRoot();
        try
        {
            string destination = Path.Combine(root, "AnalyzerCommon");
            Directory.CreateDirectory(destination);
            string sourceDir = Path.GetDirectoryName(typeof(AnalyzerCommonPlugin).Assembly.Location)!;
            foreach (string file in Directory.EnumerateFiles(sourceDir))
            {
                string name = Path.GetFileName(file);
                if (name.Equals("AnalyzerCommon.dll", StringComparison.OrdinalIgnoreCase)
                    || name.Equals("AnalyzerCommon.deps.json", StringComparison.OrdinalIgnoreCase))
                    File.Copy(file, Path.Combine(destination, name));
            }

            var host = new TestHost();
            var loaded = PluginLoader.LoadAll(root, host);
            try
            {
                Assert.Equal("analyzers-common", Assert.Single(loaded).Plugin.Id);
                Assert.Empty(host.Parsers);
                Assert.Equal(3, host.Analyzers.Count);
                var names = host.Analyzers.Select(factory => factory().Name).ToList();
                Assert.Contains("Known Error Patterns", names);
                Assert.Contains("Repeated Message Detection", names);
                Assert.Contains("Log Profile", names);
            }
            finally
            {
                foreach (var plugin in loaded) plugin.Dispose();
            }
        }
        finally { DeleteQuietly(root); }
    }

    [Fact]
    public void RecorderDoesNotOpenPerformanceCountersDuringInitialization()
    {
        var host = new TestHost();
        var plugin = new PerfCounterRecorderPlugin();

        plugin.Initialize(host);

        // Opening the real Windows counters (especially the GPU instance enumeration) takes
        // well over a second; it must wait until the user actually starts a recording.
        Assert.Null(plugin.Sampler);
        Assert.False(plugin.IsRecording);
        Assert.Single(host.ToolbarItems);
    }

    [Fact]
    public void TheRecorderPluginLoadsAndContributesItsToolbarItem()
    {
        string root = NewPluginRoot();
        try
        {
            string destination = Path.Combine(root, "PerfCounterRecorder");
            Directory.CreateDirectory(destination);

            string sourceDir = Path.GetDirectoryName(typeof(PerfCounterRecorderPlugin).Assembly.Location)!;
            foreach (string file in Directory.EnumerateFiles(sourceDir))
            {
                string name = Path.GetFileName(file);
                if (name.Equals("PerfCounterRecorder.dll", StringComparison.OrdinalIgnoreCase)
                    || name.StartsWith("System.Diagnostics.PerformanceCounter", StringComparison.OrdinalIgnoreCase)
                    || name.Equals("System.Configuration.ConfigurationManager.dll", StringComparison.OrdinalIgnoreCase)
                    || name.StartsWith("System.Diagnostics.EventLog", StringComparison.OrdinalIgnoreCase))
                    File.Copy(file, Path.Combine(destination, name));
            }

            var host = new TestHost();
            var loaded = PluginLoader.LoadAll(root, host);

            try
            {
                var plugin = Assert.Single(loaded);
                Assert.Equal("perfcounter-recorder", plugin.Plugin.Id);
                var item = Assert.Single(host.ToolbarItems);
                Assert.False(item.IsChecked);
                Assert.NotNull(item.Command);
                Assert.Contains("Record", item.Label);
            }
            finally
            {
                foreach (var plugin in loaded) plugin.Dispose();
            }
        }
        finally { DeleteQuietly(root); }
    }
}
