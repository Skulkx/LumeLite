using LumeLite.Core.Plugins;
using LumeLite.Plugins.Parsers;

namespace LumeLite.Plugins.ParserWeb;

public sealed class ParserWebPlugin : ILogViewerPlugin
{
    public string Id => "parser-web";
    public string DisplayName => "Web and log4net parsers";
    public string Version => "1.0.0";

    public void Initialize(IPluginHost host)
    {
        host.AddParser(new W3cExtendedLogParser());
        host.AddParser(new CombinedLogFormatParser());
        host.AddParser(new Log4NetParser());
    }

    public void Shutdown()
    {
    }
}