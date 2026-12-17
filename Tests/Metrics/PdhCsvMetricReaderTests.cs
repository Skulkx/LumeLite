using System.Text;
using LumeLite.Core.Metrics;
using Xunit;

namespace LumeLite.Tests.Metrics;

public class PdhCsvMetricReaderTests : IDisposable
{
    private readonly List<string> _temp = new();

    private string Write(string content, string extension = ".csv")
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

    private const string HeaderWithZone =
        "\"(PDH-CSV 4.0) (W. Europe Standard Time)(-60)\",\"\\\\PC\\Processor Information(_Total)\\% Processor Time\",\"\\\\PC\\Memory\\Available MBytes\"";

    private const string HeaderNoZone =
        "\"(PDH-CSV 4.0)\",\"\\\\PC\\Processor Information(_Total)\\% Processor Time\"";

    [Fact]
    public void ThePdhHeaderIsRecognised()
    {
        Assert.True(PdhCsvMetricReader.LooksLikePdh(HeaderWithZone));
        Assert.True(PdhCsvMetricReader.LooksLikePdh(HeaderNoZone));
        Assert.False(PdhCsvMetricReader.LooksLikePdh("Timestamp,Level,Message"));
        Assert.False(PdhCsvMetricReader.LooksLikePdh(""));
    }

    [Fact]
    public void TheTimeZoneOffsetIsTakenFromTheHeader()
    {
        Assert.Equal(TimeSpan.FromMinutes(-60), PdhCsvMetricReader.OffsetFromHeader(HeaderWithZone));
        Assert.Equal(TimeSpan.Zero,             PdhCsvMetricReader.OffsetFromHeader(HeaderNoZone));
    }

    [Theory]
    [InlineData(@"\\PC\Processor Information(_Total)\% Processor Time", "% Processor Time", "_Total", MetricUnit.Percent)]
    [InlineData(@"\\PC\Memory\Available MBytes",                        "Available MBytes", "",       MetricUnit.Bytes)]
    [InlineData(@"\\PC\Memory\Committed Bytes",                         "Committed Bytes",  "",       MetricUnit.Bytes)]
    [InlineData(@"\\PC\PhysicalDisk(_Total)\Disk Bytes/sec",            "Disk Bytes/sec",   "_Total", MetricUnit.BytesPerSecond)]
    [InlineData(@"\\PC\PhysicalDisk(_Total)\Avg. Disk sec/Transfer",    "Avg. Disk sec/Transfer", "_Total", MetricUnit.Seconds)]
    [InlineData(@"\\PC\System\Processes",                               "Processes",        "",       MetricUnit.Count)]
    public void ACounterPathSplitsIntoNameInstanceAndUnit(string path, string name, string instance, MetricUnit unit)
    {
        var parsed = PdhCsvMetricReader.ParseCounterPath(path);

        Assert.Equal(name,     parsed.Counter);
        Assert.Equal(instance, parsed.Instance);
        Assert.Equal(unit,     parsed.Unit);
    }

    [Fact]
    public void AFileIsReadIntoOneSeriesPerColumn()
    {
        string path = Write(HeaderWithZone + "\n"
            + "\"08/03/2026 10:00:00.000\",\"12.5\",\"2048\"\n"
            + "\"08/03/2026 10:00:01.000\",\"13.5\",\"2040\"\n");

        var src = new PdhCsvMetricReader().TryRead(path, out string? error);

        Assert.Null(error);
        Assert.NotNull(src);
        Assert.Equal(2, src!.Series.Count);
        Assert.Equal("% Processor Time", src.Series[0].Name);
        Assert.Equal(2, src.Series[0].Count);
        Assert.Equal(12.5f, src.Series[0].ValueAt(0));
        // "Available MBytes" arrives already scaled to megabytes by PDH; the reader scales it
        // up to bytes so it shares MetricUnit.Bytes and its formatter with real byte counters.
        Assert.Equal(2048f * 1024f * 1024f, src.Series[1].ValueAt(0));
    }

    [Fact]
    public void TimestampsAreConvertedToUtcUsingTheHeaderOffset()
    {
        string path = Write(HeaderWithZone + "\n\"08/03/2026 10:00:00.000\",\"1\",\"1\"\n");

        var src = new PdhCsvMetricReader().TryRead(path, out _);

        // Local 10:00 at UTC+1 is 09:00 UTC.
        var expected = new DateTime(2026, 8, 3, 9, 0, 0, DateTimeKind.Utc);
        Assert.Equal(expected.Ticks, src!.Series[0].StartUtcTicks);
    }

    [Fact]
    public void ValuesAreParsedInvariantlyRegardlessOfTheRunningCulture()
    {
        // The suite runs under de-DE; "12.5" must not come back as 125.
        string path = Write(HeaderNoZone + "\n\"08/03/2026 10:00:00.000\",\"12.5\"\n");

        var src = new PdhCsvMetricReader().TryRead(path, out _);

        Assert.Equal(12.5f, src!.Series[0].ValueAt(0));
    }

