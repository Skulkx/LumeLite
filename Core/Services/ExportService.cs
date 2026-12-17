using System.Globalization;
using System.Text;
using LumeLite.Core.Models;

namespace LumeLite.Core.Services;

public enum ExportFormat { Csv, Txt, Html }

/// <summary>Context written above an export so a shared file explains how it was narrowed.</summary>
public sealed class ExportMetadata
{
    public string? FilterText { get; init; }
    public string? Severity { get; init; }
    public string? TimeRange { get; init; }
    public string? FocusedSource { get; init; }
    public IReadOnlyList<string> Sources { get; init; } = Array.Empty<string>();
    public int ExportedCount { get; init; }
    public int ShownCount { get; init; }
    public int TotalCount { get; init; }
    public bool IsSelection { get; init; }
    public DateTime ExportedAt { get; init; } = DateTime.Now;
}

public class ExportService
{
    private const int WriteBufferBytes = 1024 * 1024;

    /// <summary>
    /// Writes the entries straight to disk as they are enumerated. The sequence stays
    /// lazy end to end: neither the entries nor the formatted output are ever fully
    /// held in memory, so exporting a multi-million-row selection is bounded work.
    /// </summary>
    public Task ExportAsync(IEnumerable<LogEntry> entries, string filePath, ExportFormat format)
        => ExportAsync(entries, filePath, format, metadata: null);

    public async Task ExportAsync(IEnumerable<LogEntry> entries, string filePath, ExportFormat format,
                                  ExportMetadata? metadata)
    {
        await Task.Run(() =>
        {
            using var writer = new StreamWriter(filePath, false, new UTF8Encoding(false), WriteBufferBytes);
            switch (format)
            {
                case ExportFormat.Csv:  WriteCsv(entries, writer, metadata);  break;
                case ExportFormat.Txt:  WriteTxt(entries, writer, metadata);  break;
                case ExportFormat.Html: WriteHtml(entries, writer, metadata); break;
            }
        });
    }

