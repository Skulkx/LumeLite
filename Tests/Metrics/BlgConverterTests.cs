using System.Text;
using LumeLite.Core.Metrics;
using Xunit;

namespace LumeLite.Tests.Metrics;

public class BlgConverterTests : IDisposable
{
    private readonly List<string> _temp = new();

    private string WriteFile(string content, string extension)
    {
        var p = Path.Combine(Path.GetTempPath(), $"mlv2-{Guid.NewGuid():N}{extension}");
        File.WriteAllText(p, content, new UTF8Encoding(false));
        _temp.Add(p);
        return p;
    }

    public void Dispose()
    {
        foreach (var p in _temp) { try { File.Delete(p); } catch { /* best effort */ } }
    }

    private const string Csv =
        "\"(PDH-CSV 4.0)\",\"\\\\PC\\Memory\\Available MBytes\"\n"
        + "\"08/03/2026 10:00:00.000\",\"2048\"\n";

    /// <summary>Writes the CSV relog would have produced, then reports success.</summary>
    private sealed class FakeRelog : IProcessRunner
    {
        private readonly string _csv;
        private readonly int _exitCode;
        private readonly string _stdErr;

        public string? LastFileName { get; private set; }
        public IReadOnlyList<string> LastArguments { get; private set; } = Array.Empty<string>();

        public FakeRelog(string csv, int exitCode = 0, string stdErr = "")
        { _csv = csv; _exitCode = exitCode; _stdErr = stdErr; }

        public (int ExitCode, string StdErr) Run(string fileName, IReadOnlyList<string> arguments)
        {
            LastFileName = fileName;
            LastArguments = arguments.ToArray();
            if (_exitCode == 0)
            {
                int at = Array.IndexOf(arguments.ToArray(), "-o");
                string outPath = arguments[at + 1];
                File.WriteAllText(outPath, _csv, new UTF8Encoding(false));
            }
            return (_exitCode, _stdErr);
        }
    }

    [Fact]
    public void OnlyBlgFilesAreClaimed()
    {
        var reader = new BlgMetricReader(new FakeRelog(Csv), new PdhCsvMetricReader());

        Assert.True(reader.CanRead(WriteFile("binary", ".blg")));
        Assert.False(reader.CanRead(WriteFile(Csv, ".csv")));
        Assert.False(reader.CanRead(@"C:\does-not-exist.blg"));
    }

    [Fact]
    public void AConvertedFileIsReadThroughTheCsvReader()
    {
        string blg = WriteFile("binary", ".blg");
        var reader = new BlgMetricReader(new FakeRelog(Csv), new PdhCsvMetricReader());

        var src = reader.TryRead(blg, out string? error);

        Assert.Null(error);
        Assert.NotNull(src);
        Assert.Single(src!.Series);
        Assert.Equal("Available MBytes", src.Series[0].Name);
        // The source keeps the .blg path, not the temp file — that is what the card shows
        // and what closing the source has to match on.
        Assert.Equal(blg, src.FilePath);
    }

