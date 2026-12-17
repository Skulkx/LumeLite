using System.Text;
using LumeLite.Plugins.Parsers;
using LumeLite.Core.Services;
using LumeLite.Core.Storage;
using Xunit;

namespace LumeLite.Tests.Storage;

/// <summary>
/// Covers the seam the chart depends on: the view model only knows a file path, so the focus
/// buckets are only ever filled if <see cref="LogService.GetSliceIndex"/> resolves that path
/// to the slice the engine scans. The engine tests set the index directly and would not
/// notice this link breaking.
/// </summary>
public class FocusSliceResolutionTests : IDisposable
{
    private readonly List<string> _temp = new();
    private readonly LogService _service;

    public FocusSliceResolutionTests()
    {
        var parsers = new Core.Interfaces.ILogParser[]
        {
            new CmTraceLogParser(),
            new SyslogParser(),
            new UniversalTextLogParser(),
        };
        _service = new LogService(new ParserRegistry(parsers), new AnalyzerRegistry([]));
    }

    private string WriteFile(string content)
    {
        var p = Path.Combine(Path.GetTempPath(), $"mlv2-{Guid.NewGuid():N}.log");
        File.WriteAllText(p, content, new UTF8Encoding(false));
        _temp.Add(p);
        return p;
    }

    public void Dispose()
    {
        _service.Dispose();
        foreach (var p in _temp) { try { File.Delete(p); } catch { /* best effort */ } }
    }

    [Fact]
    public async Task FocusBucketsCountOnlyThePathThatWasFocused()
    {
        var a = new StringBuilder();
        var b = new StringBuilder();
        for (int i = 0; i < 60; i++)
        {
            a.AppendLine($"2026-07-30 08:{i:D2}:10 INFO  from-a {i}");
            b.AppendLine($"2026-07-30 08:{i:D2}:40 ERROR from-b {i}");
        }

        string pathA = WriteFile(a.ToString());
        string pathB = WriteFile(b.ToString());

        await _service.LoadFileAsync(pathA);
        await _service.LoadFileAsync(pathB);

        int sliceA = _service.GetSliceIndex(pathA);
        int sliceB = _service.GetSliceIndex(pathB);
        Assert.True(sliceA >= 0 && sliceB >= 0 && sliceA != sliceB);

        var spec = new FilterSpec
        {
            VisibleSliceMask  = (1UL << sliceA) | (1UL << sliceB),
            FocusedSliceIndex = sliceA,
        };

        var result = FilterEngine.Apply(_service.Store, spec, CancellationToken.None);

        int total = 0, focus = 0, focusErrors = 0;
        foreach (var bucket in result.Buckets)
        {
            total       += bucket.Count;
            focus       += bucket.FocusCount;
            focusErrors += bucket.FocusError;
        }

        Assert.Equal(120, total);
        Assert.Equal(60, focus);
        // Every error line belongs to the other source, so the focused share carries none.
        Assert.Equal(0, focusErrors);

        // Focusing must not remove a row: the result still holds both sources.
        Assert.Equal(120, result.Count);
    }

    [Fact]
    public async Task AnUnknownPathLeavesTheFocusBucketsEmpty()
    {
        string path = WriteFile("2026-07-30 08:00:10 INFO  only-line\n");
        await _service.LoadFileAsync(path);

        Assert.Equal(-1, _service.GetSliceIndex(@"C:\never-loaded.log"));

        var spec = new FilterSpec { FocusedSliceIndex = _service.GetSliceIndex(@"C:\never-loaded.log") };
        var result = FilterEngine.Apply(_service.Store, spec, CancellationToken.None);

        int focus = 0;
        foreach (var bucket in result.Buckets) focus += bucket.FocusCount;
        Assert.Equal(0, focus);
        Assert.Equal(1, result.Count);
    }
}
