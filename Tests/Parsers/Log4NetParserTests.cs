using LumeLite.Core.Models;
using LumeLite.Plugins.Parsers;
using Xunit;

namespace LumeLite.Tests.Parsers;

public class Log4NetParserTests
{
    private readonly Log4NetParser _parser = new();

    [Fact]
    public void CanParse_DetectsLog4NetPattern()
    {
        var lines = new[] { "2024-01-15 10:30:45,123 [ERROR] [MyApp.Services.Db] - timeout" };
        Assert.True(_parser.CanParse(lines));
    }

    [Fact]
    public void CanParse_DetectsNLogPattern()
    {
        var lines = new[] { "2024-01-15 10:30:45.1234 Error MyApp.Service - Message" };
        Assert.True(_parser.CanParse(lines));
    }

    [Fact]
    public void CanParse_ReturnsFalse_ForSyslog()
        => Assert.False(_parser.CanParse(new[] { "Jan 15 10:30:45 myhost sshd[1234]: accepted" }));

    [Fact]
    public void Parse_Log4NetBracketStyle_ExtractsAllFields()
    {
        var lines = new[] { "2024-01-15 10:30:45,123 [ERROR] [MyApp.Services.Db] [Thread-1] - Connection timeout" };
        var entry = _parser.Parse(lines, "app.log").Single();
        Assert.Equal(LogLevel.Error, entry.Level);
        Assert.Equal("Connection timeout", entry.Message);
        Assert.Equal("MyApp.Services.Db", entry.Category);
        Assert.Equal("Thread-1", entry.ThreadId);
        Assert.Equal(new DateTime(2024, 1, 15, 10, 30, 45, 123), entry.Timestamp);
    }

    [Fact]
    public void Parse_NLogStyle_ExtractsFields()
    {
        var lines = new[] { "2024-01-15 10:30:45.1234 Error MyApp.Service - Failed to connect" };
        var entry = _parser.Parse(lines, "app.log").Single();
        Assert.Equal(LogLevel.Error, entry.Level);
        Assert.Equal("Failed to connect", entry.Message);
        Assert.Equal("MyApp.Service", entry.Category);
    }

    [Fact]
    public void Parse_FallsBackToUnknown_ForUnmatchedLine()
    {
        var lines = new[] { "some unparseable line" };
        var entry = _parser.Parse(lines, "app.log").Single();
        Assert.Equal(LogLevel.Unknown, entry.Level);
        Assert.Equal("some unparseable line", entry.Message);
    }

    [Fact]
    public void Parse_ReturnsEmpty_ForEmptyInput()
        => Assert.Empty(_parser.Parse(Array.Empty<string>(), "app.log"));

    [Fact]
    public void Parse_Log4NetWithoutThread_ThreadIdIsNull()
    {
        var lines = new[] { "2024-01-15 10:30:45,123 [INFO] [MyApp.Core] - Server started" };
        var entry = _parser.Parse(lines, "app.log").Single();
        Assert.Null(entry.ThreadId);
        Assert.Equal("MyApp.Core", entry.Category);
        Assert.Equal(LogLevel.Info, entry.Level);
    }

    [Fact]
    public void Parse_NLogInformationLevel_MapsToInfo()
    {
        var lines = new[] { "2024-01-15 10:30:45.1234 Information MyApp.Service - Server ready" };
        var entry = _parser.Parse(lines, "app.log").Single();
        Assert.Equal(LogLevel.Info, entry.Level);
        Assert.Equal("Server ready", entry.Message);
    }
}
