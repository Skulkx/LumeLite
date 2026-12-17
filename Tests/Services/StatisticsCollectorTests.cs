using System.Text;
using LumeLite.Core.Interfaces;
using LumeLite.Core.Models;
using LumeLite.Plugins.Parsers;
using LumeLite.Core.Services;
using LumeLite.Core.Storage;
using Xunit;

namespace LumeLite.Tests.Services;

public class StatisticsCollectorTests : IDisposable
{
    private readonly List<string> _temp = new();
    private readonly List<LogService> _services = new();

    private (LogScanContext Ctx, IReadOnlyList<LogSource> Sources) Load(string content)
    {
        string p = Path.Combine(Path.GetTempPath(), $"mlv2-{Guid.NewGuid():N}.log");
        File.WriteAllText(p, content, new UTF8Encoding(false));
        _temp.Add(p);

        var svc = new LogService(
            new ParserRegistry(new ILogParser[] { new UniversalTextLogParser() }),
            new AnalyzerRegistry([]));
        _services.Add(svc);
        svc.LoadFileAsync(p).GetAwaiter().GetResult();
        return (new LogScanContext(svc.Store), svc.GetSources());
    }

    public void Dispose()
    {
        foreach (var s in _services) s.Dispose();
        foreach (var p in _temp) { try { File.Delete(p); } catch { /* best effort */ } }
    }

    private const string Mixed =
        "2026-01-01 10:00:00 INFO alpha\n" +
        "2026-01-01 10:00:30 ERROR beta\n" +
        "2026-01-01 10:01:00 WARN gamma\n" +
        "2026-01-01 12:00:00 ERROR beta\n";

    [Fact]
    public void CountsEveryLevelSeparately()
    {
        var (ctx, sources) = Load(Mixed);
        var s = StatisticsService.Compute(ctx, sources);

        Assert.Equal(4, s.TotalEntries);
        Assert.Equal(2, s.ErrorCount);
        Assert.Equal(1, s.WarningCount);
        Assert.Equal(1, s.InfoCount);
        Assert.Equal(4, s.EntriesWithTimestamp);
    }

    [Fact]
    public void FirstAndLastEntryBoundTheLog()
    {
        var (ctx, sources) = Load(Mixed);
        var s = StatisticsService.Compute(ctx, sources);

        Assert.Equal(new DateTime(2026, 1, 1, 10, 0, 0), s.FirstEntry);
        Assert.Equal(new DateTime(2026, 1, 1, 12, 0, 0), s.LastEntry);
        Assert.Equal(TimeSpan.FromHours(2), s.LogDuration);
    }

    [Fact]
    public void LongestSilenceIsTheBiggestGapBetweenConsecutiveEntries()
    {
        var (ctx, sources) = Load(Mixed);
        var s = StatisticsService.Compute(ctx, sources);
        Assert.Equal(TimeSpan.FromMinutes(119), s.LongestSilence);
    }

    [Fact]
    public void BusiestMinuteIsTheFullestOne()
    {
        var (ctx, sources) = Load(Mixed);
        var s = StatisticsService.Compute(ctx, sources);

        Assert.Equal(new DateTime(2026, 1, 1, 10, 0, 0), s.BusiestMinuteStart);
        Assert.Equal(2, s.BusiestMinuteCount);
        Assert.Equal(new DateTime(2026, 1, 1, 10, 0, 0), s.BusiestHourStart);
        Assert.Equal(3, s.BusiestHourCount);
    }

    [Fact]
    public void PerSourceStatsCarryCountsAndParserName()
    {
        var (ctx, sources) = Load(Mixed);
        var s = StatisticsService.Compute(ctx, sources);

        var src = Assert.Single(s.PerSourceStats);
        Assert.Equal(4, src.TotalEntries);
        Assert.Equal(2, src.ErrorCount);
        Assert.Equal(1, src.WarningCount);
        Assert.Equal("Universal Text", src.ParserName);
    }

    [Fact]
    public void TopErrorsGroupNormalisedMessages()
    {
        var (ctx, sources) = Load(Mixed);
        var s = StatisticsService.Compute(ctx, sources);

        var top = Assert.Single(s.TopErrors);
        Assert.Equal(2, top.Count);
        Assert.Equal("beta", top.Message);
        Assert.Equal(LogLevel.Error, top.Level);
    }

    /// <summary>
    /// Regression: GroupBy liefert Gruppen in Reihenfolge ihres ersten Auftretens und
    /// OrderByDescending ist stabil — bei Gleichstand gewinnt also die zuerst gesehene Gruppe.
    /// Ein Collector, der ueber die Enumerationsreihenfolge eines Dictionary sortiert, dreht das
    /// gelegentlich um, ohne dass ein Zaehltest das merkt.
    /// </summary>
    [Fact]
    public void TiesKeepTheOrderOfFirstAppearance()
    {
        var (ctx, sources) = Load(
            "2026-01-01 10:00:00 ERROR zulu\n" +
            "2026-01-01 10:00:01 ERROR alpha\n" +
            "2026-01-01 10:00:02 ERROR zulu\n" +
            "2026-01-01 10:00:03 ERROR alpha\n");

        var s = StatisticsService.Compute(ctx, sources);

        Assert.Equal(2, s.TopErrors.Count);
        Assert.Equal("zulu", s.TopErrors[0].Message);
        Assert.Equal(2,      s.TopErrors[0].Count);
    }

    [Fact]
    public void EmptyStoreYieldsEmptyStatistics()
    {
        var s = StatisticsService.Compute(new LogScanContext(new LogStore()), []);
        Assert.Equal(0, s.TotalEntries);
        Assert.Null(s.FirstEntry);
        Assert.Empty(s.TopErrors);
    }
}
