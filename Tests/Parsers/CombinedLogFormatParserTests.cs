using LumeLite.Core.Models;
using LumeLite.Plugins.Parsers;
using Xunit;

namespace LumeLite.Tests.Parsers;

public class CombinedLogFormatParserTests
{
    private readonly CombinedLogFormatParser _parser = new();

    private const string GoodLine =
        "192.168.1.1 - alice [15/Jan/2024:10:30:45 +0000] \"GET /api HTTP/1.1\" 200 1234 \"-\" \"curl/7.81\"";
    private const string ErrorLine =
        "10.0.0.2 - - [15/Jan/2024:10:31:00 +0000] \"POST /login HTTP/1.1\" 500 88 \"-\" \"Mozilla/5.0\"";
    private const string WarnLine =
        "10.0.0.2 - - [15/Jan/2024:10:31:00 +0000] \"GET /missing HTTP/1.1\" 404 0 \"-\" \"-\"";

    [Fact]
    public void CanParse_DetectsCombinedFormat()
        => Assert.True(_parser.CanParse(new[] { GoodLine }));

    [Fact]
    public void CanParse_ReturnsFalse_ForW3c()
        => Assert.False(_parser.CanParse(new[] { "#Software: IIS", "#Fields: date time sc-status" }));

    [Fact]
    public void Parse_ExtractsTimestamp()
    {
        var entry = _parser.Parse(new[] { GoodLine }, "access.log").Single();
        Assert.Equal(2024, entry.Timestamp!.Value.Year);
        Assert.Equal(1, entry.Timestamp!.Value.Month);
        Assert.Equal(15, entry.Timestamp!.Value.Day);
    }

    [Fact]
    public void Parse_Maps5xxToError()
        => Assert.Equal(LogLevel.Error, _parser.Parse(new[] { ErrorLine }, "a.log").Single().Level);

    [Fact]
    public void Parse_Maps4xxToWarning()
        => Assert.Equal(LogLevel.Warning, _parser.Parse(new[] { WarnLine }, "a.log").Single().Level);

    [Fact]
    public void Parse_ExtractsClientIpAsSource()
        => Assert.Equal("192.168.1.1", _parser.Parse(new[] { GoodLine }, "a.log").Single().Source);

    [Fact]
    public void Parse_BuildsMessageFromRequestAndStatus()
    {
        var entry = _parser.Parse(new[] { GoodLine }, "a.log").Single();
        Assert.Contains("GET", entry.Message);
        Assert.Contains("/api", entry.Message);
        Assert.Contains("200", entry.Message);
    }

    [Fact]
    public void Parse_ReturnsEmpty_ForEmptyInput()
        => Assert.Empty(_parser.Parse(Array.Empty<string>(), "a.log"));

    [Fact]
    public void Parse_PassthroughEntry_ForUnmatchedLine()
    {
        var line = "this is not a CLF line at all";
        var entry = _parser.Parse(new[] { line }, "a.log").Single();
        Assert.Equal(line, entry.Message);
        Assert.Equal(LogLevel.Unknown, entry.Level);
        Assert.Null(entry.Timestamp);
    }

    [Fact]
    public void Parse_HandlesShortClfWithoutRefererAndAgent()
    {
        var line = "192.168.1.5 - - [15/Jan/2024:10:00:01 +0000] \"GET /health HTTP/1.1\" 200 0";
        var entry = _parser.Parse(new[] { line }, "a.log").Single();
        Assert.Equal(LogLevel.Info, entry.Level);
        Assert.Equal("192.168.1.5", entry.Source);
    }

    [Fact]
    public void CanParse_ReturnsFalse_ForEmptyInput()
        => Assert.False(_parser.CanParse(Array.Empty<string>()));
}
