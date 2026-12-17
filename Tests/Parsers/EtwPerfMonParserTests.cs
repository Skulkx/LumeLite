using LumeLite.Core.Models;
using LumeLite.Plugins.Parsers;
using Xunit;

namespace LumeLite.Tests.Parsers;

public class EtwCsvParserTests
{
    private readonly EtwCsvParser _parser = new();

    [Fact]
    public void CanParse_DetectsEtwHeader()
    {
        var lines = new[] { "EventName,Type,TID,Clock-Time,Kernel(ms),User(ms)", "Thread/Start,8,1234,10:30:00,0,0" };
        Assert.True(_parser.CanParse(lines));
    }

    [Fact]
    public void CanParse_ReturnsFalse_ForNonEtw()
        => Assert.False(_parser.CanParse(new[] { "2024-01-15 ERROR something happened" }));

    [Fact]
    public void Parse_ExtractsTimestampAndEventName()
    {
        var lines = new[]
        {
            "EventName,Type,TID,Clock-Time,Kernel(ms),User(ms)",
            "Thread/Start,8,1234,10:30:00.1234567,0,1",
        };
        var entries = _parser.Parse(lines, "test.csv").ToList();
        Assert.Single(entries);
        Assert.Equal("Thread/Start", entries[0].Category);
        Assert.Equal("1234", entries[0].ThreadId);
    }

    [Fact]
    public void Parse_MapsKernelEventsToCritical()
    {
        var lines = new[]
        {
            "EventName,Type,TID,Clock-Time,Kernel(ms),User(ms)",
            "BSOD/End,147,0,10:30:00.000,0,0",
        };
        var entries = _parser.Parse(lines, "test.csv").ToList();
        Assert.Equal(LogLevel.Critical, entries[0].Level);
    }

    [Fact]
    public void Parse_MapsLostEventToError()
    {
        var lines = new[]
        {
            "EventName,Type,TID,Clock-Time,Kernel(ms),User(ms)",
            "LostEvent,0,0,10:30:00.0000000,0,0",
        };
        var entries = _parser.Parse(lines, "test.csv").ToList();
        Assert.Equal(LogLevel.Error, entries[0].Level);
    }

    [Fact]
    public void Parse_MapsFailSuffixToWarning()
    {
        var lines = new[]
        {
            "EventName,Type,TID,Clock-Time,Kernel(ms),User(ms)",
            "SomeDriver/Fail,0,0,10:30:00.0000000,0,0",
        };
        var entries = _parser.Parse(lines, "test.csv").ToList();
        Assert.Equal(LogLevel.Warning, entries[0].Level);
    }

    [Fact]
    public void Parse_ReturnsEmpty_ForEmptyFile()
        => Assert.Empty(_parser.Parse(Array.Empty<string>(), "test.csv"));

    [Fact]
    public void Parse_ReturnsEmpty_ForHeaderOnly()
    {
        var lines = new[] { "EventName,Type,TID,Clock-Time,Kernel(ms),User(ms)" };
        Assert.Empty(_parser.Parse(lines, "test.csv"));
    }

    [Fact]
    public void Parse_SkipsMalformedShortRows()
    {
        var lines = new[]
        {
            "EventName,Type,TID,Clock-Time,Kernel(ms),User(ms)",
            "TooShort,Only",
            "Thread/Start,8,1234,10:30:00.0000000,0,1",
        };
        var entries = _parser.Parse(lines, "test.csv").ToList();
        Assert.Single(entries); // only the valid row
    }
}

// PerfMonCsvParser is gone: a PDH-CSV file is now read by PdhCsvMetricReader into a
// MetricSource instead of being flattened into one text summary line per row. Its former
// coverage lives on in Core/Metrics reader tests.
