using System.Globalization;
using LumeLite.WPF.Converters;
using Xunit;

namespace LumeLite.Tests.Converters;

public class SourceFocusDimmedTests
{
    private static object Convert(string? rowSource, string? focusedPath)
        => new SourceFocusDimmedConverter().Convert(
            [rowSource, focusedPath], typeof(bool), null, CultureInfo.InvariantCulture);

    [Fact]
    public void WithoutAFocusNoRowIsDimmed()
        => Assert.Equal(false, Convert(@"C:\logs\a.log", null));

    [Fact]
    public void AnEmptyFocusPathCountsAsNoFocus()
        => Assert.Equal(false, Convert(@"C:\logs\a.log", ""));

    [Fact]
    public void TheFocusedSourceIsNotDimmed()
        => Assert.Equal(false, Convert(@"C:\logs\a.log", @"C:\logs\a.log"));

    [Fact]
    public void EveryOtherSourceIsDimmed()
        => Assert.Equal(true, Convert(@"C:\logs\b.log", @"C:\logs\a.log"));

    [Fact]
    public void PathComparisonIgnoresCase()
        => Assert.Equal(false, Convert(@"C:\LOGS\A.LOG", @"c:\logs\a.log"));

    [Fact]
    public void AMissingRowSourceIsNotDimmed()
        => Assert.Equal(false, Convert(null, @"C:\logs\a.log"));
}
