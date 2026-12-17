using LumeLite.Core.Models;
using LumeLite.Plugins.Parsers;
using Xunit;

namespace LumeLite.Tests.Parsers;

public class DockerJsonParserTests
{
    private readonly DockerJsonParser _parser = new();

    private const string StderrLine =
        "{\"log\":\"Error connecting to database\\n\",\"stream\":\"stderr\",\"time\":\"2024-01-15T10:30:45.123456789Z\"}";
    private const string StdoutLine =
        "{\"log\":\"Server started on :8080\\n\",\"stream\":\"stdout\",\"time\":\"2024-01-15T10:30:46.000000000Z\"}";

    [Fact]
    public void CanParse_DetectsDockerJsonFormat()
        => Assert.True(_parser.CanParse(new[] { StderrLine }));

    [Fact]
    public void CanParse_ReturnsFalse_ForSerilog()
        => Assert.False(_parser.CanParse(new[] { "{\"@t\":\"2024-01-15\",\"@l\":\"Error\",\"@m\":\"oops\"}" }));

    [Fact]
    public void Parse_Stderr_MapsToError()
    {
        var entry = _parser.Parse(new[] { StderrLine }, "app.log").Single();
        Assert.Equal(LogLevel.Error, entry.Level);
    }

    [Fact]
    public void Parse_Stdout_MapsToInfo()
    {
        var entry = _parser.Parse(new[] { StdoutLine }, "app.log").Single();
        Assert.Equal(LogLevel.Info, entry.Level);
    }

    [Fact]
    public void Parse_ExtractsTimestamp()
    {
        var entry = _parser.Parse(new[] { StderrLine }, "app.log").Single();
        Assert.Equal(2024, entry.Timestamp!.Value.Year);
        Assert.Equal(1, entry.Timestamp!.Value.Month);
        Assert.Equal(15, entry.Timestamp!.Value.Day);
    }

    [Fact]
    public void Parse_TrimsTrailingNewlineFromMessage()
    {
        var entry = _parser.Parse(new[] { StderrLine }, "app.log").Single();
        Assert.Equal("Error connecting to database", entry.Message);
    }

    [Fact]
    public void Parse_SetsStreamAsCategory()
    {
        var entry = _parser.Parse(new[] { StderrLine }, "app.log").Single();
        Assert.Equal("stderr", entry.Category);
    }
}
