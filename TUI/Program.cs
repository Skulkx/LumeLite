using Microsoft.Extensions.DependencyInjection;
using LumeLite.Core.Composition;
using LumeLite.Core.Plugins;
using LumeLite.TUI;

var services = new ServiceCollection();
services.AddLogViewerCore();
services.AddSingleton<TuiWorkspace>();
services.AddSingleton<TuiApplication>();

using ServiceProvider provider = services.BuildServiceProvider();
var workspace = provider.GetRequiredService<TuiWorkspace>();
var pluginHost = new PluginHost(provider, workspace.SetStatusMessage, () => { });
IReadOnlyList<LoadedPlugin> plugins = PluginLoader.LoadAll(
    Path.Combine(AppContext.BaseDirectory, "plugins"), pluginHost);
try
{
    return provider.GetRequiredService<TuiApplication>().Run(args);
}
finally
{
    foreach (LoadedPlugin plugin in plugins.AsEnumerable().Reverse()) plugin.Dispose();
}
