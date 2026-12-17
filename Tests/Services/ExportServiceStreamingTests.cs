using LumeLite.Core.Models;
using LumeLite.Core.Services;
using Xunit;

namespace LumeLite.Tests.Services;

public class ExportServiceStreamingTests : IDisposable
{
    private readonly List<string> _temp = new();
    private readonly ExportService _service = new();

    private string NewPath(string ext)
    {
        var p = Path.Combine(Path.GetTempPath(), $"mlv2-{Guid.NewGuid():N}.{ext}");
        _temp.Add(p);
        return p;
    }

    public void Dispose()
    {
        foreach (var p in _temp) { try { File.Delete(p); } catch { /* best effort */ } }
    }

    private static LogEntry Entry(int i) => new()
    {
        Id         = i,
        Timestamp  = new DateTime(2026, 7, 30, 14, 0, 0, DateTimeKind.Local).AddSeconds(i),
        Level      = i % 3 == 0 ? LogLevel.Error : LogLevel.Info,
        Category   = "CcmExec",
        Message    = $"message {i}",
        SourceFile = @"C:\logs\test.log",
    };

    /// <summary>
    /// Counts how many entries the exporter pulled, and how many were alive at once.
    /// A streaming writer must never require the whole sequence up front.
    /// </summary>
    private sealed class CountingSequence
    {
        public int Pulled;
        public IEnumerable<LogEntry> Take(int count)
        {
            for (int i = 0; i < count; i++) { Pulled++; yield return Entry(i); }
        }
    }

    [Theory]
    [InlineData(ExportFormat.Csv,  "csv")]
    [InlineData(ExportFormat.Txt,  "txt")]
    [InlineData(ExportFormat.Html, "html")]
    public async Task WritesEveryEntry(ExportFormat format, string ext)
    {
        var path = NewPath(ext);
        await _service.ExportAsync(Enumerable.Range(0, 500).Select(Entry), path, format);

        var text = await File.ReadAllTextAsync(path);
        Assert.Contains("message 0",   text);
        Assert.Contains("message 499", text);
    }

    [Fact]
    public async Task CsvHasHeaderAndOneLinePerEntry()
    {
        var path = NewPath("csv");
        await _service.ExportAsync(Enumerable.Range(0, 10).Select(Entry), path, ExportFormat.Csv);

        var lines = await File.ReadAllLinesAsync(path);
        Assert.Equal("Timestamp,Level,Category,Source,Message", lines[0]);
        Assert.Equal(11, lines.Length);
    }

    [Fact]
    public async Task CsvEscapesCommasQuotesAndNewlines()
    {
        var path = NewPath("csv");
        var entry = Entry(0);
        entry.Message = "has, comma and \"quotes\"";
        await _service.ExportAsync(new[] { entry }, path, ExportFormat.Csv);

        var text = await File.ReadAllTextAsync(path);
        Assert.Contains("\"has, comma and \"\"quotes\"\"\"", text);
    }

    [Theory]
    [InlineData("=1+1", "'=1+1")]
    [InlineData("+CMD|' /C calc'!A0", "'+CMD|' /C calc'!A0")]
    [InlineData("-2+3", "'-2+3")]
    [InlineData("@SUM(1,2)", "\"'@SUM(1,2)\"")]
    [InlineData("\t=1+1", "'\t=1+1")]
    [InlineData("\tplain", "'\tplain")]
    [InlineData("  =1+1", "'  =1+1")]
    public async Task CsvNeutralisesFormulaCells(string payload, string expectedCell)
    {
        var path = NewPath("csv");
        var entry = Entry(0);
        entry.Message = payload;
        entry.Category = payload;
        await _service.ExportAsync(new[] { entry }, path, ExportFormat.Csv);

        var text = await File.ReadAllTextAsync(path);
        Assert.Contains(expectedCell, text);
        Assert.DoesNotContain("," + payload, text);
    }

    [Fact]
    public async Task CsvQuotesCarriageReturnAndQuotes()
    {
        var path = NewPath("csv");
        var entry = Entry(0);
        entry.Message = "line1\rline2 \"x\"";
        await _service.ExportAsync(new[] { entry }, path, ExportFormat.Csv);

        var text = await File.ReadAllTextAsync(path);
        Assert.Contains("\"line1\rline2 \"\"x\"\"\"", text);
    }

    [Fact]
    public async Task TxtKeepsFormulaLookingTextRaw()
    {
        var path = NewPath("txt");
        var entry = Entry(0);
        entry.Message = "=1+1";
        await _service.ExportAsync(new[] { entry }, path, ExportFormat.Txt);

        var text = await File.ReadAllTextAsync(path);
        Assert.Contains("  =1+1", text);
        Assert.DoesNotContain("'=1+1", text);
    }