    private static List<(string Label, string Value)> HeaderLines(ExportMetadata metadata)
    {
        string sanitize(string value) => value.Replace('\r', ' ').Replace('\n', ' ');
        string scope = metadata.IsSelection ? "selected" : "filtered";
        var lines = new List<(string Label, string Value)>
        {
            ("Exported", metadata.ExportedAt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)),
            ("Filter", string.IsNullOrWhiteSpace(metadata.FilterText) ? "(none)" : sanitize(metadata.FilterText!)),
            ("Severity", string.IsNullOrWhiteSpace(metadata.Severity) ? "All" : sanitize(metadata.Severity!)),
            ("Time range", string.IsNullOrWhiteSpace(metadata.TimeRange) ? "All" : sanitize(metadata.TimeRange!)),
        };
        if (!string.IsNullOrWhiteSpace(metadata.FocusedSource))
            lines.Add(("Focus", sanitize(metadata.FocusedSource!)));
        lines.Add(("Sources", metadata.Sources.Count == 0
            ? "(none)"
            : sanitize(string.Join(", ", metadata.Sources))));
        lines.Add(("Entries",
            $"{metadata.ExportedCount.ToString("N0", CultureInfo.InvariantCulture)} {scope} of " +
            $"{metadata.ShownCount.ToString("N0", CultureInfo.InvariantCulture)} shown, " +
            $"{metadata.TotalCount.ToString("N0", CultureInfo.InvariantCulture)} total"));
        return lines;
    }

    private static void WriteCsv(IEnumerable<LogEntry> entries, StreamWriter w, ExportMetadata? metadata)
    {
        if (metadata is not null)
        {
            w.WriteLine("# LumeLite Export");
            foreach (var (label, value) in HeaderLines(metadata))
                w.WriteLine($"# {label}: {value}");
        }
        w.WriteLine("Timestamp,Level,Category,Source,Message");
        foreach (var e in entries)
        {
            w.Write(CsvEscape(e.Timestamp?.ToString("yyyy-MM-dd HH:mm:ss") ?? ""));
            w.Write(','); w.Write(CsvEscape(e.Level.ToString()));
            w.Write(','); w.Write(CsvEscape(e.Category ?? ""));
            w.Write(','); w.Write(CsvEscape(Path.GetFileName(e.SourceFile)));
            w.Write(','); w.WriteLine(CsvEscape(e.Message));
        }
    }

    private static string CsvEscape(string s)
    {
        if (StartsWithFormulaTrigger(s)) s = "'" + s;

        if (s.Contains(',') || s.Contains('"') || s.Contains('\n') || s.Contains('\r'))
            return $"\"{s.Replace("\"", "\"\"")}\"";
        return s;
    }

    /// <summary>
    /// A cell beginning with =, +, -, @, tab or CR can be evaluated as a formula by
    /// spreadsheet programs (CSV/DDE injection). Leading whitespace is ignored so a
    /// padded payload cannot slip past; the apostrophe keeps the displayed text intact.
    /// </summary>
    private static bool StartsWithFormulaTrigger(string s)
    {
        if (s.Length == 0) return false;
        if (s[0] is '=' or '+' or '-' or '@' or '\t' or '\r' or '\n') return true;

        int i = 0;
        while (i < s.Length && (s[i] == ' ' || s[i] == '\t' || s[i] == '\r' || s[i] == '\n')) i++;
        return i < s.Length && s[i] is '=' or '+' or '-' or '@';
    }

    private static void WriteTxt(IEnumerable<LogEntry> entries, StreamWriter w, ExportMetadata? metadata)
    {
        if (metadata is not null)
        {
            w.WriteLine("# LumeLite Export");
            foreach (var (label, value) in HeaderLines(metadata))
                w.WriteLine($"# {label}: {value}");
            w.WriteLine();
        }
        foreach (var e in entries)
        {
            var ts     = e.Timestamp?.ToString("yyyy-MM-dd HH:mm:ss") ?? "                   ";
            var lvl    = e.Level.ToString().PadRight(8);
            var rawCat = e.Category ?? "";
            var cat    = rawCat.Length > 20 ? rawCat[..20] : rawCat.PadRight(20);
            w.WriteLine($"{ts}  {lvl}  {cat}  {e.Message}");
        }
    }

    private static void WriteHtml(IEnumerable<LogEntry> entries, StreamWriter w, ExportMetadata? metadata)
    {
        w.WriteLine("""
<!DOCTYPE html><html><head><meta charset="utf-8">
<title>LumeLite Export</title>
<style>
  body { background:#0d1117; color:#e6edf3; font-family:Consolas,monospace; font-size:12px; margin:0; }
  header.export-meta { padding:14px 16px; border-bottom:1px solid #21262d; }
  header.export-meta h1 { font-size:15px; margin:0 0 8px; }
  header.export-meta dl { display:grid; grid-template-columns:max-content 1fr; gap:2px 12px; margin:0; }
  header.export-meta dt { color:#8b949e; }
  header.export-meta dd { margin:0; color:#e6edf3; }
  table { border-collapse:collapse; width:100%; }
  th { background:#161b22; color:#8b949e; padding:6px 10px; text-align:left; position:sticky; top:0; font-size:10px; text-transform:uppercase; }
  tr:nth-child(even) { background:#0a0f14; }
  tr:hover { background:#1c2128; }
  td { padding:3px 10px; border-bottom:1px solid #21262d; white-space:nowrap; }
  .msg { white-space:pre-wrap; max-width:800px; }
  .CRITICAL,.ERROR { color:#f85149; } .WARNING { color:#d29922; }
  .INFO { color:#64b5f6; } .DEBUG { color:#81c784; } .TRACE { color:#666; }
</style></head><body>
""");
        if (metadata is not null)
        {
            w.WriteLine("<header class=\"export-meta\"><h1>LumeLite Export</h1><dl>");
            foreach (var (label, value) in HeaderLines(metadata))
            {
                w.WriteLine($"<dt>{System.Net.WebUtility.HtmlEncode(label)}</dt>" +
                            $"<dd>{System.Net.WebUtility.HtmlEncode(value)}</dd>");
            }
            w.WriteLine("</dl></header>");
        }
        w.WriteLine("<table><thead><tr><th>Timestamp</th><th>Level</th><th>Category</th><th>Source</th><th>Message</th></tr></thead><tbody>");
        foreach (var e in entries)
        {
            var lvl = e.Level.ToString().ToUpperInvariant();
            var ts  = System.Net.WebUtility.HtmlEncode(e.Timestamp?.ToString("yyyy-MM-dd HH:mm:ss") ?? "");
            var cat = System.Net.WebUtility.HtmlEncode(e.Category ?? "");
            var src = System.Net.WebUtility.HtmlEncode(Path.GetFileName(e.SourceFile));
            var msg = System.Net.WebUtility.HtmlEncode(e.Message);
            w.WriteLine($"<tr><td>{ts}</td><td class='{lvl}'>{lvl}</td><td>{cat}</td><td>{src}</td><td class='msg'>{msg}</td></tr>");
        }
        w.WriteLine("</tbody></table></body></html>");
    }
}
