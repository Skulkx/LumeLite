using Microsoft.Extensions.DependencyInjection;
using LumeLite.Core.Composition;
using LumeLite.Core.Interfaces;
using LumeLite.Core.Plugins;
using LumeLite.Core.Services;

namespace LumeLite.PowerShell.Infrastructure;

/// <summary>PowerShell-facing summary of a loaded plugin.</summary>
public sealed record LoadedPluginInfo(string Id, string DisplayName, string Version, string AssemblyName);

/// <summary>
/// Composition root for the PowerShell host. Uses the same <c>AddLogViewerCore</c> registration
/// as WPF and TUI (including all record analyzer factories) and loads parser plugins through the
/// shared <see cref="PluginLoader"/> from <c>plugins/&lt;Name&gt;/&lt;Name&gt;.dll</c> next to the module.
/// </summary>
public static class ServiceLocator
{
    private sealed class Runtime
    {
        public Runtime(ServiceProvider provider, IReadOnlyList<LoadedPlugin> plugins,
                       IReadOnlyList<string> statusMessages, string pluginDirectory)
        {
            Provider = provider;
            Plugins = plugins;
            StatusMessages = statusMessages;
            PluginDirectory = pluginDirectory;
        }

        public ServiceProvider Provider { get; }
        public IReadOnlyList<LoadedPlugin> Plugins { get; }
        public IReadOnlyList<string> StatusMessages { get; }
        public string PluginDirectory { get; }
    }

    private static readonly Lazy<Runtime> RuntimeLazy = new(CreateRuntime);

    private static Runtime CreateRuntime()
    {
        var services = new ServiceCollection();
        services.AddLogViewerCore();
        services.AddSingleton<ExportService>();

        ServiceProvider provider = services.BuildServiceProvider();

        var statusMessages = new List<string>();
        var host = new PluginHost(provider, message => statusMessages.Add(message), () => { });

        string moduleDirectory = Path.GetDirectoryName(typeof(ServiceLocator).Assembly.Location)
                                 ?? AppContext.BaseDirectory;
        string pluginDirectory = Path.Combine(moduleDirectory, "plugins");
        IReadOnlyList<LoadedPlugin> plugins = PluginLoader.LoadAll(pluginDirectory, host);

        return new Runtime(provider, plugins, statusMessages, pluginDirectory);
    }

    public static LogService GetLogService() => RuntimeLazy.Value.Provider.GetRequiredService<LogService>();
    public static SearchService GetSearchService() => RuntimeLazy.Value.Provider.GetRequiredService<SearchService>();
    public static ExportService GetExportService() => RuntimeLazy.Value.Provider.GetRequiredService<ExportService>();
    public static IParserRegistry GetParserRegistry() => RuntimeLazy.Value.Provider.GetRequiredService<IParserRegistry>();
    public static IAnalyzerRegistry GetAnalyzerRegistry() => RuntimeLazy.Value.Provider.GetRequiredService<IAnalyzerRegistry>();

    public static string PluginDirectory => RuntimeLazy.Value.PluginDirectory;
    public static IReadOnlyList<string> PluginStatusMessages => RuntimeLazy.Value.StatusMessages;

    public static IReadOnlyList<LoadedPluginInfo> GetPlugins()
        => RuntimeLazy.Value.Plugins.Select(plugin => new LoadedPluginInfo(
            plugin.Plugin.Id,
            plugin.Plugin.DisplayName,
            plugin.Plugin.Version,
            plugin.Plugin.GetType().Assembly.GetName().Name ?? string.Empty)).ToList();
}
