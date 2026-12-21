using LumeLite.Core.Plugins;
using LumeLite.Plugins.Analyzers;
using LumeLite.Plugins.Parsers;

namespace LumeLite.Plugins.ParserCmTrace;

public sealed class ParserCmTracePlugin : ILogViewerPlugin
{
    public string Id => "parser-cm-trace";
    public string DisplayName => "CMTrace parser and ConfigMgr analyzers";
    public string Version => "1.0.0";

    public void Initialize(IPluginHost host)
    {
        host.AddParser(new CmTraceLogParser());
        host.AddRecordAnalyzer(() => new TaskSequenceFailureAnalyzer());
        host.AddRecordAnalyzer(() => new ContentDeliveryAnalyzer());
        host.AddRecordAnalyzer(() => new PolicyLocationAnalyzer());
        host.AddRecordAnalyzer(() => new TaskSequenceStallAnalyzer());
        host.AddRecordAnalyzer(() => new IntuneAppResultAnalyzer());
        host.AddRecordAnalyzer(() => new IntuneScriptAnalyzer());
        host.AddRecordAnalyzer(() => new IntuneContentDownloadAnalyzer());
        host.AddRecordAnalyzer(() => new IntuneAgentHealthAnalyzer());
    }

    public void Shutdown()
    {
    }
}