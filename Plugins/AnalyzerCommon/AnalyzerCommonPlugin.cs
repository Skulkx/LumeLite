using LumeLite.Core.Plugins;
using LumeLite.Plugins.Analyzers;

namespace LumeLite.Plugins.AnalyzerCommon;

public sealed class AnalyzerCommonPlugin : ILogViewerPlugin
{
    public string Id => "analyzers-common";
    public string DisplayName => "General analyzers";
    public string Version => "1.0.0";

    public void Initialize(IPluginHost host)
    {
        host.AddRecordAnalyzer(() => new KnownErrorPatternAnalyzer());
        host.AddRecordAnalyzer(() => new RepeatedMessageAnalyzer());
        host.AddRecordAnalyzer(() => new LogProfileAnalyzer());
    }

    public void Shutdown()
    {
    }
}
