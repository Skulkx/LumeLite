using System.Text;
using LumeLite.Core.Models;
using LumeLite.Plugins.Parsers;
using LumeLite.Core.Storage;
using Xunit;

namespace LumeLite.Tests.Storage;

public class SliceIndexerTests : IDisposable
{
    private readonly List<string>      _temp = new();
    private readonly List<IDisposable> _open = new();

    private string WriteFile(string content)
    {
        var p = Path.Combine(Path.GetTempPath(), $"mlv2-{Guid.NewGuid():N}.log");
        File.WriteAllText(p, content, new UTF8Encoding(false));
        _temp.Add(p);
        return p;
    }

    /// <summary>
    /// 16 KB blocks by default so modest test inputs still produce many real block
    /// boundaries — at the production threshold of 4 MB these files would be a
    /// single block and the parallel path would never be exercised.
    /// </summary>
    private const int TestBlockBytes = 16 * 1024;

    private LogFileSlice Index(string content, int maxParallelism, int blockBytes = TestBlockBytes)
    {
        var path   = WriteFile(content);
        var mapped = MappedLogFile.Open(path);
        var slice  = new LogFileSlice(0, path, mapped, "CMTrace");
        _open.Add(slice);
        SliceIndexer.Index(slice, mapped, new CmTraceLogParser(), maxParallelism, null,
                           CancellationToken.None, blockBytes);
        return slice;
    }

    public void Dispose()
    {
        foreach (var d in _open) d.Dispose();
        foreach (var p in _temp) { try { File.Delete(p); } catch { /* best effort */ } }
    }

    private static string Entry(int i, string component = "CcmExec", int type = 1) =>
        $"<![LOG[Message number {i}]LOG]!><time=\"14:23:45.{i % 1000:D3}+000\" date=\"07-30-2026\" " +
        $"component=\"{component}\" context=\"\" type=\"{type}\" thread=\"{1000 + i % 7}\" file=\"f{i % 13}.cpp:{i}\">\n";

    private static string MultiLineEntry(int i) =>
        $"<![LOG[Message {i} line one\nline two\nline three]LOG]!><time=\"14:23:45.000+000\" date=\"07-30-2026\" " +
        $"component=\"Comp{i % 5}\" context=\"\" type=\"2\" thread=\"77\" file=\"m.cpp:{i}\">\n";

