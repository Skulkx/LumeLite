using LumeLite.Core.Models;
using LumeLite.Plugins.Parsers;
using Xunit;

namespace LumeLite.Tests.Parsers;

public class EvtxLogParserTests
{
    private readonly EvtxLogParser _parser = new();

    [Fact]
    public void Name_IsEvtx() => Assert.Equal("Windows Event Log (EVTX)", _parser.Name);

    [Fact]
    public void SupportedExtensions_ContainsEvtx()
        => Assert.Contains(".evtx", _parser.SupportedExtensions);

    [Fact]
    public void RequiresFilePath_IsTrue() => Assert.True(_parser.RequiresFilePath);

    [Fact]
    public void CanParse_AlwaysTrue()
        => Assert.True(_parser.CanParse(["garbage binary data", "\0\0\0"]));

    [Theory]
    [InlineData(0, LogLevel.Unknown)]
    [InlineData(1, LogLevel.Critical)]
    [InlineData(2, LogLevel.Error)]
    [InlineData(3, LogLevel.Warning)]
    [InlineData(4, LogLevel.Info)]
    [InlineData(5, LogLevel.Debug)]
    [InlineData(6, LogLevel.Unknown)]
    [InlineData(null, LogLevel.Unknown)]
    public void MapLevel_ConvertsWindowsLevelToLogLevel(int? windowsLevel, LogLevel expected)
        => Assert.Equal(expected, EvtxLogParser.MapLevel(windowsLevel));

    [Fact]
    public void Parse_ThrowsNotSupportedException()
        => Assert.Throws<NotSupportedException>(() => _parser.Parse(["irrelevant"], "test.evtx").ToList());
}
