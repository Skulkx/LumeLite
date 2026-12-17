using LumeLite.Core.Plugins;
using LumeLite.Plugins.Parsers;

namespace LumeLite.Plugins.ParserLogcat;

public sealed class ParserLogcatPlugin : ILogViewerPlugin
{
    public string Id => "parser-logcat";
    public string DisplayName => "Android Logcat parser";
    public string Version => "1.0.0";

    public void Initialize(IPluginHost host)
    {
        host.AddParser(new LogcatParser());
    }

    public void Shutdown()
    {
    }
}