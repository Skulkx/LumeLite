using LumeLite.Core.Plugins;
using LumeLite.Plugins.Analyzers;
using LumeLite.Plugins.Parsers;

namespace LumeLite.Plugins.ParserGodot;

public sealed class ParserGodotPlugin : ILogViewerPlugin
{
    public string Id => "parser-godot";
    public string DisplayName => "Godot Engine parser and analyzers";
    public string Version => "1.0.0";

    public void Initialize(IPluginHost host)
    {
        host.AddParser(new GodotLogParser());
        host.AddRecordAnalyzer(() => new GodotScriptAnalyzer());
        host.AddRecordAnalyzer(() => new GodotRuntimeAnalyzer());
        host.AddRecordAnalyzer(() => new GodotPerformanceAnalyzer());
    }

    public void Shutdown()
    {
    }
}
