using System.Text;
using System.Text.RegularExpressions;
using LumeLite.Core.Interfaces;
using LumeLite.Core.Models;
using LumeLite.Core.Services;
using LumeLite.Plugins.Parsers;
using Xunit;

namespace LumeLite.Tests.Services;

/// <summary>
/// Guards the security-audit fix for user-supplied regex patterns: a catastrophic
/// pattern must give up after the shared timeout instead of freezing the UI/PowerShell.
/// </summary>
public class RegexSafetyTests : IDisposable
{
    private readonly List<string> _temp = new();
    private readonly List<LogService> _services = new();

    private static string CatastrophicSubject => new string('a', 36) + "!";

    private LogService Load(string content)
    {
        string path = Path.Combine(Path.GetTempPath(), $"mlv2-{Guid.NewGuid():N}.log");
        File.WriteAllText(path, content, new UTF8Encoding(false));
        _temp.Add(path);

        var svc = new LogService(
            new ParserRegistry(new ILogParser[] { new UniversalTextLogParser() }),
            new AnalyzerRegistry([]));
        _services.Add(svc);
        svc.LoadFileAsync(path).GetAwaiter().GetResult();
        return svc;
    }

    public void Dispose()
    {
        foreach (var svc in _services) svc.Dispose();
        foreach (var path in _temp) { try { File.Delete(path); } catch { /* best effort */ } }
    }

    [Fact]
    public void CatastrophicSearchRegexTimesOutAndPublishesNoMatches()
    {
        var svc = Load(CatastrophicSubject + "\n");
        int[] order = Enumerable.Range(0, svc.Store.TotalCount).ToArray();
        var search = new SearchService();

        Assert.Throws<RegexMatchTimeoutException>(
            () => search.Search(svc.Store, order, "(a+)+$", useRegex: true));

        Assert.Equal(0, search.MatchCount);
        Assert.Equal(0, search.TotalMatchCount);
        Assert.Equal(-1, search.CurrentIndex);
    }

    [Fact]
    public void OrdinaryRegexSearchStillFindsMatches()
    {
        var svc = Load("2026-01-01 10:00:00 INFO timeout here\n2026-01-01 10:00:01 INFO fine\n");
        int[] order = Enumerable.Range(0, svc.Store.TotalCount).ToArray();
        var search = new SearchService();

        search.Search(svc.Store, order, "timeout", useRegex: true);

        Assert.Equal(1, search.MatchCount);
        Assert.Equal(1, search.TotalMatchCount);
    }

    [Fact]
    public void CatastrophicHighlightRegexIsSkippedAndOtherRulesStillApply()
    {
        var highlighter = new HighlightService();
        highlighter.SetRules(
        [
            new HighlightRule
            {
                IsEnabled = true,
                MatchMode = TriggerMatchMode.Regex,
                Pattern = "(a+)+$",
                ForegroundColorHex = "#FFFF0000",
                BackgroundColorHex = "#00000000",
                Priority = 1,
            },
            new HighlightRule
            {
                IsEnabled = true,
                MatchMode = TriggerMatchMode.Contains,
                Pattern = "match-me",
                ForegroundColorHex = "#FF00FF00",
                BackgroundColorHex = "#00000000",
                Priority = 2,
            },
        ]);

        var entry = new LogEntry
        {
            Message = CatastrophicSubject,
            RawLine = CatastrophicSubject,
        };

        Assert.Null(highlighter.Evaluate(entry));
        // Second evaluation must not pay the timeout again; the Contains rule stays active.
        var second = highlighter.Evaluate(entry);
        Assert.Null(second);

        entry.Message = CatastrophicSubject + " match-me";
        var matched = highlighter.Evaluate(entry);
        Assert.NotNull(matched);
        Assert.Equal("#FF00FF00", matched!.ForegroundHex);
    }
}
