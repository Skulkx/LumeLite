using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace LumeLite.Tests.Converters;

/// <summary>
/// Guards the visual accessibility floor agreed in UX ticket 07/15: neutral text tokens
/// reach 4.5:1 against every panel surface in both themes, declared level colours stay
/// readable on the log surface, and no WPF text drops below 10 px (10 px only for
/// uppercase labels).
/// </summary>
public class ThemeAccessibilityTests
{
    private static readonly string RepoRoot =
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));

    [Theory]
    [InlineData("DarkTheme.xaml")]
    [InlineData("LightTheme.xaml")]
    public void NeutralTextTokensMeetAaContrastOnEverySurface(string themeFile)
    {
        var colors = ReadColors(themeFile);
        string[] surfaces = ["BgBase", "BgSurface", "BgElevated", "BgSubtle"];
        string[] textTokens = ["TextPrimary", "TextSecondary", "TextMuted"];

        foreach (var foreground in textTokens)
        {
            foreach (var background in surfaces)
            {
                double contrast = Contrast(colors[foreground], colors[background]);
                Assert.True(contrast >= 4.5,
                    $"{themeFile}: {foreground} on {background} is only {contrast:F2}:1");
            }
        }
    }

    [Theory]
    [InlineData("DarkTheme.xaml")]
    [InlineData("LightTheme.xaml")]
    public void DeclaredLogLevelColoursMeetAaContrastOnTheLogSurface(string themeFile)
    {
        var colors = ReadColors(themeFile);
        string[] levelTokens = ["ErrorRed", "WarningYellow", "AccentBlue", "SuccessGreen", "TextMuted"];

        foreach (var foreground in levelTokens)
        {
            double contrast = Contrast(colors[foreground], colors["BgSurface"]);
            Assert.True(contrast >= 4.5,
                $"{themeFile}: {foreground} on BgSurface is only {contrast:F2}:1");
        }
    }

    [Fact]
    public void NoWpfTextIsSmallerThanTenPixels()
    {
        var xamlFiles = Directory.GetFiles(Path.Combine(RepoRoot, "WPF"), "*.xaml", SearchOption.AllDirectories);
        var numericFontSize = new Regex(@"FontSize\s*=\s*""(?<size>\d+(?:\.\d+)?)""");

        foreach (var file in xamlFiles)
        {
            var text = File.ReadAllText(file);
            foreach (Match match in numericFontSize.Matches(text))
            {
                double size = double.Parse(match.Groups["size"].Value, CultureInfo.InvariantCulture);
                Assert.True(size >= 10, $"{Path.GetFileName(file)} declares FontSize={size}");
            }
        }
    }

    private static Dictionary<string, string> ReadColors(string themeFile)
    {
        var path = Path.Combine(RepoRoot, "WPF", "Themes", themeFile);
        var doc = XDocument.Load(path);
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        return doc.Root!
            .Elements()
            .Where(e => e.Name.LocalName == "Color")
            .ToDictionary(e => (string)e.Attribute(x + "Key")!, e => e.Value.Trim());
    }

    private static double Contrast(string foregroundHex, string backgroundHex)
    {
        double fg = RelativeLuminance(foregroundHex);
        double bg = RelativeLuminance(backgroundHex);
        return (Math.Max(fg, bg) + 0.05) / (Math.Min(fg, bg) + 0.05);
    }

    private static double RelativeLuminance(string hex)
    {
        hex = hex.TrimStart('#');
        double[] channels = new[] { 0, 2, 4 }.Select(i =>
        {
            double value = int.Parse(hex.Substring(i, 2), NumberStyles.HexNumber) / 255.0;
            return value <= 0.03928 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
        }).ToArray();
        return 0.2126 * channels[0] + 0.7152 * channels[1] + 0.0722 * channels[2];
    }
}
