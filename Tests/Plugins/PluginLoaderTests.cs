using LumeLite.Core.Interfaces;
using LumeLite.Core.Metrics;
using LumeLite.Core.Plugins;
using LumeLite.Core.Services;
using LumeLite.Plugins.ParserCmTrace;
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
        public List<string> Statuses { get; } = new();
        public int MetricRefreshes { get; private set; }

        public void AddToolbarItem(IPluginToolbarItem item) => ToolbarItems.Add(item);
        public void AddParser(ILogParser parser) => Parsers.Add(parser);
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

    private sealed class RegistryProvider(ParserRegistry registry) : IServiceProvider
    {
        public object? GetService(Type serviceType)
            => serviceType == typeof(IParserRegistry) ? registry : null;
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
