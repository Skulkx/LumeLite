using System.Text;
using LumeLite.Core.Models;
using LumeLite.Plugins.Parsers;
using LumeLite.Core.Services;
using LumeLite.Core.Storage;
using Xunit;

namespace LumeLite.Tests.Storage;

public class LogServiceStoreTests : IDisposable
{
    private readonly List<string> _temp = new();
    private readonly LogService _service;

    public LogServiceStoreTests()
    {
        var parsers = new Core.Interfaces.ILogParser[]
        {
            new CmTraceLogParser(),
            new SyslogParser(),
            new UniversalTextLogParser(),
        };
        _service = new LogService(new ParserRegistry(parsers), new AnalyzerRegistry([]));
    }

    private string WriteFile(string content, string extension = ".log")
    {
        var p = Path.Combine(Path.GetTempPath(), $"mlv2-{Guid.NewGuid():N}{extension}");
        File.WriteAllText(p, content, new UTF8Encoding(false));
        _temp.Add(p);
        return p;
    }

    private static string CmEntry(int hour, int minute, string message, int type = 1) =>
        $"<![LOG[{message}]LOG]!><time=\"{hour:D2}:{minute:D2}:00.000+000\" date=\"07-30-2026\" " +
        $"component=\"CcmExec\" context=\"\" type=\"{type}\" thread=\"1\" file=\"f.cpp:1\">\n";

    public void Dispose()
    {
        _service.Dispose();
        foreach (var p in _temp) { try { File.Delete(p); } catch { /* best effort */ } }
    }

    [Fact]
    public async Task LoadFileAsyncPopulatesStore()
    {
        var path = WriteFile(CmEntry(8, 0, "first") + CmEntry(9, 0, "second"));
        int count = await _service.LoadFileAsync(path);

        Assert.Equal(2, count);
        Assert.Equal(2, _service.Store.TotalCount);
        Assert.Equal("first",  _service.Store.MaterializeAt(0).Message);
        Assert.Equal("second", _service.Store.MaterializeAt(1).Message);
    }

    [Fact]
    public async Task TimestampsSurviveTheWholePipeline()
    {
        var path = WriteFile(CmEntry(14, 23, "hello"));
        await _service.LoadFileAsync(path);

        var e = _service.Store.MaterializeAt(0);
        Assert.NotNull(e.Timestamp);
        Assert.Equal(new DateTime(2026, 7, 30, 14, 23, 0, DateTimeKind.Utc).ToLocalTime(), e.Timestamp);
    }

    [Fact]
    public async Task RaisesSourceIndexedOnce()
    {
        var path = WriteFile(CmEntry(8, 0, "x"));
        var raised = new List<LogFileSlice>();
        _service.SourceIndexed += s => raised.Add(s);

        await _service.LoadFileAsync(path);

        Assert.Single(raised);
        Assert.Equal(path, raised[0].FilePath);
    }

    [Fact]
    public async Task RaisesSourcesChanged()
    {
        var path = WriteFile(CmEntry(8, 0, "x"));
        int changed = 0;
        _service.SourcesChanged += () => changed++;

        await _service.LoadFileAsync(path);
        Assert.Equal(1, changed);
    }

    [Fact]
    public async Task LoadingTwoFilesMergesThemInTimeOrder()
    {
        var a = WriteFile(CmEntry(8, 0, "a-early") + CmEntry(16, 0, "a-late"));
        var b = WriteFile(CmEntry(12, 0, "b-middle"));

        await _service.LoadFileAsync(a);
        await _service.LoadFileAsync(b);

        Assert.Equal(3, _service.Store.TotalCount);
        Assert.Equal("a-early",  _service.Store.MaterializeAt(0).Message);
        Assert.Equal("b-middle", _service.Store.MaterializeAt(1).Message);
        Assert.Equal("a-late",   _service.Store.MaterializeAt(2).Message);
    }

    [Fact]
    public async Task EachSourceGetsItsOwnColour()
    {
        await _service.LoadFileAsync(WriteFile(CmEntry(8, 0, "x")));
        await _service.LoadFileAsync(WriteFile(CmEntry(9, 0, "y")));

        var colours = _service.GetSources().Select(s => s.ColorHex).ToList();
        Assert.Equal(2, colours.Distinct().Count());
    }

    /// <summary>
    /// The row marker binds straight to the entry. Resolving it in the view instead meant
    /// a per-row lookup against a collection whose reference never changes, so the binding
    /// silently kept its first (empty) value and the marker column stayed blank.
    /// </summary>
    [Fact]
    public async Task MaterialisedEntriesCarryTheirSourceColour()
    {
        var a = WriteFile(CmEntry(8, 0, "from-a"));
        var b = WriteFile(CmEntry(9, 0, "from-b"));
        await _service.LoadFileAsync(a);
        await _service.LoadFileAsync(b);

        var first  = _service.Store.MaterializeAt(0);
        var second = _service.Store.MaterializeAt(1);

        Assert.False(string.IsNullOrEmpty(first.SourceColorHex));
        Assert.False(string.IsNullOrEmpty(second.SourceColorHex));
        Assert.NotEqual(first.SourceColorHex, second.SourceColorHex);

        // ...and it is the colour the file list shows for that same file.
        foreach (var source in _service.GetSources())
        {
            var entry = source.FilePath == a ? first : second;
            Assert.Equal(source.ColorHex, entry.SourceColorHex);
        }
    }

