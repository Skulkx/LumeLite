using System.Reflection;
using LumeLite.Core.Interfaces;
using LumeLite.Core.Models;
using LumeLite.Core.Plugins;
using LumeLite.Core.Services;
using LumeLite.Plugins.Parsers;
using Xunit;

namespace LumeLite.Tests.Parsers;

public class ParserPluginSystemTests
{
    private sealed class RegistryProvider(ParserRegistry registry) : IServiceProvider
    {
        private readonly AnalyzerRegistry _analyzers = new([]);

        public object? GetService(Type serviceType)
            => serviceType == typeof(IParserRegistry) ? registry
             : serviceType == typeof(IAnalyzerRegistry) ? _analyzers
             : null;
    }

    [Fact]
    public void AllParserPluginsLoadThroughThePluginLoader()
    {
        string root = Path.Combine(Path.GetTempPath(), $"mlv2-parser-plugins-{Guid.NewGuid():N}");
        try
        {
            Assembly[] assemblies =
            [
                typeof(CmTraceLogParser).Assembly,
                typeof(LogcatParser).Assembly,
                typeof(UniversalTextLogParser).Assembly,
                typeof(JsonLinesParser).Assembly,
                typeof(CsvAutoParser).Assembly,
                typeof(GodotLogParser).Assembly,
                typeof(W3cExtendedLogParser).Assembly,
                typeof(SyslogParser).Assembly,
                typeof(EvtxLogParser).Assembly,
            ];

            foreach (Assembly assembly in assemblies)
            {
                string name = assembly.GetName().Name!;
                string sourceDir = Path.GetDirectoryName(assembly.Location)!;
                string destination = Path.Combine(root, name);
                Directory.CreateDirectory(destination);
                File.Copy(assembly.Location, Path.Combine(destination, name + ".dll"));
                string deps = Path.Combine(sourceDir, name + ".deps.json");
                if (File.Exists(deps)) File.Copy(deps, Path.Combine(destination, name + ".deps.json"));
            }

            var registry = new ParserRegistry([]);
            var host = new PluginHost(new RegistryProvider(registry), _ => { }, () => { });
            var loaded = PluginLoader.LoadAll(root, host);
            try
            {
                Assert.Equal(assemblies.Length, loaded.Count);
                string[] names = registry.Parsers.Select(p => p.Name).OrderBy(n => n).ToArray();
                Assert.Equal(16, names.Length);
                Assert.Contains("CMTrace", names);
                Assert.Contains("Android Logcat", names);
                Assert.Contains("Godot Engine", names);
                Assert.Contains("Universal Text", names);
                Assert.Equal("Universal Text", registry.Parsers[^1].Name);
            }
            finally
            {
                foreach (var plugin in loaded) plugin.Dispose();
            }
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* best effort */ }
        }
    }

    [Fact]
    public void ParserRegistryOrdersParsersByPriority_AndRegistersLaterParsers()
    {
        var registry = new ParserRegistry([new UniversalTextLogParser(), new LogcatParser()]);
        Assert.Equal(["Android Logcat", "Universal Text"], registry.Parsers.Select(p => p.Name));

        registry.Register(new CmTraceLogParser());
        Assert.Equal(["Android Logcat", "CMTrace", "Universal Text"], registry.Parsers.Select(p => p.Name));

        // Duplicate names are ignored.
        registry.Register(new CmTraceLogParser());
        Assert.Equal(3, registry.Parsers.Count);
    }

    [Fact]
    public void MissingUniversalTextPlugin_ProducesAClearError()
    {
        var registry = new ParserRegistry([new CmTraceLogParser()]);

        var ex = Assert.Throws<InvalidOperationException>(() =>
            registry.GetBestParser("unmatched.txt", ["some text"]));
        Assert.Contains("Universal Text", ex.Message);

        var byName = Assert.Throws<InvalidOperationException>(() =>
            registry.GetParserByName("Android Logcat"));
        Assert.Contains("Universal Text", byName.Message);
    }

    [Fact]
    public void UniversalTextPriorityIsZero_AndSpecificParsersArePositive()
    {
        Assert.Equal(0, new UniversalTextLogParser().Priority);
        Assert.All(
            new ILogParser[]
            {
                new CmTraceLogParser(), new GodotLogParser(), new LogcatParser(), new JsonLinesParser(),
                new CsvAutoParser(), new W3cExtendedLogParser(), new SyslogParser(),
                new EvtxLogParser(),
            },
            p => Assert.True(p.Priority > 0, p.Name));
    }
}
