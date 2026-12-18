using LumeLite.Core.Metrics;
using Xunit;

namespace LumeLite.Tests.Metrics;

public class MetricChipLabelTests
{
    [Theory]
    [InlineData("Disk Read Bytes/sec",    "HDD1",   "HDD1·Read")]
    [InlineData("Avg. Disk Queue Length", "HDD2",   "HDD2·Queue")]
    [InlineData("% Processor Time",       "_Total", "CPU·%Proc")]
    [InlineData("% Interrupt Time",       "_Total", "CPU·%Int")]
    [InlineData("Available MBytes",       "",       "RAM·Avail")]
    [InlineData("Committed Bytes",        "",       "RAM·Commit")]
    public void PutsTheComponentFirstAndShortensTheCounter(string counter, string instance, string expected)
        => Assert.Equal(expected, MetricChipLabel.For(counter, instance));

    /// <summary>
    /// Regression: "_Total" ist keine Komponente, sondern die Summe ueber alle. Wer sie
    /// durchreicht, bekommt Chips wie "_Total·%Proc" — die Frage "welche Platte?" bleibt
    /// unbeantwortet und der Platz ist trotzdem verbraucht.
    /// </summary>
    [Fact]
    public void TotalIsResolvedToTheCounterArea()
        => Assert.Equal("CPU·%Proc", MetricChipLabel.For("% Processor Time", "_Total"));

    [Fact]
    public void KeepsARealInstanceEvenForAKnownArea()
        => Assert.Equal("C:·%Disk", MetricChipLabel.For("% Disk Time", "C:"));

    /// <summary>
    /// Regression: Die Kuerzungstabelle deckt die gaengigen Windows-Zaehler ab, nicht alle.
    /// Ein unbekannter Name darf den Chip nicht beliebig breit machen.
    /// </summary>
    [Fact]
    public void UnknownCounterIsTruncatedNotDropped()
    {
        string label = MetricChipLabel.For("Some Very Long Custom Counter Name", "Widget3");
        Assert.StartsWith("Widget3·", label);
        Assert.True(label.Length <= "Widget3·".Length + MetricChipLabel.MaxCounterChars + 1,
                    $"zu lang: {label}");
    }

    [Fact]
    public void CounterWithoutAnyComponentStandsAlone()
        => Assert.Equal("Battery Level", MetricChipLabel.For("Battery Level", ""));

    [Fact]
    public void EmptyCounterYieldsEmptyLabel()
        => Assert.Equal(string.Empty, MetricChipLabel.For("", ""));
}
