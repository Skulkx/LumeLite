using LumeLite.Core.Metrics;
using LumeLite.Plugins.PerfCounterRecorder;
using Xunit;

namespace LumeLite.Tests.Metrics;

public class WindowsCounterSourceTests
{
    [Fact]
    public void TheSpecListCoversTheEightSeriesOfTheDesign()
    {
        Assert.Equal(8, WindowsCounterSource.Specs.Count);

        Assert.Contains(WindowsCounterSource.Specs,
            s => s.Object == "Processor Information" && s.Counter == "% Processor Time");
        Assert.Contains(WindowsCounterSource.Specs,
            s => s.Object == "GPU Engine" && s.SumOverInstances);
        Assert.Contains(WindowsCounterSource.Specs,
            s => s.Object == "GPU Adapter Memory" && s.SumOverInstances);
    }

    [Fact]
    public void OnlyTheThroughputCounterIsMarkedAsDelta()
    {
        var deltas = WindowsCounterSource.Specs.Where(s => s.IsDelta).ToList();

        Assert.Single(deltas);
        Assert.Equal("Disk Bytes/sec", deltas[0].Counter);
    }

    [Theory]
    [InlineData("pid_1234_luid_0x00000000_0x0000CBB6_phys_0_eng_0_engtype_3D",       "3D")]
    [InlineData("pid_9_luid_0x00000000_0x0000CBB6_phys_0_eng_1_engtype_Copy",        "Copy")]
    [InlineData("pid_9_luid_0x0_0x1_phys_0_eng_3_engtype_VideoDecode",               "VideoDecode")]
    [InlineData("pid_9_luid_0x0_0x1_phys_0_eng_4_engtype_Video Processing",          "Video Processing")]
    public void TheEngineTypeIsTakenFromTheInstanceName(string instance, string expected)
        => Assert.Equal(expected, WindowsCounterSource.EngineTypeOf(instance));

    [Fact]
    public void AnInstanceNameWithoutAnEngineTypeFallsBackToTheWholeName()
    {
        // GPU Adapter Memory instances look nothing like GPU Engine ones; they must not be
        // silently folded into one bucket.
        Assert.Equal("luid_0x00000000_0x0000CBB6_phys_0",
            WindowsCounterSource.EngineTypeOf("luid_0x00000000_0x0000CBB6_phys_0"));
    }

    [Fact]
    public void ReadingsAreSummedPerEngineType()
    {
        // What the Task Manager shows: one figure per engine type, across all processes.
        var readings = new[]
        {
            ("pid_1_luid_0x0_0x1_phys_0_eng_0_engtype_3D",   10f),
            ("pid_2_luid_0x0_0x1_phys_0_eng_0_engtype_3D",   15f),
            ("pid_3_luid_0x0_0x1_phys_0_eng_1_engtype_Copy",  4f),
        };

        var samples = WindowsCounterSource.SumByEngineType(readings, "GPU Utilization", MetricUnit.Percent);

        Assert.Equal(2, samples.Count);
        Assert.Equal(25f, samples.Single(s => s.Instance == "3D").Value);
        Assert.Equal(4f,  samples.Single(s => s.Instance == "Copy").Value);
        Assert.All(samples, s => Assert.Equal("GPU Utilization", s.Name));
        Assert.All(samples, s => Assert.Equal(MetricUnit.Percent, s.Unit));
    }

    [Fact]
    public void SummingAnEmptyReadingYieldsNoSamples()
        => Assert.Empty(WindowsCounterSource.SumByEngineType([], "GPU Utilization", MetricUnit.Percent));

    [Fact]
    public void ASummedPercentageMayExceedHundred()
    {
        // Several engines busy at once; the scale is built for it (MetricScale pins percent to
        // 0..100 only until a series goes higher), so the sum must not be clamped here.
        var readings = new[]
        {
            ("pid_1_luid_0x0_0x1_phys_0_eng_0_engtype_3D", 80f),
            ("pid_2_luid_0x0_0x1_phys_0_eng_0_engtype_3D", 70f),
        };

        var samples = WindowsCounterSource.SumByEngineType(readings, "GPU Utilization", MetricUnit.Percent);

        Assert.Equal(150f, samples[0].Value);
    }

    /// <summary>
    /// Touches the real counters. Skips itself rather than failing where they are absent —
    /// a VM, an RDP session or a Windows older than 1709 has no GPU counters, and the design
    /// says a missing counter never sinks the recording.
    /// </summary>
    [Fact]
    public void TheRealSourceReadsSomethingAndNamesWhatItCouldNotGet()
    {
        using var source = new WindowsCounterSource(PerfCounterNames.FromRegistry());

        var first = source.ReadAll();

        // The first read of a delta counter is still meaningless, but it must not throw and it
        // must produce at least the gauges.
        Assert.NotNull(first);
        Assert.All(source.Unavailable, name => Assert.False(string.IsNullOrWhiteSpace(name)));

        if (first.Count == 0)
        {
            Assert.NotEmpty(source.Unavailable);   // nothing read, so it has to say why
            return;
        }

        Assert.All(first, s => Assert.False(string.IsNullOrWhiteSpace(s.Name)));
    }
}
