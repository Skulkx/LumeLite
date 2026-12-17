using LumeLite.Core.Plugins;
using LumeLite.Plugins.Parsers;

namespace LumeLite.Plugins.ParserLinuxLogs;

public sealed class ParserLinuxLogsPlugin : ILogViewerPlugin
{
    public string Id => "parser-linux-logs";
    public string DisplayName => "Linux system log parsers";
    public string Version => "1.0.0";

    public void Initialize(IPluginHost host)
    {
        host.AddParser(new SyslogParser());
        host.AddParser(new JournaldParser());
    }

    public void Shutdown()
    {
    }
}