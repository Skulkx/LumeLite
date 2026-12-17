using LumeLite.Core.Plugins;
using LumeLite.Plugins.Parsers;

namespace LumeLite.Plugins.ParserCsv;

public sealed class ParserCsvPlugin : ILogViewerPlugin
{
    public string Id => "parser-csv";
    public string DisplayName => "CSV and ETW CSV parsers";
    public string Version => "1.0.0";

    public void Initialize(IPluginHost host)
    {
        host.AddParser(new EtwCsvParser());
        host.AddParser(new CsvAutoParser());
    }

    public void Shutdown()
    {
    }
}