    [Fact]
    public async Task RemoveSourceDropsSliceAndRebuildsOrder()
    {
        var a = WriteFile(CmEntry(8, 0, "a"));
        var b = WriteFile(CmEntry(9, 0, "b"));
        await _service.LoadFileAsync(a);
        await _service.LoadFileAsync(b);
        Assert.Equal(2, _service.Store.TotalCount);

        _service.RemoveSource(a);

        Assert.Equal(1, _service.Store.TotalCount);
        Assert.Equal("b", _service.Store.MaterializeAt(0).Message);
        Assert.Single(_service.GetSources());
    }

    [Fact]
    public async Task DuplicateLoadIsIgnored()
    {
        var path = WriteFile(CmEntry(8, 0, "x"));
        Assert.Equal(1, await _service.LoadFileAsync(path));
        Assert.Equal(0, await _service.LoadFileAsync(path));
        Assert.Equal(1, _service.Store.TotalCount);
    }

    [Fact]
    public async Task StreamEntriesYieldsAllRowsOfOneSource()
    {
        var a = WriteFile(CmEntry(8, 0, "a1") + CmEntry(9, 0, "a2"));
        var b = WriteFile(CmEntry(10, 0, "b1"));
        await _service.LoadFileAsync(a);
        await _service.LoadFileAsync(b);

        Assert.Equal(new[] { "a1", "a2" }, _service.StreamEntries(a).Select(e => e.Message));
        Assert.Equal(new[] { "b1" },       _service.StreamEntries(b).Select(e => e.Message));
    }

    [Fact]
    public async Task StreamEntriesIsLazy()
    {
        var path = WriteFile(string.Concat(Enumerable.Range(0, 500).Select(i => CmEntry(8, 0, $"m{i}"))));
        await _service.LoadFileAsync(path);

        // Taking one entry must not materialise the rest
        var first = _service.StreamEntries(path).First();
        Assert.Equal("m0", first.Message);
    }

    [Fact]
    public void StreamEntriesOnUnknownPathIsEmpty()
        => Assert.Empty(_service.StreamEntries(@"C:\nope.log"));

    [Fact]
    public async Task ReportsProgressAndCompletion()
    {
        var path = WriteFile(string.Concat(Enumerable.Range(0, 200).Select(i => CmEntry(8, 0, $"m{i}"))));
        var reports = new List<LoadProgress>();
        _service.LoadProgressChanged += p => { lock (reports) reports.Add(p); };

        await _service.LoadFileAsync(path);

        Assert.NotEmpty(reports);
        Assert.Contains(reports, r => r.IsComplete);
        Assert.Equal(200, reports.Last(r => r.IsComplete).EntriesParsed);
    }

    [Fact]
    public async Task RecordsParserNameOnTheSource()
    {
        var path = WriteFile(CmEntry(8, 0, "x"));
        await _service.LoadFileAsync(path);
        Assert.Equal("CMTrace", _service.GetSources().Single().ParserName);
    }

    [Fact]
    public async Task FallsBackToUniversalTextForUnrecognisedContent()
    {
        var path = WriteFile("2026-07-30 14:23:45 ERROR nothing cmtrace about this\n");
        await _service.LoadFileAsync(path);

        Assert.Equal("Universal Text", _service.GetSources().Single().ParserName);
        Assert.Equal(LogLevel.Error, _service.Store.MaterializeAt(0).Level);
    }

    [Fact]
    public async Task UsesLegacyAdapterForNonSpanParsers()
    {
        var path = WriteFile("Jan 15 10:30:45 myhost sshd[1234]: accepted password\n", ".log");
        await _service.LoadFileAsync(path);

        Assert.Equal(1, _service.Store.TotalCount);
        Assert.Contains("accepted password", _service.Store.MaterializeAt(0).Message);
    }

    [Fact]
    public async Task GetSliceIndexResolvesLoadedPaths()
    {
        var path = WriteFile(CmEntry(8, 0, "x"));
        await _service.LoadFileAsync(path);

        Assert.True(_service.GetSliceIndex(path) >= 0);
        Assert.Equal(-1, _service.GetSliceIndex(@"C:\nope.log"));
    }

    [Fact]
    public async Task EmptyFileLoadsWithoutEntries()
    {
        var path = WriteFile("");
        Assert.Equal(0, await _service.LoadFileAsync(path));
        Assert.Equal(0, _service.Store.TotalCount);
    }

    [Fact]
    public async Task SliceCountsAreAvailableForBadges()
    {
        var path = WriteFile(CmEntry(8, 0, "ok") + CmEntry(9, 0, "bad", type: 3) + CmEntry(10, 0, "hmm", type: 2));
        await _service.LoadFileAsync(path);

        var slice = _service.Store.Slices.Single();
        Assert.Equal(1, slice.ErrorCount);
        Assert.Equal(1, slice.WarningCount);
    }

    [Fact]
    public async Task RejectsMissingFile()
        => await Assert.ThrowsAnyAsync<Exception>(
            () => _service.LoadFileAsync(Path.Combine(Path.GetTempPath(), $"missing-{Guid.NewGuid():N}.log")));

    [Fact]
    public async Task LiveTailAppendsNewRecords()
    {
        var path = WriteFile(CmEntry(8, 0, "first"));
        await _service.LoadFileAsync(path, liveMode: true);
        Assert.Equal(1, _service.Store.TotalCount);

        var appended = new List<(int Slice, int From, int Count)>();
        _service.RecordsAppended += (s, f, c) => { lock (appended) appended.Add((s, f, c)); };

        File.AppendAllText(path, CmEntry(9, 0, "second"), new UTF8Encoding(false));

        // FileSystemWatcher is asynchronous; poll briefly rather than sleeping blindly
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline && _service.Store.TotalCount < 2)
            await Task.Delay(50);

        Assert.Equal(2, _service.Store.TotalCount);
        Assert.Equal("second", _service.Store.MaterializeAt(1).Message);
        Assert.NotEmpty(appended);
    }
}
