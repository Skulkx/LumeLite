using LumeLite.Core.Analyzers;
using LumeLite.Core.Models;
using LumeLite.Core.Storage;
using LumeLite.Plugins.Parsers;

namespace LumeLite.Plugins.Analyzers;

/// <summary>
/// Godot runtime health beyond script diagnostics: crashes with C++/GDScript backtraces,
/// leaked objects/RIDs at exit, missing resources and ordinary engine errors/warnings.
/// </summary>
public sealed class GodotRuntimeAnalyzer : GodotAnalyzerBase
{
    public override string Name => "Godot Runtime";

    private readonly SignalCounter _crashes = new("Crashes");
    private readonly SignalCounter _leaks = new("Exit Leaks");
    private readonly SignalCounter _missingResources = new("Missing Resources");
    private readonly SignalCounter _engineErrors = new("Engine Errors");
    private readonly SignalCounter _engineWarnings = new("Engine Warnings");

    private readonly Dictionary<string, int> _missingPaths = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _errorLocations = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _warningLocations = new(StringComparer.Ordinal);

    public override void OnRecord(in LogRecord rec, ReadOnlySpan<byte> raw,
                                  ReadOnlySpan<byte> message, LogScanContext ctx, int orderIndex)
    {
        if (!IsGodot(ctx, orderIndex)) return;

        long id = ctx.RowRefAt(orderIndex);
        var header = GodotLogSyntax.Content(GodotLogSyntax.FirstLine(raw));
        var level = (LogLevel)rec.Level;
        bool errorLevel = level is LogLevel.Error or LogLevel.Critical;
        bool warningOrError = errorLevel || level == LogLevel.Warning;
        bool scriptOrShader =
            IsScriptErrorHeader(header) ||
            IsScriptWarningHeader(header) ||
            IsShaderErrorHeader(header) ||
            IsShaderWarningHeader(header);

        if (level == LogLevel.Critical ||
            errorLevel && (GodotLogSyntax.ContainsNoCase(raw, "Program crashed"u8) ||
                           raw.IndexOf("handle_crash:"u8) >= 0 ||
                           raw.IndexOf("CrashHandlerException:"u8) >= 0))
        {
            _crashes.Record(in rec, id);
            return;
        }

        if (warningOrError && IsLeak(raw))
        {
            _leaks.Record(in rec, id);
            return;
        }

        if (scriptOrShader) return;

        if (!warningOrError) return;

        string? resource = ResourcePath(raw);
        if (resource is not null && IsResourceFailure(raw))
        {
            _missingResources.Record(in rec, id);
            BumpLocation(_missingPaths, resource);
            return;
        }

        if (level == LogLevel.Warning)
        {
            _engineWarnings.Record(in rec, id);
            BumpLocation(_warningLocations, LocationOf(raw) ?? "no location");
        }
        else
        {
            _engineErrors.Record(in rec, id);
            BumpLocation(_errorLocations, LocationOf(raw) ?? "no location");
        }
    }

    private static bool IsLeak(ReadOnlySpan<byte> raw)
        => GodotLogSyntax.ContainsNoCase(raw, "leaked at exit"u8) ||
           GodotLogSyntax.ContainsNoCase(raw, "still in use at exit"u8) ||
           GodotLogSyntax.ContainsNoCase(raw, "was leaked"u8) ||
           GodotLogSyntax.ContainsNoCase(raw, "were leaked"u8) ||
           GodotLogSyntax.ContainsNoCase(raw, "still exist"u8);

    private static bool IsResourceFailure(ReadOnlySpan<byte> raw)
    {
        return GodotLogSyntax.ContainsNoCase(raw, "Failed loading resource"u8) ||
               GodotLogSyntax.ContainsNoCase(raw, "No loader found for resource"u8) ||
               GodotLogSyntax.ContainsNoCase(raw, "Resource file not found"u8) ||
               GodotLogSyntax.ContainsNoCase(raw, "Can't open file"u8) ||
               GodotLogSyntax.ContainsNoCase(raw, "Cannot open file"u8) ||
               GodotLogSyntax.ContainsNoCase(raw, "Failed to load resource"u8) ||
               GodotLogSyntax.ContainsNoCase(raw, "Error loading resource"u8) ||
               GodotLogSyntax.ContainsNoCase(raw, "Failed loading scene"u8) ||
               GodotLogSyntax.ContainsNoCase(raw, "Can't load resource"u8) ||
               GodotLogSyntax.ContainsNoCase(raw, "not found"u8);
    }

    public override IEnumerable<AnalysisResult> Finish() => Materialize();

    private List<AnalysisResult> Materialize()
    {
        var results = new List<AnalysisResult>();

        if (_crashes.Any)
        {
            results.Add(Create(
                $"Godot Crash ({_crashes.Count}x)",
                $"Godot crashed {_crashes.Count} time(s). First crash {_crashes.FirstOccurrenceText}.",
                "Reproduce with debug symbols and attach the full C++/GDScript backtrace; check native extensions and recent scene or physics changes.",
                LogLevel.Critical, _crashes));
        }

        if (_leaks.Any)
            results.Add(Finding(
                "Resource Leaks at Exit",
                $"Godot reported {_leaks.Count} leaked object/resource notice(s) at exit.",
                "Free RIDs, release RefCounted resources and remove nodes from the tree; run once with --verbose to identify the leaked instances.",
                LogLevel.Warning, _leaks));

        if (_missingResources.Any)
            results.Add(Create(
                $"Missing Resources ({_missingResources.Count}x)",
                $"{_missingResources.Count} resource load failure(s). Affected: {TopLocations(_missingPaths, 5)}.",
                "Verify the res:// paths, import the assets in the editor and ensure exported builds include the referenced files.",
                LogLevel.Warning, _missingResources));

        if (_engineErrors.Any)
            results.Add(Create(
                $"Engine Errors ({_engineErrors.Count}x)",
                $"{_engineErrors.Count} engine error(s) without a script/shader classification. " +
                $"Most frequent: {TopLocations(_errorLocations)}.",
                "Review the linked errors and their at: locations; they usually indicate invalid engine state or arguments.",
                LogLevel.Error, _engineErrors));

        if (_engineWarnings.Any)
            results.Add(Create(
                $"Engine Warnings ({_engineWarnings.Count}x)",
                $"{_engineWarnings.Count} engine warning(s). Most frequent: {TopLocations(_warningLocations)}.",
                "Review the linked warnings; they often precede an error later in the same subsystem.",
                LogLevel.Warning, _engineWarnings));

        return results;
    }

    private AnalysisResult Create(string title, string description, string fix,
                                  LogLevel severity, SignalCounter counter)
        => AnalyzerFinding.Create(Name, title, description, fix, severity, counter.Ids);
}
