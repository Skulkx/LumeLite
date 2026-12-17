using System.Diagnostics;
using System.Text;

namespace LumeLite.Core.Metrics;

/// <summary>
/// Runs an external tool and reports how it went. An interface only so the `.blg` path can
/// be checked without a `.blg` file and without relog.exe — everything else about the
/// conversion is ordinary file handling and worth testing.
/// </summary>
public interface IProcessRunner
{
    (int ExitCode, string StdErr) Run(string fileName, IReadOnlyList<string> arguments);
}

public sealed class RelogProcessRunner : IProcessRunner
{
    // Large .blg files can take a while to convert, but anything past this is almost
    // certainly relog.exe stuck rather than working — better to give up than hang forever.
    private const int TimeoutMs = 5 * 60 * 1000;

    public (int ExitCode, string StdErr) Run(string fileName, IReadOnlyList<string> arguments)
    {
        var psi = new ProcessStartInfo(fileName)
        {
            CreateNoWindow         = true,
            UseShellExecute        = false,
            RedirectStandardError  = true,
            RedirectStandardOutput = true,
        };
        // ArgumentList quotes each element individually, so paths with spaces/quotes cannot
        // split into extra relog switches (unlike a hand-built command-line string).
        foreach (string argument in arguments) psi.ArgumentList.Add(argument);

        try
        {
            using var proc = new Process { StartInfo = psi };

            // Reading one stream fully before touching the other deadlocks once the child
            // fills the OS pipe buffer of the stream nobody is draining yet: it blocks on
            // that write while we sit blocked on the other ReadToEnd. Async collection of
            // both streams sidesteps the ordering trap entirely.
            var stdOut = new StringBuilder();
            var stdErr = new StringBuilder();
            proc.OutputDataReceived += (_, e) => { if (e.Data is not null) stdOut.AppendLine(e.Data); };
            proc.ErrorDataReceived  += (_, e) => { if (e.Data is not null) stdErr.AppendLine(e.Data); };

            if (!proc.Start()) return (-1, $"{fileName} could not be started.");
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();

            if (!proc.WaitForExit(TimeoutMs))
            {
                try { proc.Kill(entireProcessTree: true); } catch (Exception) { /* already gone */ }
                return (-1, $"{fileName} did not finish within {TimeoutMs / 1000} seconds.");
            }
            proc.WaitForExit(); // without this second wait, handlers can still deliver output after the first

            // relog reports its failures on stdout more often than on stderr.
            string err = stdErr.ToString();
            string outp = stdOut.ToString();
            return (proc.ExitCode, string.IsNullOrWhiteSpace(err) ? outp : err);
        }
        catch (System.ComponentModel.Win32Exception ex) { return (-1, ex.Message); }
        catch (IOException ex)                          { return (-1, ex.Message); }
        catch (InvalidOperationException ex)            { return (-1, ex.Message); }
    }
}

/// <summary>
/// Reads PerfMon's native binary log by converting it to CSV first.
/// <para>
/// relog.exe ships with every Windows installation, which is what makes this cheaper than
/// binding PDH by P/Invoke for a format that is only ever read once per file.
/// </para>
/// </summary>
public sealed class BlgMetricReader : IMetricReader
{
    private readonly IProcessRunner     _runner;
    private readonly PdhCsvMetricReader _csv;

    /// <summary>Temp file per source path, so closing a source can clean up after itself.</summary>
    private readonly Dictionary<string, string> _tempBySource =
        new(StringComparer.OrdinalIgnoreCase);

    public BlgMetricReader(IProcessRunner runner, PdhCsvMetricReader csv)
    {
        _runner = runner;
        _csv    = csv;
    }

    /// <summary>
    /// Absolute path to the relog.exe bundled with Windows. Never resolved through PATH or
    /// the working directory: a writable working directory could otherwise plant a fake
    /// relog.exe ahead of the system tool in CreateProcess's search order.
    /// </summary>
    public static string RelogExecutablePath => Path.Combine(Environment.SystemDirectory, "relog.exe");

    public IReadOnlyCollection<string> TempFiles => _tempBySource.Values;

    public bool CanRead(string path)
        => File.Exists(path) && Path.GetExtension(path).Equals(".blg", StringComparison.OrdinalIgnoreCase);

    public MetricSource? TryRead(string path, out string? error)
    {
        error = null;
        string name = Path.GetFileName(path);
        string temp = Path.Combine(Path.GetTempPath(), $"mlv2-relog-{Guid.NewGuid():N}.csv");
        string relog = RelogExecutablePath;

        if (!File.Exists(relog))
        {
            error = $"{name} could not be converted: {relog} was not found.";
            return null;
        }

        int exitCode;
        string stdErr;
        try
        {
            (exitCode, stdErr) = _runner.Run(relog, [path, "-f", "CSV", "-y", "-o", temp]);
        }
        catch (Exception ex)
        {
            // The contract promises TryRead never throws, but IProcessRunner is a caller-
            // supplied abstraction — this is the one seam whose failure mode we do not control.
            error = $"{name} could not be converted: {ex.Message}";
            TryDelete(temp);
            return null;
        }

        if (exitCode != 0 || !File.Exists(temp))
        {
            error = $"{name} could not be converted: {FirstLine(stdErr)}";
            TryDelete(temp);
            return null;
        }

        var source = _csv.TryRead(temp, out string? readError);
        if (source is null)
        {
            error = readError ?? $"{name} holds no usable row.";
            TryDelete(temp);
            return null;
        }

        // Rebuild against the .blg path: the card shows it, and closing the source matches on it.
        var result = new MetricSource(path, name, source.ColorHex) { Note = source.Note };
        foreach (var s in source.Series) result.Add(s);

        // Re-reading the same .blg would otherwise orphan the previous temp file: it drops
        // out of TempFiles when the dictionary entry is overwritten and DeleteTempFor could
        // then never reach it again.
        DeleteTempFor(path);
        _tempBySource[path] = temp;
        return result;
    }

    public void DeleteTempFor(string sourcePath)
    {
        if (!_tempBySource.Remove(sourcePath, out string? temp)) return;
        TryDelete(temp);
    }

    /// <summary>
    /// Deletes every temp CSV still tracked, regardless of source path. DeleteTempFor needs the
    /// caller to already know which paths were open; plain window shutdown (MainWindow's
    /// Window_Closing, unlike CloseSource/CloseAllSources) has no such list at hand, only "the
    /// application is ending" — this is what that path calls instead.
    /// </summary>
    public void DeleteAllTemp()
    {
        foreach (string temp in _tempBySource.Values) TryDelete(temp);
        _tempBySource.Clear();
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (IOException)                { /* a temp file left behind is not worth an error */ }
        catch (UnauthorizedAccessException) { }
    }

    private static string FirstLine(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "relog.exe reported no reason.";
        int at = text.IndexOfAny(['\r', '\n']);
        return (at < 0 ? text : text[..at]).Trim();
    }
}