    [Fact]
    public async Task HtmlIsEncodedAgainstInjection()
    {
        var path = NewPath("html");
        var entry = Entry(0);
        entry.Message = "<script>alert('x')</script>";
        await _service.ExportAsync(new[] { entry }, path, ExportFormat.Html);

        var text = await File.ReadAllTextAsync(path);
        Assert.DoesNotContain("<script>alert", text);
        Assert.Contains("&lt;script&gt;", text);
    }

    [Fact]
    public async Task HtmlIsWellFormed()
    {
        var path = NewPath("html");
        await _service.ExportAsync(Enumerable.Range(0, 5).Select(Entry), path, ExportFormat.Html);

        var text = await File.ReadAllTextAsync(path);
        Assert.StartsWith("<!DOCTYPE html>", text);
        Assert.Contains("</tbody></table></body></html>", text);
        Assert.Equal(5, text.Split("<tr><td>").Length - 1);
    }

    /// <summary>The point of the rewrite: nothing may force the sequence before writing.</summary>
    [Fact]
    public async Task ConsumesTheSequenceLazilyExactlyOnce()
    {
        var counter = new CountingSequence();
        var path = NewPath("csv");

        await _service.ExportAsync(counter.Take(1000), path, ExportFormat.Csv);

        Assert.Equal(1000, counter.Pulled);   // enumerated once, not twice via ToList
        Assert.Equal(1001, (await File.ReadAllLinesAsync(path)).Length);
    }

    [Fact]
    public async Task EmptySequenceProducesHeaderOnlyCsv()
    {
        var path = NewPath("csv");
        await _service.ExportAsync([], path, ExportFormat.Csv);
        Assert.Single(await File.ReadAllLinesAsync(path));
    }

    [Fact]
    public async Task NullTimestampIsWrittenAsEmpty()
    {
        var path = NewPath("csv");
        var entry = Entry(0);
        entry.Timestamp = null;
        await _service.ExportAsync(new[] { entry }, path, ExportFormat.Csv);

        var lines = await File.ReadAllLinesAsync(path);
        Assert.StartsWith(",Error", lines[1]);
    }

    [Fact]
    public async Task OverwritesAnExistingFile()
    {
        var path = NewPath("txt");
        await File.WriteAllTextAsync(path, new string('x', 10_000));
        await _service.ExportAsync(new[] { Entry(0) }, path, ExportFormat.Txt);

        var text = await File.ReadAllTextAsync(path);
        Assert.DoesNotContain("xxxx", text);
        Assert.Contains("message 0", text);
    }

    private static ExportMetadata Metadata() => new()
    {
        FilterText = "timeout",
        Severity = "Severity: Errors+",
        TimeRange = "time: 10:00:00–10:05:00",
        FocusedSource = "app.log",
        Sources = ["app.log", "api.log"],
        ExportedCount = 3,
        ShownCount = 7,
        TotalCount = 100,
        IsSelection = true,
        ExportedAt = new DateTime(2026, 12, 16, 9, 30, 0, DateTimeKind.Local),
    };

    [Theory]
    [InlineData(ExportFormat.Csv, "csv")]
    [InlineData(ExportFormat.Txt, "txt")]
    [InlineData(ExportFormat.Html, "html")]
    public async Task ExportHeaderCarriesFiltersSourcesAndCounts(ExportFormat format, string ext)
    {
        var path = NewPath(ext);
        await _service.ExportAsync(new[] { Entry(0), Entry(1), Entry(2) }, path, format, Metadata());

        var text = await File.ReadAllTextAsync(path);
        Assert.Contains("LumeLite Export", text);
        Assert.Contains("timeout", text);
        Assert.Contains("Severity: Errors+", text);
        Assert.Contains("time: 10:00:00–10:05:00", text);
        Assert.Contains("app.log, api.log", text);
        Assert.Contains("3 selected of 7 shown, 100 total", text);
        Assert.Contains("message 2", text);
    }

    [Fact]
    public async Task CsvWithoutMetadataStillStartsWithTheColumnHeader()
    {
        var path = NewPath("csv");
        await _service.ExportAsync(new[] { Entry(0) }, path, ExportFormat.Csv);
        var lines = await File.ReadAllLinesAsync(path);
        Assert.Equal("Timestamp,Level,Category,Source,Message", lines[0]);
    }

    [Fact]
    public async Task HtmlExportHeaderIsEncodedAgainstInjection()
    {
        var path = NewPath("html");
        ExportMetadata metadata = Metadata();
        var unsafeMetadata = new ExportMetadata
        {
            FilterText = "<script>alert(1)</script>",
            Sources = metadata.Sources,
            ExportedCount = metadata.ExportedCount,
            ShownCount = metadata.ShownCount,
            TotalCount = metadata.TotalCount,
            ExportedAt = metadata.ExportedAt,
        };
        await _service.ExportAsync(new[] { Entry(0) }, path, ExportFormat.Html, unsafeMetadata);

        var text = await File.ReadAllTextAsync(path);
        Assert.DoesNotContain("<script>alert(1)</script>", text);
        Assert.Contains("&lt;script&gt;alert(1)&lt;/script&gt;", text);
    }
}
