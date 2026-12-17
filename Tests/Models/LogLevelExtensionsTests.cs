using LumeLite.Core.Models;
using Xunit;

namespace LumeLite.Tests.Models;

public class LogLevelExtensionsTests
{
    [Theory]
    [InlineData(LogLevel.Trace,    false)]
    [InlineData(LogLevel.Debug,    false)]
    [InlineData(LogLevel.Info,     false)]
    [InlineData(LogLevel.Warning,  false)]
    [InlineData(LogLevel.Error,    true)]
    [InlineData(LogLevel.Critical, true)]
    [InlineData(LogLevel.Unknown,  false)]   // regression: ordinal 6 must not count as an error
    public void IsAtLeastError_TreatsUnknownAsNonError(LogLevel level, bool expected)
        => Assert.Equal(expected, level.IsAtLeastError());

    [Theory]
    [InlineData(LogLevel.Trace,    false)]
    [InlineData(LogLevel.Info,     false)]
    [InlineData(LogLevel.Warning,  true)]
    [InlineData(LogLevel.Error,    true)]
    [InlineData(LogLevel.Critical, true)]
    [InlineData(LogLevel.Unknown,  false)]
    public void IsWarningOrWorse_ExcludesUnknown(LogLevel level, bool expected)
        => Assert.Equal(expected, level.IsWarningOrWorse());
}
