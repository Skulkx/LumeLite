using LumeLite.Core.Analyzers;
using LumeLite.Plugins.Analyzers;
using LumeLite.Core.Models;
using Xunit;

namespace LumeLite.Tests.Analyzers;

public class AndroidSecurityAnalyzerTests
{
    private static List<AnalysisResult> Run(string body)
        => AnalyzerHarness.RunLogcat(new AndroidSecurityAnalyzer(), body);

    [Fact]
    public void ReportsPermissionDenialWithItsCount()
    {
        var r = Run(
            "01-01 10:00:00.000 1341 1341 W ActivityManager: Permission Denial: opening provider\n" +
            "01-01 10:00:01.000 1341 1341 W ActivityManager: Permission Denial: broadcast asks for X\n");

        var f = Assert.Single(r, x => x.Title.StartsWith("Permission Denials"));
        Assert.Contains("2x", f.Title);
        Assert.Equal(LogLevel.Warning, f.Severity);
    }

    [Fact]
    public void ReportsSecurityExceptions()
        => Assert.Contains(Run("01-01 10:00:00.000 5000 5000 E App: java.lang.SecurityException: denied\n"),
                           x => x.Title.StartsWith("SecurityException"));

    [Fact]
    public void CountsBluetoothStackTags()
    {
        var r = Run(
            "01-01 10:00:00.000  100  100 I bt_stack: connection state changed\n" +
            "01-01 10:00:01.000  100  100 I BtGatt: client registered\n" +
            "01-01 10:00:02.000  100  100 I BluetoothAdapter: state OFF -> ON\n");

        Assert.Contains("3x", Assert.Single(r, x => x.Title.StartsWith("Bluetooth")).Title);
    }

    [Fact]
    public void CountsWifiTags()
    {
        var r = Run(
            "01-01 10:00:00.000  100  100 I WifiService: connect\n" +
            "01-01 10:00:01.000  100  100 I SemWifiP2p: peer found\n" +
            "01-01 10:00:02.000  100  100 I wpa_supplicant: CTRL-EVENT-CONNECTED\n");

        Assert.Contains("3x", Assert.Single(r, x => x.Title.StartsWith("Wi-Fi")).Title);
    }

    /// <summary>
    /// Regression: Ein Tag, der nur zufaellig mit "Bt" beginnt, gehoert nicht in die
    /// Bluetooth-Zaehlung. Der Praefixtest muss "bt_" heissen, nicht "bt".
    /// </summary>
    [Fact]
    public void UnrelatedTagsAreNotCountedAsBluetooth()
    {
        var r = Run(
            "01-01 10:00:00.000  100  100 I btime: clock sync\n" +
            "01-01 10:00:01.000  100  100 I BtrfsWorker: nothing to do\n");

        Assert.DoesNotContain(r, x => x.Title.StartsWith("Bluetooth"));
    }

    [Fact]
    public void QuietLogProducesNoFindings()
        => Assert.Empty(Run("01-01 10:00:00.000  100  100 I Tag: alles ruhig\n"));

    [Fact]
    public void IgnoresNonAndroidSources()
        => Assert.Empty(AnalyzerHarness.Run(new AndroidSecurityAnalyzer(),
               "2026-01-01 10:00:00 WARN Permission Denial: opening provider\n"));
}
