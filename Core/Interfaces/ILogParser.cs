using LumeLite.Core.Models;

namespace LumeLite.Core.Interfaces;

/// <summary>
/// Implement this interface to add a new log format parser.
/// Ship it in a plugin assembly and register it through <c>IPluginHost.AddParser</c>.
/// </summary>
public interface ILogParser
{
    string Name { get; }
    string Description { get; }
    IEnumerable<string> SupportedExtensions { get; }

    /// <summary>
    /// Specificity ranking used by <see cref="IParserRegistry"/>: higher values are tried first.
    /// Specific formats carry a positive priority; the universal fallback stays at zero.
    /// </summary>
    int Priority => 0;

    /// <summary>
    /// Determines if this parser can handle the given file by inspecting the first few lines.
    /// For binary parsers (RequiresFilePath=true) this is extension-based only — CanParse always returns true.
    /// </summary>
    bool CanParse(string[] firstLines);

    IEnumerable<LogEntry> Parse(IEnumerable<string> lines, string sourceFile);

    /// <summary>
    /// True for binary / API-based parsers (.evtx) that cannot be read as text lines.
    /// LogService will call ParseFile() instead of Parse() for these parsers.
    /// </summary>
    bool RequiresFilePath => false;

    /// <summary>
    /// Override in binary parsers. Default is empty — only called when RequiresFilePath is true.
    /// </summary>
    IEnumerable<LogEntry> ParseFile(string filePath) => [];

    /// <summary>
    /// Hook für Formate, die Kontext aus der Datei selbst brauchen, den ihre Zeilen nicht
    /// tragen. Der Default gibt die Instanz zurück; bisher nutzt nur <c>LogcatParser</c> ihn,
    /// um aus der Änderungszeit den Referenzzeitpunkt für das fehlende Jahr abzuleiten.
    /// <para>
    /// Der Rückgabewert muss unveränderlich sein: <c>SliceIndexer</c> parst Blöcke parallel,
    /// ein mutierbares Feld am DI-Singleton wäre ein Wettlauf.
    /// </para>
    /// </summary>
    ILogParser ForFile(string filePath) => this;
}

/// <summary>
/// Implement this interface to add a new log analyzer.
/// Register it in App.xaml.cs via DI.
/// </summary>
public interface ILogAnalyzer
{
    string Name { get; }
    string Description { get; }

    IEnumerable<AnalysisResult> Analyze(IReadOnlyList<LogEntry> entries);
}

/// <summary>
/// Service to manage all registered parsers.
/// </summary>
public interface IParserRegistry
{
    IReadOnlyList<ILogParser> Parsers { get; }
    ILogParser GetBestParser(string filePath, string[] firstLines);
    ILogParser GetParserByName(string name);

    /// <summary>Adds a parser contributed by a plugin; duplicate names are ignored.</summary>
    void Register(ILogParser parser);
}

/// <summary>
/// Service to manage all registered analyzers.
/// </summary>
public interface IAnalyzerRegistry
{
    /// <summary>
    /// Der alte, auf <see cref="LogEntry"/> arbeitende Vertrag. Bleibt bestehen, weil TUI und
    /// PowerShell ihn referenzieren; seit Etappe 2 implementiert ihn keine Klasse mehr.
    /// </summary>
    IReadOnlyList<ILogAnalyzer> Analyzers { get; }

    /// <summary>
    /// Factories, weil ein <see cref="IRecordAnalyzer"/> über einen Lauf zustandsbehaftet ist
    /// und je Lauf neu erzeugt werden muss.
    /// </summary>
    IReadOnlyList<Func<IRecordAnalyzer>> RecordAnalyzers { get; }

    /// <summary>Registers an analyzer factory contributed by a plugin.</summary>
    void Register(Func<IRecordAnalyzer> factory);
}