    [Theory]
    [InlineData("\" \"")]
    [InlineData("\"\"")]
    [InlineData("\"n/a\"")]
    [InlineData("\"N/A\"")]
    public void AnUnusableFieldBecomesAGapAndNeverAZero(string field)
    {
        string path = Write(HeaderNoZone + "\n"
            + "\"08/03/2026 10:00:00.000\",\"5\"\n"
            + $"\"08/03/2026 10:00:01.000\",{field}\n"
            + "\"08/03/2026 10:00:02.000\",\"7\"\n");

        var src = new PdhCsvMetricReader().TryRead(path, out _);

        Assert.Equal(2, src!.Series[0].Count);
        Assert.Equal(5f, src.Series[0].ValueAt(0));
        Assert.Equal(7f, src.Series[0].ValueAt(1));
    }

    [Fact]
    public void ARowWithoutAUsableTimestampIsSkipped()
    {
        string path = Write(HeaderNoZone + "\n"
            + "\"not a date\",\"5\"\n"
            + "\"08/03/2026 10:00:01.000\",\"7\"\n");

        var src = new PdhCsvMetricReader().TryRead(path, out _);

        Assert.Equal(1, src!.Series[0].Count);
        Assert.Equal(7f, src.Series[0].ValueAt(0));
    }

    [Fact]
    public void ARowWithFewerFieldsThanColumnsIsToleratedColumnByColumn()
    {
        string path = Write(HeaderWithZone + "\n"
            + "\"08/03/2026 10:00:00.000\",\"5\"\n");

        var src = new PdhCsvMetricReader().TryRead(path, out _);

        Assert.Equal(1, src!.Series[0].Count);
        Assert.Equal(0, src.Series[1].Count);
    }

    [Fact]
    public void AFileWithoutAUsableRowYieldsNoSourceAndNamesItself()
    {
        string path = Write(HeaderNoZone + "\n\"not a date\",\"5\"\n");

        var src = new PdhCsvMetricReader().TryRead(path, out string? error);

        Assert.Null(src);
        Assert.NotNull(error);
        Assert.Contains(Path.GetFileName(path), error);
    }

    [Fact]
    public void AFileThatIsNotPdhIsRefused()
    {
        string path = Write("Timestamp,Level\n2026-08-03 10:00:00,Info\n");

        var reader = new PdhCsvMetricReader();

        Assert.False(reader.CanRead(path));
        Assert.Null(reader.TryRead(path, out string? error));
        Assert.NotNull(error);
    }

    [Fact]
    public void CanReadAcceptsAPdhCsvAndRejectsAMissingFile()
    {
        string path = Write(HeaderNoZone + "\n\"08/03/2026 10:00:00.000\",\"5\"\n");

        Assert.True(new PdhCsvMetricReader().CanRead(path));
        Assert.False(new PdhCsvMetricReader().CanRead(@"C:\does-not-exist.csv"));
    }

    [Fact]
    public void SeriesCapacityMatchesTheRowCountRatherThanAFixedWorstCase()
    {
        string path = Write(HeaderNoZone + "\n"
            + "\"08/03/2026 10:00:00.000\",\"5\"\n"
            + "\"08/03/2026 10:00:01.000\",\"7\"\n"
            + "\"08/03/2026 10:00:02.000\",\"9\"\n");

        var src = new PdhCsvMetricReader().TryRead(path, out _);

        // Three usable rows must yield a capacity of three, not the millions a fixed
        // worst-case constant would allocate regardless of the file's actual size.
        Assert.Equal(3, src!.Series[0].Capacity);
    }

    [Fact]
    public void AnMBytesCounterIsScaledUpToBytes()
    {
        string path = Write("\"(PDH-CSV 4.0)\",\"\\\\PC\\Memory\\Available MBytes\"\n"
            + "\"08/03/2026 10:00:00.000\",\"2048\"\n");

        var src = new PdhCsvMetricReader().TryRead(path, out string? error);

        Assert.Null(error);
        Assert.Equal(2048f * 1024f * 1024f, src!.Series[0].ValueAt(0));
    }

    [Fact]
    public void ACommittedBytesCounterIsLeftUnscaled()
    {
        string path = Write("\"(PDH-CSV 4.0)\",\"\\\\PC\\Memory\\Committed Bytes\"\n"
            + "\"08/03/2026 10:00:00.000\",\"2048\"\n");

        var src = new PdhCsvMetricReader().TryRead(path, out string? error);

        Assert.Null(error);
        Assert.Equal(2048f, src!.Series[0].ValueAt(0));
    }

    [Fact]
    public void TryReadNeverThrowsEvenForAnUnusablePath()
    {
        var src = new PdhCsvMetricReader().TryRead(string.Empty, out string? error);

        Assert.Null(src);
        Assert.NotNull(error);
    }
}
