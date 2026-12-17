using LumeLite.Core.Models;
using LumeLite.Plugins.Parsers;
using Xunit;

namespace LumeLite.Tests.Parsers;

public class CsvAutoParserTests
{
    private readonly CsvAutoParser _parser = new();

    [Fact]
    public void CanParse_DetectsCsvWithTimestampHeader()
        => Assert.True(_parser.CanParse(new[] { "Timestamp,Level,Source,Message", "2024-01-15 10:00:00,ERROR,App,oops" }));

    [Fact]
    public void CanParse_ReturnsFalse_ForW3c()
        => Assert.False(_parser.CanParse(new[] { "#Software: IIS", "#Fields: date time sc-status" }));

    [Fact]
    public void CanParse_ReturnsFalse_ForPdhCsv()
        => Assert.False(_parser.CanParse(new[] { "\"(PDH-CSV 4.0)\",\"\\\\PC\\Memory\\Bytes\"" }));

    [Fact]
    public void Parse_ExtractsTimestampLevelAndMessage()
    {
        var lines = new[]
        {
            "Timestamp,Level,Source,Message",
            "2024-01-15 10:00:00,ERROR,MyApp,Database connection failed",
        };
        var entry = _parser.Parse(lines, "log.csv").Single();
        Assert.Equal(new DateTime(2024, 1, 15, 10, 0, 0), entry.Timestamp);
        Assert.Equal(LogLevel.Error, entry.Level);
        Assert.Equal("Database connection failed", entry.Message);
        Assert.Equal("MyApp", entry.Category);
    }

    [Fact]
    public void Parse_HandlesHWInfo64Export()
    {
        var lines = new[]
        {
            "Date,Time,CPU Temperature [°C],GPU Temperature [°C]",
            "01/15/2024,10:30:00,78.5,65.2",
        };
        var entries = _parser.Parse(lines, "hwinfo.csv").ToList();
        Assert.Single(entries);
        Assert.NotNull(entries[0].Timestamp);
        Assert.Contains("78.5", entries[0].Message);
    }

    [Fact]
    public void Parse_SkipsHeaderRow()
    {
        var lines = new[]
        {
            "time,severity,msg",
            "2024-01-15 10:00:00,warn,low disk",
        };
        var entries = _parser.Parse(lines, "log.csv").ToList();
        Assert.Single(entries);
    }
}
