using LumeLite.Core.Metrics;
using Xunit;

namespace LumeLite.Tests.Metrics;

public class PdhCsvWriterTests : IDisposable
{
    private readonly List<string> _temp = new();

    private string TempPath()
    {
        string p = Path.Combine(Path.GetTempPath(), $"mlv2-{Guid.NewGuid():N}.csv");
        _temp.Add(p);
        return p;
    }

    public void Dispose()
    {
        foreach (string p in _temp) { try { File.Delete(p); } catch { /* best effort */ } }
    }

    private static MetricSource TwoSeries()
    {
        var src = new MetricSource("live://x", "Live", "#FFFFFF", isLive: true);
        var t0 = new DateTime(2026, 8, 6, 10, 0, 0, DateTimeKind.Utc).Ticks;

        var cpu = new MetricSeries("% Processor Time", "_Total", MetricUnit.Percent, 3);
        cpu.Append(t0, 12.5f);
        cpu.Append(t0 + TimeSpan.TicksPerSecond, 13.5f);

        var mem = new MetricSeries("Committed Bytes", "", MetricUnit.Bytes, 3);
        mem.Append(t0, 2048f);
        mem.Append(t0 + TimeSpan.TicksPerSecond, 2050f);

        src.Add(cpu);
        src.Add(mem);
        return src;
    }

    [Fact]
    public void TheHeaderIsRecognisedByTheReader()
    {
        string path = TempPath();
        PdhCsvWriter.Write(TwoSeries(), path);

        string first = File.ReadLines(path).First();

        Assert.True(PdhCsvMetricReader.LooksLikePdh(first));
    }

    [Fact]
    public void WhatIsWrittenCanBeReadBackWithTheSameValues()
    {
        string path = TempPath();
        PdhCsvWriter.Write(TwoSeries(), path);

        var reloaded = new PdhCsvMetricReader().TryRead(path, out string? error);

        Assert.Null(error);
        Assert.NotNull(reloaded);
        Assert.Equal(2, reloaded!.Series.Count);
        Assert.Equal("% Processor Time", reloaded.Series[0].Name);
        Assert.Equal(12.5f, reloaded.Series[0].ValueAt(0));
        Assert.Equal(13.5f, reloaded.Series[0].ValueAt(1));
    }

    [Fact]
    public void TimestampsSurviveTheRoundTrip()
    {
        string path = TempPath();
        var original = TwoSeries();
        PdhCsvWriter.Write(original, path);

        var reloaded = new PdhCsvMetricReader().TryRead(path, out _);

        Assert.Equal(original.Series[0].StartUtcTicks, reloaded!.Series[0].StartUtcTicks);
        Assert.Equal(original.Series[0].EndUtcTicks,   reloaded.Series[0].EndUtcTicks);
    }

    [Fact]
    public void ValuesAreWrittenInvariantlyRegardlessOfTheRunningCulture()
    {
        // The suite runs under de-DE; a comma would make the reader see two columns.
        string path = TempPath();
        PdhCsvWriter.Write(TwoSeries(), path);

        Assert.Contains("\"12.5\"", File.ReadAllText(path));
    }

    [Fact]
    public void ASeriesMissingASampleLeavesTheFieldEmptyRatherThanWritingZero()
    {
        var src = new MetricSource("live://x", "Live", "#FFFFFF", isLive: true);
        var t0 = new DateTime(2026, 8, 6, 10, 0, 0, DateTimeKind.Utc).Ticks;

        var full = new MetricSeries("A", "", MetricUnit.Count, 2);
        full.Append(t0, 1f);
        full.Append(t0 + TimeSpan.TicksPerSecond, 2f);

        var sparse = new MetricSeries("B", "", MetricUnit.Count, 2);
        sparse.Append(t0, 9f);          // nothing at the second timestamp

        src.Add(full);
        src.Add(sparse);

        string path = TempPath();
        PdhCsvWriter.Write(src, path);

        var reloaded = new PdhCsvMetricReader().TryRead(path, out _);

        Assert.Equal(2, reloaded!.Series[0].Count);
        Assert.Equal(1, reloaded.Series[1].Count);      // the gap stayed a gap
    }

    [Fact]
    public void AnEmptySourceWritesAHeaderAndNoRows()
    {
        var src = new MetricSource("live://x", "Live", "#FFFFFF", isLive: true);
        string path = TempPath();

        PdhCsvWriter.Write(src, path);

        Assert.Single(File.ReadAllLines(path), l => !string.IsNullOrWhiteSpace(l));
    }

    [Fact]
    public void SeriesWithDifferentTimestampsShareOneRowPerInstant()
    {
        var src = new MetricSource("live://x", "Live", "#FFFFFF", isLive: true);
        var t0 = new DateTime(2026, 8, 6, 10, 0, 0, DateTimeKind.Utc).Ticks;

        var a = new MetricSeries("A", "", MetricUnit.Count, 2);
        a.Append(t0, 1f);
        var b = new MetricSeries("B", "", MetricUnit.Count, 2);
        b.Append(t0 + TimeSpan.TicksPerSecond, 2f);

        src.Add(a);
        src.Add(b);

        string path = TempPath();
        PdhCsvWriter.Write(src, path);

        // Two distinct instants, so two data rows — not one row per series.
        Assert.Equal(3, File.ReadAllLines(path).Count(l => !string.IsNullOrWhiteSpace(l)));
    }

    [Fact]
    public void AMegabyteCounterRoundTripsToTheSameByteValue()
    {
        // "Available MBytes" is kept in memory as bytes (WindowsCounterSource scales it up on
        // read, same reason PdhCsvMetricReader scales a file's raw megabytes up), but PDH itself
        // reports the counter in megabytes. A writer that copied the in-memory byte value
        // straight into the file would make the reader's megabyte-to-byte scaling apply twice on
        // the way back in - found live, not by this suite, when a recorded 8.29 GB reloaded as
        // 8494.00 TB.
        var src = new MetricSource("live://x", "Live", "#FFFFFF", isLive: true);
        var t0 = new DateTime(2026, 8, 6, 10, 0, 0, DateTimeKind.Utc).Ticks;

        var mem = new MetricSeries("Available MBytes", "", MetricUnit.Bytes, 1);
        const float eightGigabytesInBytes = 8.29f * 1024f * 1024f * 1024f;
        mem.Append(t0, eightGigabytesInBytes);
        src.Add(mem);

        string path = TempPath();
        PdhCsvWriter.Write(src, path);

        var reloaded = new PdhCsvMetricReader().TryRead(path, out string? error);

        Assert.Null(error);
        Assert.NotNull(reloaded);
        Assert.Equal(eightGigabytesInBytes, reloaded!.Series[0].ValueAt(0), 1f);
    }
}
