using LumeLite.Core.Plugins;
using LumeLite.Plugins.Parsers;

namespace LumeLite.Plugins.ParserWindowsLogs;

public sealed class ParserWindowsLogsPlugin : ILogViewerPlugin
{
    public string Id => "parser-windows-logs";
    public string DisplayName => "Windows log parsers";
    public string Version => "1.0.0";

    public void Initialize(IPluginHost host)
    {
        host.AddParser(new EvtxLogParser());
        host.AddParser(new SqlServerLogParser());
        host.AddParser(new WindowsEventLogParser());
    }

    public void Shutdown()
    {
    }
}