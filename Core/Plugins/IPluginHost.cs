using LumeLite.Core.Interfaces;

namespace LumeLite.Core.Plugins;

/// <summary>
/// What the application offers to a plugin. Kept free of WPF types so the contract does not
/// tie plugins to a particular shell.
/// </summary>
public interface IPluginHost
{
    /// <summary>Core services (for example the <c>MetricStore</c>) the plugin may use.</summary>
    IServiceProvider Services { get; }

    /// <summary>Adds a button or toggle to the main toolbar.</summary>
    void AddToolbarItem(IPluginToolbarItem item);

    /// <summary>Registers a log parser; plugins can contribute one or several parsers.</summary>
    void AddParser(ILogParser parser);

    /// <summary>
    /// Registers a record analyzer factory. Plugins can contribute one or several analyzers;
    /// the factory is called once per analysis run so each run gets fresh state.
    /// </summary>
    void AddRecordAnalyzer(Func<IRecordAnalyzer> factory);

    /// <summary>Shows a short message in the status bar.</summary>
    void SetStatus(string text);

    /// <summary>
    /// Tells the shell that metric data changed outside the store's add/remove events - the
    /// live recorder calls this after every sample.
    /// </summary>
    void NotifyMetricDataChanged();
}
