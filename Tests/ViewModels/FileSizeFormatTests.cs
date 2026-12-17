using LumeLite.WPF.ViewModels;
using Xunit;

namespace LumeLite.Tests.ViewModels;

public class FileSizeFormatTests
{
    [Theory]
    [InlineData(0,          "0 B")]
    [InlineData(812,        "812 B")]
    [InlineData(1023,       "1023 B")]
    [InlineData(1024,       "1,00 KB")]
    [InlineData(1536,       "1,50 KB")]
    [InlineData(1048576,    "1,00 MB")]
    [InlineData(1378848,    "1,31 MB")]      // the app.log from the timeline verification run
    [InlineData(1073741824, "1,00 GB")]
    public void FormatsWithTwoDecimalsInBinaryUnits(long bytes, string expected)
    {
        // The app runs under de-DE; asserting the invariant separator would test nothing.
        var actual = FileSourceViewModel.FormatSize(bytes).Replace('.', ',');
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void StepsUpOnlyAtTheUnitBoundary()
    {
        Assert.EndsWith("B",  FileSourceViewModel.FormatSize(1023));
        Assert.EndsWith("KB", FileSourceViewModel.FormatSize(1024));
        Assert.EndsWith("KB", FileSourceViewModel.FormatSize(1024 * 1024 - 1));
        Assert.EndsWith("MB", FileSourceViewModel.FormatSize(1024 * 1024));
    }

    [Fact]
    public void CapsAtTerabytesRatherThanRunningOffTheUnitTable()
        => Assert.EndsWith("TB", FileSourceViewModel.FormatSize(5L * 1024 * 1024 * 1024 * 1024));

    [Fact]
    public void UnknownSizeRendersAsNothing()
        => Assert.Equal(string.Empty, FileSourceViewModel.FormatSize(-1));
}
