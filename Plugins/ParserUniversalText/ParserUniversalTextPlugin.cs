using LumeLite.Core.Plugins;
using LumeLite.Plugins.Parsers;

namespace LumeLite.Plugins.ParserUniversalText;

public sealed class ParserUniversalTextPlugin : ILogViewerPlugin
{
    public string Id => "parser-universal-text";
    public string DisplayName => "Universal Text fallback parser";
    public string Version => "1.0.0";

    public void Initialize(IPluginHost host)
    {
        host.AddParser(new UniversalTextLogParser());
    }

    public void Shutdown()
    {
    }
}