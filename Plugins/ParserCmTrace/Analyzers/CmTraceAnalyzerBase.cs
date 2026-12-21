using System.IO;
using LumeLite.Core.Analyzers;
using LumeLite.Core.Interfaces;
using LumeLite.Core.Models;
using LumeLite.Core.Storage;

namespace LumeLite.Plugins.Analyzers;

/// <summary>
/// Shared base for analyzers that belong to the CMTrace parser plugin. It gates each record
/// to slices parsed by <c>CMTrace</c> so a mixed session (for example CMTrace next to
/// Logcat or plain text) never feeds foreign rows into ConfigMgr/Intune heuristics.
/// </summary>
public abstract class CmTraceAnalyzerBase : ISpecificRecordAnalyzer
{
    public const string ParserName = "CMTrace";

    private LogFileSlice? _lastSlice;
    private bool _lastVerdict;

    private readonly Dictionary<int, CmTraceLogKind> _kindBySlice = new();
    private readonly Dictionary<int, string> _fileStemBySlice = new();
    private readonly Dictionary<int, Dictionary<string, int>> _componentIdsBySlice = new();

    public abstract string Name { get; }

    public abstract void OnRecord(in LogRecord rec, ReadOnlySpan<byte> raw,
                                  ReadOnlySpan<byte> message, LogScanContext ctx, int orderIndex);

    public abstract IEnumerable<AnalysisResult> Finish();

    /// <summary>True when the record at <paramref name="orderIndex"/> came from a CMTrace slice.</summary>
    protected bool IsCmTrace(LogScanContext ctx, int orderIndex)
    {
        var slice = ctx.SliceAt(orderIndex);
        if (!ReferenceEquals(slice, _lastSlice))
        {
            _lastSlice = slice;
            _lastVerdict = string.Equals(slice.ParserName, ParserName, StringComparison.Ordinal);
        }
        return _lastVerdict;
    }

    /// <summary>Classifies the source file once per slice.</summary>
    protected CmTraceLogKind KindAt(LogScanContext ctx, int orderIndex)
    {
        var slice = ctx.SliceAt(orderIndex);
        if (!_kindBySlice.TryGetValue(slice.SliceIndex, out CmTraceLogKind kind))
        {
            kind = CmTraceLogClassifier.Classify(slice.FilePath);
            _kindBySlice[slice.SliceIndex] = kind;
        }
        return kind;
    }

    /// <summary>File name without directory and extension, cached once per slice.</summary>
    protected string FileStemAt(LogScanContext ctx, int orderIndex)
    {
        var slice = ctx.SliceAt(orderIndex);
        if (!_fileStemBySlice.TryGetValue(slice.SliceIndex, out string? stem))
        {
            stem = Path.GetFileNameWithoutExtension(slice.FilePath);
            _fileStemBySlice[slice.SliceIndex] = stem;
        }
        return stem;
    }

    /// <summary>
    /// Exact component match without allocating a string per record. Resolved once per slice
    /// and component name; CMTrace component names are case-sensitive.
    /// </summary>
    protected bool ComponentIs(LogScanContext ctx, int orderIndex, in LogRecord rec, string component)
    {
        var slice = ctx.SliceAt(orderIndex);
        if (!_componentIdsBySlice.TryGetValue(slice.SliceIndex, out var byName))
            _componentIdsBySlice[slice.SliceIndex] = byName =
                new Dictionary<string, int>(StringComparer.Ordinal);

        if (!byName.TryGetValue(component, out int id))
        {
            id = -1;
            for (int i = 0; i < slice.Strings.Count; i++)
            {
                if (string.Equals(slice.Strings.GetString(i), component, StringComparison.Ordinal))
                {
                    id = i;
                    break;
                }
            }
            byName[component] = id;
        }

        return id >= 0 && rec.CategoryId == id;
    }

    /// <summary>The component string of a record (for findings and message context).</summary>
    protected string ComponentOf(LogScanContext ctx, int orderIndex, in LogRecord rec)
    {
        var slice = ctx.SliceAt(orderIndex);
        return (uint)rec.CategoryId < (uint)slice.Strings.Count
            ? slice.Strings.GetString(rec.CategoryId)
            : string.Empty;
    }

    protected AnalysisResult Finding(string title, string description, string? fix,
                                     LogLevel severity, SignalCounter counter)
        => AnalyzerFinding.FromCounter(Name, title, description, fix, severity, counter);

    protected AnalysisResult Finding(string title, string description, string? fix,
                                     LogLevel severity, IEnumerable<long>? relatedIds = null)
        => AnalyzerFinding.Create(Name, title, description, fix, severity, relatedIds);

    /// <summary>
    /// Fast byte prefilter that still lets messages held in the overflow table through: those
    /// are not part of <paramref name="raw"/>, so the caller decodes the message only then.
    /// </summary>
    protected static bool RawOrOverflowMayContain(in LogRecord rec, ReadOnlySpan<byte> raw,
                                                  ReadOnlySpan<AsciiPattern> needles)
    {
        foreach (ref readonly AsciiPattern needle in needles)
            if (needle.ContainsIn(raw)) return true;

        return ((LogRecordFlags)rec.Flags & LogRecordFlags.MsgInOverflow) != 0;
    }

    protected static bool ContainsAny(string text, string[] phrases)
    {
        foreach (string phrase in phrases)
            if (text.Contains(phrase, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    protected static bool ContainsIgnoreCase(string text, string value)
        => text.Contains(value, StringComparison.OrdinalIgnoreCase);

    /// <summary>Single-line, length-capped message text for finding descriptions.</summary>
    protected static string Truncate(string text, int maxLength)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;

        string singleLine = text.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return singleLine.Length <= maxLength ? singleLine : singleLine[..maxLength] + "…";
    }

    protected static string FormatDuration(TimeSpan duration)
    {
        if (duration.TotalHours >= 1)
            return $"{(int)duration.TotalHours}h {duration.Minutes}m";
        return duration.TotalMinutes >= 1
            ? $"{duration.Minutes}m {duration.Seconds:00}s"
            : $"{duration.Seconds}s";
    }
}
