using System.Text;
using LumeLite.Core.Interfaces;
using LumeLite.Core.Models;
using LumeLite.Plugins.Parsers;
using LumeLite.Core.Services;
using LumeLite.Core.Storage;
using Xunit;

namespace LumeLite.Tests.Storage;

public class LogScanContextTests : IDisposable
{
    private readonly List<string> _temp = new();
    private readonly List<LogService> _services = new();

    private LogService Load(string content, string extension = ".log")
    {
        string p = Path.Combine(Path.GetTempPath(), $"mlv2-{Guid.NewGuid():N}{extension}");
        File.WriteAllText(p, content, new UTF8Encoding(false));
        _temp.Add(p);

        var svc = new LogService(
            new ParserRegistry(new ILogParser[] { new UniversalTextLogParser() }),
            new AnalyzerRegistry([]));
        _services.Add(svc);
        svc.LoadFileAsync(p).GetAwaiter().GetResult();
        return svc;
    }

    public void Dispose()
    {
        foreach (var s in _services) s.Dispose();
        foreach (var p in _temp) { try { File.Delete(p); } catch { /* best effort */ } }
    }

    private sealed class Recorder : IRecordAnalyzer
    {
        public string Name => "Recorder";
        public readonly List<string> Messages = new();
        public readonly List<int>    OrderIndices = new();
        public int Calls;

        public void OnRecord(in LogRecord rec, ReadOnlySpan<byte> raw, ReadOnlySpan<byte> message,
                             LogScanContext ctx, int orderIndex)
        {
            Calls++;
            OrderIndices.Add(orderIndex);
            Messages.Add(Encoding.UTF8.GetString(message));
        }

        public IEnumerable<AnalysisResult> Finish() =>
            [new AnalysisResult { AnalyzerName = Name, Title = $"{Calls} records" }];
    }

    private const string ThreeLines =
        "2026-01-01 10:00:00 INFO first\n" +
        "2026-01-01 11:00:00 ERROR second\n" +
        "2026-01-01 12:00:00 WARN third\n";

    [Fact]
    public void VisitsEveryRecordOnceInGlobalTimeOrder()
    {
        var ctx = new LogScanContext(Load(ThreeLines).Store);
        var rec = new Recorder();

        ctx.Run([rec]);

        Assert.Equal(3, rec.Calls);
        Assert.Equal(new[] { 0, 1, 2 }, rec.OrderIndices);
        Assert.Equal(new[] { "first", "second", "third" }, rec.Messages);
    }

    [Fact]
    public void RunsEveryAnalyzerInTheSamePass()
    {
        var ctx = new LogScanContext(Load(ThreeLines).Store);
        var a = new Recorder();
        var b = new Recorder();

        ctx.Run([a, b]);

        Assert.Equal(3, a.Calls);
        Assert.Equal(3, b.Calls);
    }

    [Fact]
    public void FinishYieldsWhatTheAnalyzerCollected()
    {
        var ctx = new LogScanContext(Load(ThreeLines).Store);
        var rec = new Recorder();
        ctx.Run([rec]);
        Assert.Equal("3 records", rec.Finish().Single().Title);
    }

    [Fact]
    public void ExposesRawAndMessageAsStrings()
    {
        var ctx = new LogScanContext(Load(ThreeLines).Store);
        Assert.Equal("second", ctx.MessageString(1));
        Assert.Contains("ERROR second", ctx.RawString(1));
    }

    [Fact]
    public void RowRefMatchesTheMaterialisedEntryId()
    {
        var ctx = new LogScanContext(Load(ThreeLines).Store);
        Assert.Equal(ctx.Materialize(1).Id, ctx.RowRefAt(1));
    }

    [Fact]
    public void HasFormatReportsTheParserOfALoadedSlice()
    {
        var ctx = new LogScanContext(Load(ThreeLines).Store);
        Assert.True(ctx.HasFormat("Universal Text"));
        Assert.False(ctx.HasFormat("Android Logcat"));
    }

    [Fact]
    public void EmptyStoreScansNothing()
    {
        var ctx = new LogScanContext(new LogStore());
        var rec = new Recorder();
        ctx.Run([rec]);
        Assert.Equal(0, rec.Calls);
    }

    [Fact]
    public void CancellationStopsTheScan()
    {
        var lines = string.Concat(Enumerable.Range(0, 30_000)
            .Select(i => $"2026-01-01 10:00:00 INFO m{i}\n"));
        var ctx = new LogScanContext(Load(lines).Store);

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.Throws<OperationCanceledException>(() => ctx.Run([new Recorder()], cts.Token));
    }
}
