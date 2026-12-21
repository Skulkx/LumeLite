using LumeLite.Core.Models;
using LumeLite.TUI;
using Terminal.Gui.Input;
using Xunit;

namespace LumeLite.TuiTests;

public sealed class AnalysisPanelTests : IDisposable
{
    private readonly WorkspaceFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    private static string Entry(string component, string message, int type, DateTime timestamp)
        => $"<![LOG[{message}]LOG]!><time=\"{timestamp:HH:mm:ss.fff}+000\" " +
           $"date=\"{timestamp:MM-dd-yyyy}\" component=\"{component}\" context=\"\" " +
           $"type=\"{type}\" thread=\"1\" file=\"x.cpp:1\">";

    private static string[] TaskSequenceLog()
    {
        var lines = new List<string>();
        DateTime t0 = new(2026, 12, 21, 10, 0, 0, DateTimeKind.Utc);
        for (int i = 0; i < 70; i++)
        {
            lines.Add(Entry("TSManager", $"Task sequence progress heartbeat {i}", 1, t0.AddSeconds(i + 1)));
        }
        lines.Add(Entry("TSManager", "Executing command line: setup.exe /quiet", 1, t0.AddSeconds(71)));
        lines.Add(Entry("TSManager",
            "Access is denied while downloading content {11111111-2222-3333-4444-555555555555} " +
            "from https://dp01.contoso.com/CCMContent: HTTP 403 Forbidden", 3, t0.AddSeconds(76)));
        lines.Add(Entry("TSManager", "Failed to install application Contoso Client", 3, t0.AddSeconds(81)));
        lines.Add(Entry("TSManager", "Process completed with exit code 1603.", 1, t0.AddSeconds(82)));
        lines.Add(Entry("TSManager", "Failed to run task sequence.", 3, t0.AddSeconds(83)));
        return lines.ToArray();
    }

    [Fact]
    public async Task Analysis_RunsAfterLoad_FiltersBySeverity_AndJumpsToRelatedEntry()
    {
        var ws = _fixture.Workspace;
        Assert.False(ws.IsAnalyzing);
        Assert.Empty(ws.AnalysisFindings);
        Assert.Empty(ws.VisibleAnalysisFindings);

        string path = _fixture.WriteLog("smsts.log", TaskSequenceLog());
        await ws.LoadFilesAsync([path]);
        await ws.WaitForIdleAsync();

        Assert.False(ws.IsAnalyzing);
        TuiAnalysisFinding failure = Assert.Single(ws.AnalysisFindings,
            f => f.Result.AnalyzerName == "Task Sequence Failures");
        Assert.Equal("Task sequence failed (1603)", failure.Result.Title);
        Assert.Equal("smsts.log", failure.SourceName);
        Assert.NotNull(failure.Timestamp);
        Assert.Equal(TuiAnalysisSeverityFilter.All, ws.AnalysisSeverityFilter);
        Assert.Equal(0, ws.SelectedAnalysisIndex);

        ws.CycleAnalysisSeverityFilter();
        Assert.Equal(TuiAnalysisSeverityFilter.Critical, ws.AnalysisSeverityFilter);
        Assert.All(ws.VisibleAnalysisFindings,
            f => Assert.True(f.Result.Severity.IsAtLeastError()));
        int failureIndex = ws.VisibleAnalysisFindings.ToList()
            .FindIndex(f => f.Result.AnalyzerName == "Task Sequence Failures");
        Assert.True(failureIndex >= 0);
        ws.SelectAnalysisIndex(failureIndex);

        Assert.True(ws.JumpToSelectedAnalysisEntry());
        Assert.False(ws.FollowTail);
        Assert.Contains("Process completed with exit code 1603", ws.SelectedEntry?.Message);

        ws.CycleAnalysisSeverityFilter();
        Assert.Equal(TuiAnalysisSeverityFilter.Warning, ws.AnalysisSeverityFilter);
        Assert.Empty(ws.VisibleAnalysisFindings);
        Assert.Equal(-1, ws.SelectedAnalysisIndex);
        Assert.Null(ws.SelectedAnalysisFinding);

        ws.CycleAnalysisSeverityFilter();
        Assert.Equal(TuiAnalysisSeverityFilter.All, ws.AnalysisSeverityFilter);
        Assert.Contains(ws.VisibleAnalysisFindings,
            f => f.Result.AnalyzerName == "Task Sequence Failures");
    }

    [Fact]
    public async Task AnalysisPane_F2ShowsFindings_FilterDetailsAndJump()
    {
        string path = _fixture.WriteLog("smsts.log", TaskSequenceLog());
        var ws = _fixture.Workspace;
        await ws.LoadFilesAsync([path]);
        await ws.WaitForIdleAsync();

        using var ui = new UiTestSession(ws);
        ui.Step("showAnalysis", view => view.NewKeyDownEvent(Key.F2));
        ui.Capture("analysisPane");
        ui.Step("filterCritical", view => view.NewKeyDownEvent(new Key('t')));
        ui.Capture("analysisCritical");
        ui.Step("detail", view => view.NewKeyDownEvent(Key.Enter));
        ui.Capture("findingDetail");
        ui.Step("jumpFromDetail", view => view.NewKeyDownEvent(new Key('j')));
        ui.Capture("afterJump");
        ui.Note("selectedAfterJump", _ => ws.SelectedEntry?.Message ?? "");
        ui.Step("backToStats", view => view.NewKeyDownEvent(Key.F2));
        ui.Capture("statisticsPane");
        ui.Run(120, 30);

        Assert.Contains("Analysis", ui.Screens["analysisPane"]);
        Assert.Contains("Task sequence failed", ui.Screens["analysisPane"]);
        Assert.Contains("Critical", ui.Screens["analysisCritical"]);
        Assert.Contains("DESCRIPTION", ui.Screens["findingDetail"]);
        Assert.Contains("SUGGESTED FIX", ui.Screens["findingDetail"]);
        Assert.Contains("J Jump", ui.Screens["findingDetail"]);
        Assert.Contains("Process completed", ui.Screens["afterJump"]);
        Assert.Equal("Process completed with exit code 1603.", ui.Notes["selectedAfterJump"]);
        Assert.Contains("Statistics", ui.Screens["statisticsPane"]);
    }
}