    [Fact]
    public void RelogIsAskedForCsvOutputViaAbsoluteSystemPathAndArgumentList()
    {
        string blg = WriteFile("binary", ".blg");
        var runner = new FakeRelog(Csv);

        new BlgMetricReader(runner, new PdhCsvMetricReader()).TryRead(blg, out _);

        Assert.Equal(BlgMetricReader.RelogExecutablePath, runner.LastFileName);
        Assert.StartsWith(Environment.SystemDirectory, runner.LastFileName, StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith("relog.exe", runner.LastFileName, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(new[] { blg, "-f", "CSV", "-y", "-o" }, runner.LastArguments.Take(5).ToArray());
        Assert.EndsWith(".csv", runner.LastArguments[5]);
    }

    [Fact]
    public void AFailingRelogReportsItsStandardErrorAndLoadsNothing()
    {
        string blg = WriteFile("binary", ".blg");
        var reader = new BlgMetricReader(new FakeRelog(Csv, exitCode: 1, stdErr: "Error: Unable to open file."),
                                         new PdhCsvMetricReader());

        var src = reader.TryRead(blg, out string? error);

        Assert.Null(src);
        Assert.NotNull(error);
        Assert.Contains("Unable to open file", error);
    }

    [Fact]
    public void TheTemporaryFileIsTrackedAndCanBeDeleted()
    {
        string blg = WriteFile("binary", ".blg");
        var reader = new BlgMetricReader(new FakeRelog(Csv), new PdhCsvMetricReader());

        reader.TryRead(blg, out _);
        Assert.Single(reader.TempFiles);
        string temp = reader.TempFiles.First();
        Assert.True(File.Exists(temp));

        reader.DeleteTempFor(blg);

        Assert.Empty(reader.TempFiles);
        Assert.False(File.Exists(temp));
    }

    [Fact]
    public void DeletingATempFileForAnUnknownSourceIsHarmless()
    {
        var reader = new BlgMetricReader(new FakeRelog(Csv), new PdhCsvMetricReader());
        reader.DeleteTempFor(@"C:\never-loaded.blg");   // must not throw
        Assert.Empty(reader.TempFiles);
    }

    /// <summary>
    /// A4: DeleteTempFor only ran from CloseSource/CloseAllSources — plain window shutdown
    /// (MainWindow.Window_Closing) went through neither, so every .blg opened in a session left
    /// its relog output behind in %TEMP% forever. DeleteAllTemp is what the window-closing path
    /// calls instead, without needing to already know which paths were open.
    /// </summary>
    [Fact]
    public void DeleteAllTempRemovesEveryTrackedFileRegardlessOfSourcePath()
    {
        string blgA = WriteFile("binary", ".blg");
        string blgB = WriteFile("binary", ".blg");
        var reader = new BlgMetricReader(new FakeRelog(Csv), new PdhCsvMetricReader());
        reader.TryRead(blgA, out _);
        reader.TryRead(blgB, out _);
        Assert.Equal(2, reader.TempFiles.Count);
        var temps = reader.TempFiles.ToList();

        reader.DeleteAllTemp();

        Assert.Empty(reader.TempFiles);
        Assert.All(temps, t => Assert.False(File.Exists(t)));
    }

    [Fact]
    public void DeleteAllTempOnAReaderThatNeverReadAnythingIsHarmless()
    {
        var reader = new BlgMetricReader(new FakeRelog(Csv), new PdhCsvMetricReader());
        reader.DeleteAllTemp();   // must not throw
        Assert.Empty(reader.TempFiles);
    }

    [Fact]
    public void ReReadingTheSameBlgDoesNotOrphanThePreviousTempFile()
    {
        string blg = WriteFile("binary", ".blg");
        var reader = new BlgMetricReader(new FakeRelog(Csv), new PdhCsvMetricReader());

        reader.TryRead(blg, out _);
        string firstTemp = reader.TempFiles.Single();

        reader.TryRead(blg, out _);

        Assert.Single(reader.TempFiles);
        Assert.NotEqual(firstTemp, reader.TempFiles.Single());
        Assert.False(File.Exists(firstTemp));
    }
}

/// <summary>
/// Exercises the real process plumbing against cmd.exe rather than relog.exe: it ships with
/// every Windows install, starts instantly, and lets both the stdout/exit-code path and the
/// non-zero exit path be checked without a fake in front of Process.
/// </summary>
public class RelogProcessRunnerTests
{
    [Fact]
    public void ASuccessfulProcessReportsExitCodeZeroAndItsOutput()
    {
        var runner = new RelogProcessRunner();

        var (exitCode, stdErr) = runner.Run(
            Path.Combine(Environment.SystemDirectory, "cmd.exe"), ["/c", "echo hello"]);

        Assert.Equal(0, exitCode);
        // stderr is empty on success, so the fallback hands back stdout instead.
        Assert.Contains("hello", stdErr);
    }

    [Fact]
    public void AnArgumentWithSpacesStaysOneArgument()
    {
        var runner = new RelogProcessRunner();

        var (exitCode, output) = runner.Run(
            Path.Combine(Environment.SystemDirectory, "cmd.exe"), ["/c", "echo two words"]);

        Assert.Equal(0, exitCode);
        Assert.Contains("two words", output);
    }

    [Fact]
    public void AFailingProcessReportsItsExitCode()
    {
        var runner = new RelogProcessRunner();

        var (exitCode, _) = runner.Run(
            Path.Combine(Environment.SystemDirectory, "cmd.exe"), ["/c", "exit 3"]);

        Assert.Equal(3, exitCode);
    }
}
