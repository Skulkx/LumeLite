using LumeLite.Core.Analyzers;
using LumeLite.Core.Interfaces;
using LumeLite.Core.Models;
using LumeLite.Core.Storage;
using LumeLite.Plugins.Parsers;

namespace LumeLite.Plugins.Analyzers;

/// <summary>
/// Shared base for the format-bound Godot analyzers. Like the CMTrace and Android analyzers,
/// each one only evaluates slices whose parser is exactly <c>Godot Engine</c>; in a mixed
/// session it never mistakes another format's text for Godot diagnostics.
/// </summary>
public abstract class GodotAnalyzerBase : ISpecificRecordAnalyzer
{
    public const string GodotParserName = "Godot Engine";
    private const int MaxTrackedLocations = 128;

    private LogFileSlice? _lastSlice;
    private bool _lastVerdict;

    public abstract string Name { get; }
    public abstract void OnRecord(in LogRecord rec, ReadOnlySpan<byte> raw,
                                  ReadOnlySpan<byte> message, LogScanContext ctx, int orderIndex);
    public abstract IEnumerable<AnalysisResult> Finish();

    protected bool IsGodot(LogScanContext ctx, int orderIndex)
    {
        var slice = ctx.SliceAt(orderIndex);
        if (!ReferenceEquals(slice, _lastSlice))
        {
            _lastSlice = slice;
            _lastVerdict = string.Equals(slice.ParserName, GodotParserName, StringComparison.Ordinal);
        }
        return _lastVerdict;
    }

    protected static bool IsScriptErrorHeader(ReadOnlySpan<byte> header)
        => header.StartsWith("SCRIPT ERROR:"u8) || header.StartsWith("USER SCRIPT ERROR:"u8);

    protected static bool IsScriptWarningHeader(ReadOnlySpan<byte> header)
        => header.StartsWith("SCRIPT WARNING:"u8) || header.StartsWith("USER SCRIPT WARNING:"u8);

    protected static bool IsShaderErrorHeader(ReadOnlySpan<byte> header)
        => header.StartsWith("SHADER ERROR:"u8);

    protected static bool IsShaderWarningHeader(ReadOnlySpan<byte> header)
        => header.StartsWith("SHADER WARNING:"u8);

    protected AnalysisResult Finding(string title, string description, string? fix,
                                     LogLevel severity, SignalCounter counter)
        => AnalyzerFinding.FromCounter(Name, title, description, fix, severity, counter);

    /// <summary>Counts locations without letting an adversarial log grow a dictionary without bound.</summary>
    protected static void BumpLocation(Dictionary<string, int> counts, string key)
    {
        if (counts.TryGetValue(key, out int n)) counts[key] = n + 1;
        else if (counts.Count < MaxTrackedLocations) counts[key] = 1;
    }

    protected static string TopLocations(Dictionary<string, int> counts, int take = 3)
    {
        return string.Join(", ", counts
            .OrderByDescending(p => p.Value)
            .ThenBy(p => p.Key, StringComparer.Ordinal)
            .Take(take)
            .Select(p => p.Value > 1 ? $"{p.Key} ({p.Value}x)" : p.Key));
    }

    protected static string? LocationOf(ReadOnlySpan<byte> raw)
    {
        int at = raw.IndexOf("at: "u8);
        if (at >= 0)
        {
            int open = raw[at..].IndexOf((byte)'(');
            if (open >= 0)
            {
                int openAbs = at + open;
                int close = raw[(openAbs + 1)..].IndexOf((byte)')');
                if (close >= 0)
                {
                    var inside = raw.Slice(openAbs + 1, close);
                    inside = Trim(inside);
                    if (inside.Length > 0) return System.Text.Encoding.UTF8.GetString(inside);
                }
            }
        }

        var resource = ResourcePath(raw);
        return resource;
    }

    protected static string? ResourcePath(ReadOnlySpan<byte> raw)
    {
        int res = raw.IndexOf("res://"u8);
        int user = raw.IndexOf("user://"u8);
        int idx = res < 0 ? user : user < 0 ? res : Math.Min(res, user);
        if (idx < 0) return null;

        int end = idx;
        while (end < raw.Length)
        {
            byte b = raw[end];
            if (b == (byte)' ' || b == (byte)'\t' || b == (byte)'\r' || b == (byte)'\n' ||
                b == (byte)')' || b == (byte)']' || b == (byte)',' || b == (byte)'\'' ||
                b == (byte)'"') break;
            end++;
        }
        while (end > idx && (raw[end - 1] == (byte)'.' || raw[end - 1] == (byte)';' ||
                             raw[end - 1] == (byte)':'))
            end--;
        return end > idx ? System.Text.Encoding.UTF8.GetString(raw[idx..end]) : null;
    }

    private static ReadOnlySpan<byte> Trim(ReadOnlySpan<byte> s)
    {
        int a = 0, b = s.Length;
        while (a < b && (s[a] == (byte)' ' || s[a] == (byte)'\t')) a++;
        while (b > a && (s[b - 1] == (byte)' ' || s[b - 1] == (byte)'\t')) b--;
        return s[a..b];
    }

    protected static string FirstLineText(ReadOnlySpan<byte> raw)
    {
        var line = GodotLogSyntax.Content(GodotLogSyntax.FirstLine(raw));
        return System.Text.Encoding.UTF8.GetString(line);
    }
}
