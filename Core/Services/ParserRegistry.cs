using LumeLite.Core.Interfaces;

namespace LumeLite.Core.Services;

public class ParserRegistry : IParserRegistry
{
    private readonly object _gate = new();
    private readonly List<ILogParser> _parsers;
    private IReadOnlyList<ILogParser> _snapshot;

    public ParserRegistry(IEnumerable<ILogParser> parsers)
    {
        _parsers = parsers.ToList();
        SortParsers();
        _snapshot = _parsers.ToArray();
    }

    public IReadOnlyList<ILogParser> Parsers
    {
        get
        {
            lock (_gate) return _snapshot;
        }
    }

    public void Register(ILogParser parser)
    {
        lock (_gate)
        {
            if (_parsers.Any(p => string.Equals(p.Name, parser.Name, StringComparison.OrdinalIgnoreCase)))
                return;
            _parsers.Add(parser);
            SortParsers();
            _snapshot = _parsers.ToArray();
        }
    }

    private void SortParsers()
        => _parsers.Sort((a, b) =>
        {
            int priority = b.Priority.CompareTo(a.Priority);
            return priority != 0
                ? priority
                : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
        });

    public ILogParser GetBestParser(string filePath, string[] firstLines)
    {
        IReadOnlyList<ILogParser> parsers = Parsers;
        var ext = Path.GetExtension(filePath).ToLowerInvariant();

        // Binary parsers: match by extension only — CanParse cannot work on binary data
        var binary = parsers.FirstOrDefault(
            p => p.RequiresFilePath && p.SupportedExtensions.Any(e => e == ext));
        if (binary != null) return binary;

        // Text parsers: extension match + CanParse check, in specificity order.
        foreach (var parser in parsers.Where(p => !p.RequiresFilePath && p.Name != "Universal Text"))
        {
            if (parser.SupportedExtensions.Any(e => e == ext) && parser.CanParse(firstLines))
                return parser;
        }

        return parsers.FirstOrDefault(p => p.Name == "Universal Text")
               ?? throw new InvalidOperationException(
                   $"No parser matched '{Path.GetFileName(filePath)}' and the 'Universal Text' parser plugin is not loaded.");
    }

    public ILogParser GetParserByName(string name)
    {
        IReadOnlyList<ILogParser> parsers = Parsers;
        return parsers.FirstOrDefault(p => p.Name == name)
               ?? parsers.FirstOrDefault(p => p.Name == "Universal Text")
               ?? throw new InvalidOperationException(
                   $"Parser '{name}' is not loaded and the 'Universal Text' fallback plugin is not loaded.");
    }
}

public class AnalyzerRegistry : IAnalyzerRegistry
{
    private readonly object _gate = new();
    private readonly List<ILogAnalyzer> _analyzers;
    private readonly List<Func<IRecordAnalyzer>> _recordAnalyzers;
    private IReadOnlyList<ILogAnalyzer> _analyzerSnapshot;
    private IReadOnlyList<Func<IRecordAnalyzer>> _recordAnalyzerSnapshot;

    /// <summary>
    /// <paramref name="recordAnalyzers"/> is optional so that TUI, PowerShell and the tests with
    /// their empty analyzer list continue to work unchanged (Spec Abschnitt 8).
    /// </summary>
    public AnalyzerRegistry(IEnumerable<ILogAnalyzer> analyzers,
                            IEnumerable<Func<IRecordAnalyzer>>? recordAnalyzers = null)
    {
        _analyzers       = analyzers.ToList();
        _recordAnalyzers = recordAnalyzers?.ToList() ?? [];
        _analyzerSnapshot       = _analyzers.ToArray();
        _recordAnalyzerSnapshot = _recordAnalyzers.ToArray();
    }

    public IReadOnlyList<ILogAnalyzer> Analyzers
    {
        get
        {
            lock (_gate) return _analyzerSnapshot;
        }
    }

    public IReadOnlyList<Func<IRecordAnalyzer>> RecordAnalyzers
    {
        get
        {
            lock (_gate) return _recordAnalyzerSnapshot;
        }
    }

    public void Register(Func<IRecordAnalyzer> factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        lock (_gate)
        {
            _recordAnalyzers.Add(factory);
            _recordAnalyzerSnapshot = _recordAnalyzers.ToArray();
        }
    }
}