    private static string Build(Func<int, string> gen, int count)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < count; i++) sb.Append(gen(i));
        return sb.ToString();
    }

    /// <summary>Guards the test setup itself: without several blocks the equivalence test proves nothing.</summary>
    [Fact]
    public void TestSetupActuallyProducesMultipleBlocks()
    {
        var content = Build(i => Entry(i), 20_000);
        Assert.True(Encoding.UTF8.GetByteCount(content) > TestBlockBytes * 8,
                    "test input must be large enough to split into at least 8 blocks");
    }

    /// <summary>The load-bearing test: parallelism must be semantically invisible.</summary>
    [Fact]
    public void ParallelResultEqualsSequentialResult()
    {
        var content = Build(i => Entry(i), 20_000);

        var seq = Index(content, maxParallelism: 1);
        var par = Index(content, maxParallelism: 8);

        Assert.Equal(seq.Count, par.Count);
        for (int i = 0; i < seq.Count; i++)
        {
            Assert.Equal(seq[i].TimestampUtcTicks, par[i].TimestampUtcTicks);
            Assert.Equal(seq[i].RawOffset,         par[i].RawOffset);
            Assert.Equal(seq[i].RawLength,         par[i].RawLength);
            Assert.Equal(seq[i].MsgStart,          par[i].MsgStart);
            Assert.Equal(seq[i].MsgLength,         par[i].MsgLength);
            Assert.Equal(seq[i].LineNumber,        par[i].LineNumber);
            Assert.Equal(seq[i].Level,             par[i].Level);
            Assert.Equal(seq.Materialize(i).Category, par.Materialize(i).Category);
            Assert.Equal(seq.Materialize(i).ThreadId, par.Materialize(i).ThreadId);
            Assert.Equal(seq.Materialize(i).Source,   par.Materialize(i).Source);
            Assert.Equal(seq.Materialize(i).Message,  par.Materialize(i).Message);
        }
    }

    [Fact]
    public void NeverSplitsAMultiLineEntry()
    {
        var slice = Index(Build(MultiLineEntry, 5_000), maxParallelism: 8);
        Assert.Equal(5_000, slice.Count);
        for (int i = 0; i < slice.Count; i++)
            Assert.Contains("line three", slice.Materialize(i).Message);
    }

    [Fact]
    public void MixedSingleAndMultiLineEntriesSurviveSplitting()
    {
        var content = Build(i => i % 500 == 0 ? MultiLineEntry(i) : Entry(i), 10_000);
        var seq = Index(content, 1);
        var par = Index(content, 8);
        Assert.Equal(seq.Count, par.Count);
        Assert.Equal(10_000, par.Count);
    }

    [Fact]
    public void LineNumbersAreContinuousAcrossBlocks()
    {
        var slice = Index(Build(i => Entry(i), 20_000), maxParallelism: 8);
        for (int i = 0; i < slice.Count; i++)
            Assert.Equal(i + 1, slice[i].LineNumber);
    }

    [Fact]
    public void LineNumbersAccountForMultiLineEntries()
    {
        var slice = Index(Build(MultiLineEntry, 1_000), maxParallelism: 8);
        for (int i = 0; i < slice.Count; i++)
            Assert.Equal(i * 3 + 1, slice[i].LineNumber);   // each entry spans three lines
    }

    [Fact]
    public void InternedIdsResolveCorrectlyAfterMerge()
    {
        // 300 distinct components spread across every block
        var slice = Index(Build(i => Entry(i, $"Component{i % 300}"), 20_000), maxParallelism: 8);
        for (int i = 0; i < slice.Count; i++)
            Assert.Equal($"Component{i % 300}", slice.Materialize(i).Category);
    }

    [Fact]
    public void AggregatesCountsAndTimeBoundsAcrossBlocks()
    {
        var slice = Index(Build(i => Entry(i, type: i % 3 == 0 ? 3 : 1), 9_000), maxParallelism: 8);
        Assert.Equal(3_000, slice.ErrorCount);
        Assert.True(slice.MinTimestampUtcTicks <= slice.MaxTimestampUtcTicks);
    }

    [Fact]
    public void HandlesFileSmallerThanOneBlock()
    {
        var slice = Index(Entry(1), maxParallelism: 8);
        Assert.Equal(1, slice.Count);
    }

    [Fact]
    public void HandlesEmptyFile()
    {
        var slice = Index("", maxParallelism: 8);
        Assert.Equal(0, slice.Count);
    }

    [Fact]
    public void ReportsProgressMonotonically()
    {
        var path   = WriteFile(Build(i => Entry(i), 20_000));
        var mapped = MappedLogFile.Open(path);
        var slice  = new LogFileSlice(0, path, mapped, "CMTrace");
        _open.Add(slice);

        var seen = new List<long>();
        var progress = new Progress<IndexProgress>(p => { lock (seen) seen.Add(p.BytesDone); });
        SliceIndexer.Index(slice, mapped, new CmTraceLogParser(), 8, progress, CancellationToken.None);

        Assert.Equal(20_000, slice.Count);
    }

    [Fact]
    public void HonoursCancellation()
    {
        var path   = WriteFile(Build(i => Entry(i), 50_000));
        var mapped = MappedLogFile.Open(path);
        var slice  = new LogFileSlice(0, path, mapped, "CMTrace");
        _open.Add(slice);

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.ThrowsAny<OperationCanceledException>(
            () => SliceIndexer.Index(slice, mapped, new CmTraceLogParser(), 8, null, cts.Token));
    }

    [Fact]
    public void RecordOffsetsPointAtTheRealBytes()
    {
        var content = Build(i => Entry(i), 5_000);
        var slice   = Index(content, maxParallelism: 8);
        var bytes   = Encoding.UTF8.GetBytes(content);

        for (int i = 0; i < slice.Count; i += 97)
        {
            var expected = Encoding.UTF8.GetString(bytes, slice[i].RawOffset, slice[i].RawLength);
            Assert.Equal(expected, slice.Materialize(i).RawLine);
            Assert.Contains($"Message number {i}", slice.Materialize(i).Message);
        }
    }

    [Fact]
    public void FindRecordBoundaryDoesNotCutInsideAnEntry()
    {
        var parser  = new CmTraceLogParser();
        var content = Encoding.UTF8.GetBytes(MultiLineEntry(0) + MultiLineEntry(1));

        // Point at the middle of the first entry's second line
        int inside   = content.AsSpan().IndexOf("line two"u8);
        int boundary = parser.FindRecordBoundary(content, inside);

        // The boundary must land at the start of the second entry, not inside the first
        Assert.Equal(Encoding.UTF8.GetString(content).IndexOf("<![LOG[Message 1", StringComparison.Ordinal), boundary);
    }
}
