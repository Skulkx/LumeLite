using System.Collections.ObjectModel;
using LumeLite.Core.Interfaces;

namespace LumeLite.Core.Plugins;

/// <summary>
/// Connects loaded plugins to the running shell. WPF, TUI and tests each construct one with
/// their own service provider and callbacks; the host itself knows nothing about a shell.
/// </summary>
public sealed class PluginHost : IPluginHost
{
    private readonly Action<string> _setStatus;
    private readonly Action         _metricDataChanged;

    public PluginHost(IServiceProvider services, Action<string> setStatus, Action metricDataChanged)
    {
        Services           = services;
        _setStatus         = setStatus;
        _metricDataChanged = metricDataChanged;
    }

    public IServiceProvider Services { get; }

    /// <summary>Toolbar entries contributed by plugins, in load order.</summary>
    public ObservableCollection<IPluginToolbarItem> ToolbarItems { get; } = new();

    public void AddToolbarItem(IPluginToolbarItem item) => ToolbarItems.Add(item);

    public void AddParser(ILogParser parser)
    {
        if (Services.GetService(typeof(IParserRegistry)) is not IParserRegistry registry)
            throw new InvalidOperationException("IParserRegistry is not registered.");
        registry.Register(parser);
    }

    public void AddRecordAnalyzer(Func<IRecordAnalyzer> factory)
    {
        if (Services.GetService(typeof(IAnalyzerRegistry)) is not IAnalyzerRegistry registry)
            throw new InvalidOperationException("IAnalyzerRegistry is not registered.");
        registry.Register(factory);
    }

    public void SetStatus(string text) => _setStatus(text);

    public void NotifyMetricDataChanged() => _metricDataChanged();
}
