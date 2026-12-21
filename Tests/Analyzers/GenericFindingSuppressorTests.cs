using LumeLite.Core.Analyzers;
using LumeLite.Core.Interfaces;
using LumeLite.Core.Models;
using LumeLite.Core.Storage;
using Xunit;

namespace LumeLite.Tests.Analyzers;

public class GenericFindingSuppressorTests
{
    private sealed class Specific : ISpecificRecordAnalyzer
    {
        public string Name => "Specific";
        public void OnRecord(in LogRecord rec, ReadOnlySpan<byte> raw, ReadOnlySpan<byte> message,
                             LogScanContext ctx, int orderIndex) { }
        public IEnumerable<AnalysisResult> Finish() => [];
    }

    private sealed class Generic : IGenericRecordAnalyzer
    {
        public string Name => "Generic";
        public void OnRecord(in LogRecord rec, ReadOnlySpan<byte> raw, ReadOnlySpan<byte> message,
                             LogScanContext ctx, int orderIndex) { }
        public IEnumerable<AnalysisResult> Finish() => [];
    }

    private static AnalysisResult Result(string analyzer, params long[] ids) => new()
    {
        AnalyzerName = analyzer,
        Title = analyzer,
        RelatedEntryIds = ids.ToList(),
    };

    [Fact]
    public void SuppressesGenericFindingWhenAllLinkedEntriesAreCovered()
    {
        IRecordAnalyzer[] analyzers = [new Specific(), new Generic()];
        List<AnalysisResult> results =
        [
            Result("Specific", 1, 2),
            Result("Generic", 1, 2),
        ];

        var kept = GenericFindingSuppressor.Filter(analyzers, results);

        Assert.Equal("Specific", Assert.Single(kept).AnalyzerName);
    }

    [Fact]
    public void KeepsGenericFindingWhenOnlySomeEntriesAreCovered()
    {
        IRecordAnalyzer[] analyzers = [new Specific(), new Generic()];
        List<AnalysisResult> results =
        [
            Result("Specific", 1),
            Result("Generic", 1, 2),
        ];

        var kept = GenericFindingSuppressor.Filter(analyzers, results);

        Assert.Equal(2, kept.Count);
        Assert.Contains(kept, r => r.AnalyzerName == "Generic");
    }

    [Fact]
    public void KeepsGenericFindingsWithoutLinkedEntries()
    {
        IRecordAnalyzer[] analyzers = [new Specific(), new Generic()];
        List<AnalysisResult> results =
        [
            Result("Specific", 1),
            Result("Generic"),
        ];

        var kept = GenericFindingSuppressor.Filter(analyzers, results);

        Assert.Equal(2, kept.Count);
    }
}
