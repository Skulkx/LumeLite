using LumeLite.Core.Interfaces;
using LumeLite.Plugins.Parsers;
using LumeLite.Core.Services;
using Xunit;

namespace LumeLite.Tests.Parsers;

/// <summary>
/// Regression: ParserRegistry nimmt den ERSTEN Parser, dessen Endung passt und dessen CanParse
/// zustimmt. Bei ".log" liegen laut WPF/App.xaml.cs:26-48 sieben Parser vor LogcatParser.
/// Beansprucht einer davon einen echten Dump, laedt er im falschen Format — und weil alle
/// Parser fuer unerkannte Zeilen einen Unknown-Record liefern, faellt das ohne Test nicht auf.
/// </summary>
public class LogcatParserRegistryTests
{
    private static readonly string SamplePath =
        Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..",
                     "samples", "real-S20fe-logcat.log");

    // Reihenfolge 1:1 aus WPF/App.xaml.cs:26-48 uebernommen. EvtxLogParser (RequiresFilePath
    // == true) faellt weg, der wird rein ueber die Dateiendung gewaehlt, nie ueber CanParse.
    private static ParserRegistry BuildRegistryInAppOrder() => new(new ILogParser[]
    {
        new EtwCsvParser(),
        new DockerJsonParser(),
        new JsonLinesParser(),
        new W3cExtendedLogParser(),
        new CombinedLogFormatParser(),
        new Log4NetParser(),
        new CsvAutoParser(),
        new LogcatParser(),
        new SqlServerLogParser(),
        new CmTraceLogParser(),
        new SyslogParser(),
        new JournaldParser(),
        new WindowsEventLogParser(),
        new UniversalTextLogParser(),
    });

    [Fact]
    public void RealDeviceDumpIsRecognisedAsLogcat()
    {
        if (!File.Exists(SamplePath)) return;   // Sample nicht ausgecheckt: still ueberspringen

        var firstLines = File.ReadLines(SamplePath).Take(10).ToArray();
        var parser     = BuildRegistryInAppOrder().GetBestParser(SamplePath, firstLines);

        Assert.Equal("Android Logcat", parser.Name);
    }
}
