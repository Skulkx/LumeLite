using LumeLite.Core.Analyzers;
using LumeLite.Core.Interfaces;
using LumeLite.Core.Models;
using LumeLite.Core.Storage;
using LumeLite.Plugins.Analyzers;
using Xunit;

namespace LumeLite.Tests.Analyzers;

public class CmTraceAnalyzerBaseTests
{
    /// <summary>Zaehlt nur Records, die das CMTrace-Gate passieren.</summary>
    private sealed class Probe : CmTraceAnalyzerBase
    {
        public override string Name => "Probe";

        public int Seen;
        public int ComponentMatches;
        public CmTraceLogKind LastKind;
        public readonly List<string> Components = new();

        public override void OnRecord(in LogRecord rec, ReadOnlySpan<byte> raw,
                                      ReadOnlySpan<byte> message, LogScanContext ctx, int orderIndex)
        {
            if (!IsCmTrace(ctx, orderIndex)) return;
            Seen++;
            LastKind = KindAt(ctx, orderIndex);
            if (ComponentIs(ctx, orderIndex, in rec, "TSManager")) ComponentMatches++;
            Components.Add(ComponentOf(ctx, orderIndex, in rec));
        }

        public override IEnumerable<AnalysisResult> Finish() => [];
    }

    private static string Entry(string component, string message = "hello")
        => $"<![LOG[{message}]LOG]!><time=\"10:00:00.000+000\" date=\"12-21-2026\" " +
           $"component=\"{component}\" context=\"\" type=\"1\" thread=\"1\" file=\"x.cpp:1\">\n";

    [Fact]
    public void IgnoresRecordsFromNonCmTraceSources()
    {
        var probe = new Probe();
        AnalyzerHarness.Run(probe, "2026-01-01 10:00:00 INFO not a CMTrace line\n");

        Assert.Equal(0, probe.Seen);
    }

    [Fact]
    public void SeesCmTraceRecordsAndResolvesComponentAndKind()
    {
        var probe = new Probe();
        AnalyzerHarness.RunCmTrace(probe, Entry("TSManager"), "smsts.log");

        Assert.Equal(1, probe.Seen);
        Assert.Equal(CmTraceLogKind.TaskSequence, probe.LastKind);
        Assert.Equal(["TSManager"], probe.Components);
        Assert.Equal(1, probe.ComponentMatches);
    }

    [Fact]
    public void ComponentIsIsExactAndCaseSensitive()
    {
        var probe = new Probe();
        AnalyzerHarness.RunCmTrace(probe,
            Entry("TSManagerOld") + Entry("tsmanager") + Entry("TSManager"), "smsts.log");

        Assert.Equal(3, probe.Seen);
        Assert.Equal(["TSManagerOld", "tsmanager", "TSManager"], probe.Components);
        Assert.Equal(1, probe.ComponentMatches);
    }

    [Theory]
    [InlineData("smsts.log", CmTraceLogKind.TaskSequence)]
    [InlineData(@"Logs\CCM\Logs\PolicyAgent.log", CmTraceLogKind.ConfigMgrClient)]
    [InlineData(@"Logs\CCM\Logs\AppEnforce.log", CmTraceLogKind.ConfigMgrClient)]
    [InlineData(@"Logs\IntuneManagementExtension\Logs\AppEnforce.log", CmTraceLogKind.IntuneManagementExtension)]
    [InlineData(@"Logs\IntuneManagementExtension\Logs\AppWorkload.log", CmTraceLogKind.IntuneManagementExtension)]
    [InlineData("AppWorkload.log", CmTraceLogKind.IntuneManagementExtension)]
    [InlineData("AppEnforce.log", CmTraceLogKind.Other)]
    [InlineData(@"Logs\misc\unrelated.log", CmTraceLogKind.Other)]
    public void ClassifiesTheSourceOfTheSlice(string relativePath, CmTraceLogKind expected)
    {
        var probe = new Probe();
        AnalyzerHarness.RunCmTrace(probe, Entry("X"), relativePath);

        Assert.Equal(1, probe.Seen);
        Assert.Equal(expected, probe.LastKind);
    }

    [Fact]
    public void FindingUsesTheAnalyzerNameAndLinksRelatedEntries()
    {
        var probe = new FindingProbe();

        Assert.Equal("Finding Probe", probe.CounterFinding.AnalyzerName);
        Assert.Equal("Signal (3x)", probe.CounterFinding.Title);
        Assert.Contains("First seen at line 7.", probe.CounterFinding.Description);
        Assert.Equal([101, 102, 103], probe.CounterFinding.RelatedEntryIds);

        Assert.Equal("Finding Probe", probe.PlainFinding.AnalyzerName);
        Assert.Equal("Custom", probe.PlainFinding.Title);
        Assert.Equal([201, 202], probe.PlainFinding.RelatedEntryIds);
    }

    private sealed class FindingProbe : CmTraceAnalyzerBase
    {
        public override string Name => "Finding Probe";

        public AnalysisResult CounterFinding { get; } = new();
        public AnalysisResult PlainFinding { get; } = new();

        public FindingProbe()
        {
            var counter = new SignalCounter("Signal", "never");
            // Ein Record ohne Treffer setzt den ersten Fundort; danach zaehlt Record weiter.
            counter.Record(new LogRecord { LineNumber = 7, TimestampUtcTicks = LogRecord.NoTimestamp }, 101);
            counter.Record(new LogRecord { LineNumber = 8, TimestampUtcTicks = LogRecord.NoTimestamp }, 102);
            counter.Record(new LogRecord { LineNumber = 9, TimestampUtcTicks = LogRecord.NoTimestamp }, 103);

            CounterFinding = Finding("Signal", "A test signal.", "Fix it.",
                                     LogLevel.Warning, counter);
            PlainFinding = Finding("Custom", "Plain description.", null,
                                   LogLevel.Error, [201, 202]);
        }

        public override void OnRecord(in LogRecord rec, ReadOnlySpan<byte> raw,
                                      ReadOnlySpan<byte> message, LogScanContext ctx, int orderIndex)
        {
        }

        public override IEnumerable<AnalysisResult> Finish() => [];
    }
}
