using LumeLite.Core.Models;
using LumeLite.Plugins.Parsers;
using Xunit;

namespace LumeLite.Tests.Parsers;

public class JsonLinesParserTests
{
    private readonly JsonLinesParser _parser = new();

    [Fact]
    public void CanParse_DetectsJsonObjects()
        => Assert.True(_parser.CanParse(new[] { "{\"@t\":\"2024-01-15\",\"@l\":\"Error\",\"@m\":\"Oops\"}" }));

    [Fact]
    public void CanParse_ReturnsFalse_ForPlainText()
        => Assert.False(_parser.CanParse(new[] { "2024-01-15 ERROR something happened", "another line" }));

    [Fact]
    public void Parse_SerilogFormat_ExtractsFields()
    {
        var lines = new[] { "{\"@t\":\"2024-01-15T10:30:45.123Z\",\"@l\":\"Error\",\"@m\":\"DB timeout\",\"SourceContext\":\"App.DB\"}" };
        var entry = _parser.Parse(lines, "app.log").Single();
        Assert.Equal(LogLevel.Error, entry.Level);
        Assert.Equal("DB timeout", entry.Message);
        Assert.Equal("App.DB", entry.Category);
        Assert.Equal(new DateTime(2024, 1, 15, 10, 30, 45, 123, DateTimeKind.Utc).ToLocalTime(), entry.Timestamp!.Value.ToLocalTime());
    }

    [Fact]
    public void Parse_WinstonFormat_ExtractsFields()
    {
        var lines = new[] { "{\"timestamp\":\"2024-01-15T10:30:00Z\",\"level\":\"warn\",\"message\":\"Low disk\"}" };
        var entry = _parser.Parse(lines, "app.log").Single();
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.Equal("Low disk", entry.Message);
    }

    [Fact]
    public void Parse_SkipsNonJsonLines()
    {
        var lines = new[] { "not json", "{\"@l\":\"Info\",\"@m\":\"ok\"}", "also not json" };
        var entries = _parser.Parse(lines, "app.log").ToList();
        Assert.Single(entries);
    }

    [Fact]
    public void Parse_HandlesUnixTimestampMilliseconds()
    {
        var epoch = new DateTimeOffset(2024, 1, 15, 10, 0, 0, TimeSpan.Zero);
        var lines = new[] { $"{{\"ts\":{epoch.ToUnixTimeMilliseconds()},\"level\":\"info\",\"msg\":\"boot\"}}" };
        var entry = _parser.Parse(lines, "app.log").Single();
        Assert.NotNull(entry.Timestamp);
        Assert.Equal(2024, entry.Timestamp!.Value.Year);
    }

    [Fact]
    public void Parse_BunyanTraceLevel_MapsToTrace()
    {
        var lines = new[] { "{\"level\":10,\"msg\":\"trace event\",\"time\":\"2024-01-15T10:00:00Z\"}" };
        var entry = _parser.Parse(lines, "app.log").Single();
        Assert.Equal(LogLevel.Trace, entry.Level);
    }

    [Fact]
    public void CanParse_ReturnsFalse_ForEmptyInput()
        => Assert.False(_parser.CanParse(Array.Empty<string>()));

    [Fact]
    public void Parse_NullJsonMessageField_FallsBackToRawLine()
    {
        var line = "{\"@l\":\"Info\",\"@m\":null}";
        var entry = _parser.Parse(new[] { line }, "app.log").Single();
        Assert.Equal(line, entry.Message);
    }
}
