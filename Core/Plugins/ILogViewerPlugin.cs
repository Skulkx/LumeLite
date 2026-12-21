namespace LumeLite.Core.Plugins;

/// <summary>
/// A feature that ships as its own assembly and is loaded from <c>plugins/&lt;Name&gt;/</c> at
/// startup. The host discovers plugins by this interface, so a plugin assembly must expose
/// exactly one public, parameterless implementation.
/// <para>
/// The contract is intentionally additive: a plugin can contribute a parser, record analyzer
/// factories, a toolbar item and use the host's services, metric refresh and status bar.
/// Further contribution points (panels, …) join <see cref="IPluginHost"/> later without
/// breaking plugins compiled against the current surface.
/// </para>
/// </summary>
public interface ILogViewerPlugin
{
    /// <summary>Stable identifier, e.g. <c>perfcounter-recorder</c>.</summary>
    string Id { get; }

    /// <summary>Human-readable name for diagnostics.</summary>
    string DisplayName { get; }

    /// <summary>Plugin version; defaults to 1.0.0 for plugins that do not version separately.</summary>
    string Version => "1.0.0";

    /// <summary>Called once on the UI thread after the host is ready.</summary>
    void Initialize(IPluginHost host);

    /// <summary>Called on shutdown; must stop timers and release resources.</summary>
    void Shutdown();
}
