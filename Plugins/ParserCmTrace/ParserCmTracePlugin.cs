using LumeLite.Core.Plugins;
using LumeLite.Plugins.Parsers;

namespace LumeLite.Plugins.ParserCmTrace;

public sealed class ParserCmTracePlugin : ILogViewerPlugin
{
    public string Id => "parser-cm-trace";
    public string DisplayName => "CMTrace parser";
    public string Version => "1.0.0";

    public void Initialize(IPluginHost host)
    {
        host.AddParser(new CmTraceLogParser());
    }

    public void Shutdown()
    {
    }
}