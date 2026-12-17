using LumeLite.Core.Models;
using LumeLite.Plugins.Parsers;
using Xunit;

namespace LumeLite.Tests.Parsers;

public class SqlServerLogParserTests
{
    private readonly SqlServerLogParser _parser = new();

    private static readonly string[] SampleLines = new[]
    {
        "2024-01-15 10:30:45.12 spid51      Login failed for user 'sa'. Reason: Password did not match",
        "2024-01-15 10:30:46.34 Server      SQL Server is now ready for client connections.",
        "2024-01-15 10:30:47.00 Logon       Error: 18456, Severity: 14, State: 8.",
    };

    [Fact]
    public void CanParse_DetectsSqlServerFormat()
        => Assert.True(_parser.CanParse(SampleLines));

    [Fact]
    public void CanParse_ReturnsFalse_ForNLog()
        => Assert.False(_parser.CanParse(new[] { "2024-01-15 10:30:45.1234 Error MyApp.Service - Failed" }));

    [Fact]
    public void Parse_ExtractsTimestamp()
    {
        var entries = _parser.Parse(SampleLines, "ERRORLOG").ToList();
        var ts = entries[0].Timestamp!.Value;
        Assert.Equal(2024, ts.Year);
        Assert.Equal(1, ts.Month);
        Assert.Equal(15, ts.Day);
        Assert.Equal(10, ts.Hour);
        Assert.Equal(30, ts.Minute);
        Assert.Equal(45, ts.Second);
    }

    [Fact]
    public void Parse_ExtractsSpidAsCategory()
    {
        var entries = _parser.Parse(SampleLines, "ERRORLOG").ToList();
        Assert.Equal("spid51", entries[0].Category);
    }

    [Fact]
    public void Parse_MapsErrorKeywordToError()
    {
        var entries = _parser.Parse(SampleLines, "ERRORLOG").ToList();
        Assert.Equal(LogLevel.Error, entries[0].Level); // "Login failed" → error
        Assert.Equal(LogLevel.Error, entries[2].Level); // "Error: 18456" → error
    }

    [Fact]
    public void Parse_MapsReadyMessageToInfo()
    {
        var entries = _parser.Parse(SampleLines, "ERRORLOG").ToList();
        Assert.Equal(LogLevel.Info, entries[1].Level);
    }
}
