using LumeLite.Core.Interfaces;
using LumeLite.Core.Services;
using LumeLite.Plugins.Parsers;
using LumeLite.WPF.ViewModels;
using Xunit;

namespace LumeLite.Tests.ViewModels;

public class LogFileDialogFilterTests
{
    [Fact]
    public void WithoutParsers_AllFilesIsTheDefaultFilter()
    {
        string filter = LogFileDialogFilter.Build([]);

        Assert.Equal(
            "All Files (*.*)|*.*|Performance Logs (*.csv, *.blg)|*.csv;*.blg",
            filter);
    }

    [Fact]
    public void OnlyLoadedParsersContributeFiltersAndExtensions()
    {
        var registry = new ParserRegistry(new ILogParser[]
        {
            new UniversalTextLogParser(),
            new CmTraceLogParser(),
            new LogcatParser(),
        });

        string filter = LogFileDialogFilter.Build(registry.Parsers);

        Assert.Contains(
            "All Supported Log Files|*.csv;*.blg;*.log;*.txt;*.logcat;*.lo_;*.out|",
            filter);
        Assert.Contains("Android Logcat (*.log, *.txt, *.logcat)|*.log;*.txt;*.logcat", filter);
        Assert.Contains("CMTrace (*.log, *.lo_)|*.log;*.lo_", filter);
        Assert.Contains("Universal Text (*.log, *.txt, *.out)|*.log;*.txt;*.out", filter);
        Assert.DoesNotContain(".evtx", filter);
        Assert.DoesNotContain("Syslog", filter);
        Assert.DoesNotContain("JSON", filter);
        Assert.EndsWith("|All Files (*.*)|*.*", filter);
    }
}
