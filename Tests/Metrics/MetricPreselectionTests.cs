using LumeLite.Core.Metrics;
using Xunit;

namespace LumeLite.Tests.Metrics;

public class MetricPreselectionTests
{
    private static MetricSeries S(string name)
        => new(name, "", MetricUnit.Count, 1);

    private static IReadOnlyList<MetricSeries> List(params string[] names)
        => names.Select(S).ToList();

    [Fact]
    public void APatternMatchWinsOverPosition()
    {
        // A 40-counter file must not open with its first three columns by accident.
        var series = List("Context Switches/sec", "Available MBytes", "File Read Operations/sec",
                          "% Processor Time");

        var chosen = MetricPreselection.Choose(series);

        Assert.Contains(1, chosen);   // Available MBytes
        Assert.Contains(3, chosen);   // % Processor Time
    }

    [Fact]
    public void AtMostThreeAreChosen()
    {
        var series = List("% Processor Time", "Available MBytes", "Committed Bytes",
                          "GPU Utilization", "% Usage");

        Assert.Equal(3, MetricPreselection.Choose(series).Count);
    }

    [Fact]
    public void WithoutAnyMatchTheFirstThreeAreTaken()
    {
        var chosen = MetricPreselection.Choose(List("Foo", "Bar", "Baz", "Qux"));

        Assert.Equal(new[] { 0, 1, 2 }, chosen);
    }

    [Fact]
    public void FewerSeriesThanTheLimitAreAllChosen()
        => Assert.Equal(new[] { 0, 1 }, MetricPreselection.Choose(List("Foo", "Bar")));

    [Fact]
    public void AnEmptyListChoosesNothing()
        => Assert.Empty(MetricPreselection.Choose(List()));

    [Fact]
    public void MatchesAreReturnedInPatternOrderNotFileOrder()
    {
        // The pattern list is ranked: CPU first, then memory. A file listing them the other
        // way round should still open on CPU.
        var series = List("Available MBytes", "% Processor Time");

        var chosen = MetricPreselection.Choose(series, max: 1);

        Assert.Equal(new[] { 1 }, chosen);
    }

    [Fact]
    public void TheMatchIsCaseInsensitiveAndPartial()
    {
        var chosen = MetricPreselection.Choose(List("Nonsense", "gpu utilization percentage"), max: 1);

        Assert.Equal(new[] { 1 }, chosen);
    }
}
