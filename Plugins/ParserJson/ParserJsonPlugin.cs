using LumeLite.Core.Plugins;
using LumeLite.Plugins.Parsers;

namespace LumeLite.Plugins.ParserJson;

public sealed class ParserJsonPlugin : ILogViewerPlugin
{
    public string Id => "parser-json";
    public string DisplayName => "JSON log parsers";
    public string Version => "1.0.0";

    public void Initialize(IPluginHost host)
    {
        host.AddParser(new DockerJsonParser());
        host.AddParser(new JsonLinesParser());
    }

    public void Shutdown()
    {
    }
}