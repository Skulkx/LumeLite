using LumeLite.Core.Analyzers;
using LumeLite.Plugins.Analyzers;
using LumeLite.Core.Metrics;
using LumeLite.Core.Models;
using Xunit;

namespace LumeLite.Tests.Analyzers;

public class AndroidBatteryAnalyzerTests
{
    private const string BatteryLine =
        "01-01 10:00:00.000 1341 1660 D BatteryService: Sending ACTION_BATTERY_CHANGED: " +
        "level:74, status:3, health:2, ac:false, usb:false, wireless:false, pogo:false, " +
        "misc:0x0, charge_type:0, charger_type:0, voltage:3913, temperature:265, online:1, " +
        "current_avg:-912, ps:false, hvc:false, capacity:280000, current_now:-853, mcc:0, " +
        "mcv:0, cc:3042934, present:true, scale:100, technology:Li-ion\n";

    private static (List<AnalysisResult> Results, List<MetricSource> Curves) Run(string body)
    {
        var analyzer = new AndroidBatteryAnalyzer();
        var results  = AnalyzerHarness.RunLogcat(analyzer, body);
        return (results, analyzer.Curves.ToList());
    }

    private static MetricSeries Series(List<MetricSource> curves, string name)
        => Assert.Single(curves).Series.Single(s => s.Name == name);

    [Fact]
    public void ReadsAllFourSeriesFromOneBatteryLine()
    {
        var (_, curves) = Run(BatteryLine);
        var source = Assert.Single(curves);

        Assert.Equal(4, source.Series.Count);
        Assert.Equal(74f,   Series(curves, "Battery Level").ValueAt(0));
        Assert.Equal(3913f, Series(curves, "Voltage").ValueAt(0));
        Assert.Equal(-853f, Series(curves, "Current").ValueAt(0));
    }

    [Fact]
    public void TemperatureIsScaledFromTenthsOfADegree()
        => Assert.Equal(26.5f, Series(Run(BatteryLine).Curves, "Temperature").ValueAt(0));

    [Fact]
    public void SeriesCarryTheirOwnUnits()
    {
        var curves = Run(BatteryLine).Curves;
        Assert.Equal(MetricUnit.Percent,     Series(curves, "Battery Level").Unit);
        Assert.Equal(MetricUnit.Celsius,     Series(curves, "Temperature").Unit);
        Assert.Equal(MetricUnit.Millivolt,   Series(curves, "Voltage").Unit);
        Assert.Equal(MetricUnit.Milliampere, Series(curves, "Current").Unit);
    }

    /// <summary>
    /// Regression: "voltage:" steht auch in "charger_voltage:" und aehnlichen Schluesseln. Ohne
    /// das fuehrende Trennzeichen im Muster liest der Parser den falschen Wert — und zwar still.
    /// </summary>
    [Fact]
    public void VoltageKeyDoesNotMatchChargerVoltage()
    {
        var line =
            "01-01 10:00:00.000 1341 1660 D BatteryService: Sending ACTION_BATTERY_CHANGED: " +
            "level:50, charger_voltage:9000, voltage:4100, temperature:300, current_now:100\n";

        Assert.Equal(4100f, Series(Run(line).Curves, "Voltage").ValueAt(0));
    }

    [Fact]
    public void NegativeCurrentIsKept()
        => Assert.True(Series(Run(BatteryLine).Curves, "Current").ValueAt(0) < 0);

    [Fact]
    public void EverySampleArrivesInTheSeries()
    {
        var body = string.Concat(Enumerable.Range(0, 5).Select(i =>
            $"01-01 10:00:{i:D2}.000 1341 1660 D BatteryService: Sending ACTION_BATTERY_CHANGED: " +
            $"level:{70 + i}, temperature:265, voltage:3900, current_now:-100\n"));

        Assert.Equal(5, Series(Run(body).Curves, "Battery Level").Count);
    }

    [Fact]
    public void ReportsBatteryWearFromAsoc()
    {
        var r = Run("01-01 10:00:00.000 1341 1341 D BatteryService: !@[BatteryInfo] " +
                    "readFromFile /efs/FactoryApp/asoc: 92\n").Results;

        var f = Assert.Single(r, x => x.Title.StartsWith("Battery Wear"));
        Assert.Contains("92", f.Description);
    }

    [Fact]
    public void ReportsUnhealthyBatteryState()
    {
        var line = BatteryLine.Replace("health:2", "health:3");
        Assert.Contains(Run(line).Results, x => x.Title.StartsWith("Battery Health Reported"));
    }

    [Fact]
    public void HealthyBatteryStateIsNotAFinding()
        => Assert.DoesNotContain(Run(BatteryLine).Results, x => x.Title.StartsWith("Battery Health Reported"));

    [Fact]
    public void ReportsHighTemperature()
    {
        var line = BatteryLine.Replace("temperature:265", "temperature:470");
        Assert.Contains(Run(line).Results, x => x.Title.StartsWith("Battery Is Hot"));
    }

    [Fact]
    public void NoBatteryLinesMeansNoCurvesAndNoFindings()
    {
        var (results, curves) = Run("01-01 10:00:00.000 100 100 I Tag: nichts ueber den Akku\n");
        Assert.Empty(results);
        Assert.Empty(curves);
    }

    [Fact]
    public void IgnoresNonAndroidSources()
    {
        var analyzer = new AndroidBatteryAnalyzer();
        AnalyzerHarness.Run(analyzer, "2026-01-01 10:00:00 DEBUG ACTION_BATTERY_CHANGED: level:74\n");
        Assert.Empty(analyzer.Curves);
    }
}
