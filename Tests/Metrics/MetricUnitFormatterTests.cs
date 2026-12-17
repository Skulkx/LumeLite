using System.Globalization;
using LumeLite.Core.Metrics;
using Xunit;

namespace LumeLite.Tests.Metrics;

public class MetricUnitFormatterTests
{
    /// <summary>
    /// Der Formatter folgt bewusst der Kultur des Betrachters (siehe sein Doc-Kommentar), also
    /// muss der Test sie festnageln — sonst haengt er am Gebietsschema der Maschine.
    /// </summary>
    public MetricUnitFormatterTests() => CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

    [Theory]
    [InlineData(26.5,  MetricUnit.Celsius,     "26.5 °C")]
    [InlineData(3913,  MetricUnit.Millivolt,   "3,913 mV")]
    [InlineData(-853,  MetricUnit.Milliampere, "-853 mA")]
    [InlineData(74,    MetricUnit.Percent,     "74.0 %")]
    public void FormatsEachUnitInItsOwnScale(double value, MetricUnit unit, string expected)
        => Assert.Equal(expected, MetricUnitFormatter.Format(value, unit));

    /// <summary>
    /// Regression: Die drei neuen Einheiten duerfen nicht in den Count-Zweig fallen. Ein
    /// vergessener case sieht wie "265" statt "26.5 °C" aus und faellt in der Legende kaum auf.
    /// </summary>
    [Theory]
    [InlineData(MetricUnit.Celsius,     "°C")]
    [InlineData(MetricUnit.Millivolt,   "mV")]
    [InlineData(MetricUnit.Milliampere, "mA")]
    public void EveryNewUnitCarriesItsSuffix(MetricUnit unit, string suffix)
        => Assert.EndsWith(suffix, MetricUnitFormatter.Format(1, unit));
}
