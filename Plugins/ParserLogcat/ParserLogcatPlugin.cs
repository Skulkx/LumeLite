using LumeLite.Core.Plugins;
using LumeLite.Plugins.Analyzers;
using LumeLite.Plugins.Parsers;

namespace LumeLite.Plugins.ParserLogcat;

public sealed class ParserLogcatPlugin : ILogViewerPlugin
{
    public string Id => "parser-logcat";
    public string DisplayName => "Android Logcat parser and analyzers";
    public string Version => "1.0.0";

    public void Initialize(IPluginHost host)
    {
        host.AddParser(new LogcatParser());
        host.AddRecordAnalyzer(() => new AndroidStabilityAnalyzer());
        host.AddRecordAnalyzer(() => new AndroidPerformanceAnalyzer());
        host.AddRecordAnalyzer(() => new AndroidSecurityAnalyzer());
        host.AddRecordAnalyzer(() => new AndroidResourceHealthAnalyzer());
        host.AddRecordAnalyzer(() => new AndroidBatteryAnalyzer());
    }

    public void Shutdown()
    {
    }
}