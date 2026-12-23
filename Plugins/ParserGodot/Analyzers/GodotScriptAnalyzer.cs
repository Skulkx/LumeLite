using LumeLite.Core.Analyzers;
using LumeLite.Core.Models;
using LumeLite.Core.Storage;
using LumeLite.Plugins.Parsers;

namespace LumeLite.Plugins.Analyzers;

/// <summary>
/// Evaluates Godot's script and shader diagnostics. Parse errors, runtime script errors,
/// shader errors and script warnings are kept separate because each has a different fix;
/// locations are extracted from the attached <c>at: function (file:line)</c> line.
/// </summary>
public sealed class GodotScriptAnalyzer : GodotAnalyzerBase
{
    public override string Name => "Godot Script";

    private readonly SignalCounter _parseErrors = new("Parse Errors");
    private readonly SignalCounter _runtimeErrors = new("Runtime Script Errors");
    private readonly SignalCounter _shaderErrors = new("Shader Errors");
    private readonly SignalCounter _scriptWarnings = new("Script Warnings");

    private readonly Dictionary<string, int> _parseLocations = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _runtimeLocations = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _shaderLocations = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _warningLocations = new(StringComparer.Ordinal);

    public override void OnRecord(in LogRecord rec, ReadOnlySpan<byte> raw,
                                  ReadOnlySpan<byte> message, LogScanContext ctx, int orderIndex)
    {
        if (!IsGodot(ctx, orderIndex)) return;

        var header = GodotLogSyntax.Content(GodotLogSyntax.FirstLine(raw));
        long id = ctx.RowRefAt(orderIndex);

        if (IsShaderErrorHeader(header))
        {
            _shaderErrors.Record(in rec, id);
            BumpLocation(_shaderLocations, LocationOf(raw) ?? "unknown location");
            return;
        }

        if (IsScriptErrorHeader(header))
        {
            string location = LocationOf(raw) ?? "unknown location";
            if (GodotLogSyntax.ContainsNoCase(message, "parse error"u8) ||
                GodotLogSyntax.ContainsNoCase(message, "parser error"u8) ||
                GodotLogSyntax.ContainsNoCase(message, "compile error"u8))
            {
                _parseErrors.Record(in rec, id);
                BumpLocation(_parseLocations, location);
            }
            else
            {
                _runtimeErrors.Record(in rec, id);
                BumpLocation(_runtimeLocations, location);
            }
            return;
        }

        if (IsScriptWarningHeader(header))
        {
            _scriptWarnings.Record(in rec, id);
            BumpLocation(_warningLocations, LocationOf(raw) ?? "unknown location");
        }
    }

    public override IEnumerable<AnalysisResult> Finish() => Materialize();

    private List<AnalysisResult> Materialize()
    {
        var results = new List<AnalysisResult>();

        if (_parseErrors.Any)
            results.Add(Finding(
                "GDScript Parse Errors",
                $"{_parseErrors.Count} script(s) failed to parse. Locations: {TopLocations(_parseLocations)}.",
                "Fix the reported syntax or type error in the linked scripts before running the project.",
                LogLevel.Error, _parseErrors));

        if (_runtimeErrors.Any)
            results.Add(Finding(
                "Runtime Script Errors",
                $"{_runtimeErrors.Count} runtime script error(s). Most frequent: {TopLocations(_runtimeLocations)}.",
                "Open the linked scripts at the reported lines and guard null references, missing methods and invalid property accesses.",
                LogLevel.Error, _runtimeErrors));

        if (_shaderErrors.Any)
            results.Add(Finding(
                "Shader Errors",
                $"{_shaderErrors.Count} shader error(s). Locations: {TopLocations(_shaderLocations)}.",
                "Check the shader uniform names, syntax and renderer compatibility at the reported locations.",
                LogLevel.Error, _shaderErrors));

        if (_scriptWarnings.Any)
            results.Add(Finding(
                "Script Warnings",
                $"{_scriptWarnings.Count} script warning(s). Locations: {TopLocations(_warningLocations)}.",
                "Review the linked scripts; GDScript warnings often point at unreachable code, unused values or implicit conversions.",
                LogLevel.Warning, _scriptWarnings));

        return results;
    }
}
