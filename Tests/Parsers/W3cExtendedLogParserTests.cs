using LumeLite.Core.Models;
using LumeLite.Plugins.Parsers;
using Xunit;

namespace LumeLite.Tests.Parsers;

public class W3cExtendedLogParserTests
{
    private readonly W3cExtendedLogParser _parser = new();

    private static readonly string[] SampleLines = new[]
    {
        "#Software: Microsoft Internet Information Services 10.0",
        "#Version: 1.0",
        "#Date: 2024-01-15 10:00:00",
        "#Fields: date time c-ip cs-method cs-uri-stem sc-status sc-bytes",
        "2024-01-15 10:00:01 192.168.1.5 GET /index.html 200 1234",
        "2024-01-15 10:00:02 192.168.1.6 POST /api/login 500 88",
    };

    [Fact]
    public void CanParse_DetectsW3cHeader()
        => Assert.True(_parser.CanParse(SampleLines));

    [Fact]
    public void CanParse_ReturnsFalse_ForPlainLog()
        => Assert.False(_parser.CanParse(new[] { "2024-01-15 ERROR oops", "another line" }));

    [Fact]
    public void Parse_IgnoresCommentLines()
    {
        var entries = _parser.Parse(SampleLines, "u_ex240115.log").ToList();
        Assert.Equal(2, entries.Count);
    }

    [Fact]
    public void Parse_ExtractsTimestamp()
    {
        var entries = _parser.Parse(SampleLines, "u_ex.log").ToList();
        Assert.Equal(new DateTime(2024, 1, 15, 10, 0, 1), entries[0].Timestamp);
    }

    [Fact]
    public void Parse_Maps5xxToError()
    {
        var entries = _parser.Parse(SampleLines, "u_ex.log").ToList();
        Assert.Equal(LogLevel.Error, entries[1].Level);
    }

    [Fact]
    public void Parse_Maps2xxToInfo()
    {
        var entries = _parser.Parse(SampleLines, "u_ex.log").ToList();
        Assert.Equal(LogLevel.Info, entries[0].Level);
    }

    [Fact]
    public void Parse_BuildsMessageFromMethodUriStatus()
    {
        var entries = _parser.Parse(SampleLines, "u_ex.log").ToList();
        Assert.Contains("GET", entries[0].Message);
        Assert.Contains("/index.html", entries[0].Message);
        Assert.Contains("200", entries[0].Message);
    }

    [Fact]
    public void Parse_ReturnsEmpty_ForEmptyFile()
        => Assert.Empty(_parser.Parse(Array.Empty<string>(), "u_ex.log"));

    [Fact]
    public void Parse_ReturnsEmpty_ForHeaderOnlyFile()
    {
        var lines = new[]
        {
            "#Software: IIS",
            "#Version: 1.0",
            "#Fields: date time c-ip cs-method cs-uri-stem sc-status sc-bytes",
        };
        Assert.Empty(_parser.Parse(lines, "u_ex.log"));
    }

    [Fact]
    public void Parse_Maps4xxToWarning()
    {
        var lines = new[]
        {
            "#Fields: date time c-ip cs-method cs-uri-stem sc-status sc-bytes",
            "2024-01-15 10:00:01 192.168.1.5 GET /missing 404 0",
        };
        var entry = _parser.Parse(lines, "u_ex.log").Single();
        Assert.Equal(LogLevel.Warning, entry.Level);
    }

    [Fact]
    public void Parse_SkipsDataRowsBeforeFieldsHeader()
    {
        var lines = new[]
        {
            "#Software: IIS",
            "2024-01-15 10:00:00 192.168.1.1 GET / 200 100",
            "#Fields: date time c-ip cs-method cs-uri-stem sc-status sc-bytes",
            "2024-01-15 10:00:01 192.168.1.5 GET /index.html 200 1234",
        };
        var entries = _parser.Parse(lines, "u_ex.log").ToList();
        Assert.Single(entries);
    }
}
