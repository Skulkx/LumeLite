using LumeLite.Core.Models;
using LumeLite.TUI;
using Terminal.Gui.Input;
using Xunit;

namespace LumeLite.TuiTests;

public sealed class UiTests : IDisposable
{
    private readonly WorkspaceFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    private async Task<string> LoadOneAsync()
    {
        string first = _fixture.WriteLog("app.log", SampleLogs.Mixed());
        await _fixture.Workspace.LoadFilesAsync([first]);
        await _fixture.Workspace.WaitForIdleAsync();
        return first;
    }

    [Fact]
    public async Task WideScreen_DrawsAllPanesAndLogRows()
    {
        await LoadOneAsync();
        using var ui = new UiTestSession(_fixture.Workspace);
        ui.Capture("initial");
        ui.Run(120, 30);

        string screen = ui.Screens["initial"];
        Assert.Equal(30, screen.Split('\n').Length);
        Assert.Contains("Protokoll", screen);
        Assert.Contains("Statistik", screen);
        Assert.Contains("Zeitachse", screen);
        Assert.Contains("Timeout while connecting", screen);
        Assert.Contains("Timeout while calling api", screen);
        Assert.Contains("Auto-Scroll aktiv", screen);
        Assert.Contains("Server started", screen);
    }

    [Fact]
    public async Task Keyboard_DrivesSearchFilterStatsTimelineHelpAndDetail()
    {
        await LoadOneAsync();
        var ws = _fixture.Workspace;
        using var ui = new UiTestSession(ws);

        ui.Step("searchInput", view =>
        {
            view.NewKeyDownEvent(new Key('/'));
            UiTestSession.Type(view, "timeout");
        });
        ui.Step("searchCommitted", view => view.NewKeyDownEvent(Key.Enter));
        ui.WaitIdle("afterSearch");
        ui.Note("selectedAfterSearch", _ => ws.SelectedEntry?.Message ?? "");

        ui.Step("nextMatch", view => view.NewKeyDownEvent(new Key('n')));
        ui.Capture("afterNext");
        ui.Step("previousMatch", view => view.NewKeyDownEvent(Key.N.WithShift));
        ui.Capture("afterPrevious");

        ui.Step("filterInput", view =>
        {
            view.NewKeyDownEvent(new Key('f'));
            UiTestSession.Type(view, "Db");
            view.NewKeyDownEvent(Key.Enter);
        });
        ui.WaitIdle("afterFilter");
        ui.Note("selectedAfterFilter", _ => ws.SelectedEntry?.Message ?? "");

        ui.Step("toStats", view => view.NewKeyDownEvent(Key.Tab));
        ui.Capture("statsFocused");
        ui.Step("hideError", view =>
        {
            view.NewKeyDownEvent(Key.CursorDown);
            view.NewKeyDownEvent(Key.Space);
        });
        ui.WaitIdle("afterErrorHidden");
        ui.Note("errorHidden", _ => (!ws.IsLevelVisible(LogLevel.Error)).ToString());
        ui.Step("showError", view => view.NewKeyDownEvent(Key.Space));
        ui.WaitIdle("afterErrorShown");

        ui.Step("toTimeline", view => view.NewKeyDownEvent(Key.Tab));
        ui.Capture("timelineFocused");
        ui.Step("extendTimeSelection", view =>
        {
            view.NewKeyDownEvent(Key.CursorLeft.WithShift);
            view.NewKeyDownEvent(Key.CursorLeft.WithShift);
        });
        ui.Capture("timeSelected");
        ui.Step("applyTimeFilter", view => view.NewKeyDownEvent(Key.Enter));
        ui.WaitIdle("afterTimeFilter");
        ui.Note("hasTimeFilter", _ => ws.HasActiveTimeRange.ToString());
        ui.Step("clearTimeFilter", view => view.NewKeyDownEvent(Key.Esc));
        ui.WaitIdle("afterTimeCleared");
        ui.Note("hasTimeFilterAfterEsc", _ => ws.HasActiveTimeRange.ToString());

        ui.Step("releaseMouse", view => view.NewKeyDownEvent(new Key('m')));
        ui.Capture("mouseReleased");
        ui.Step("recaptureMouse", view => view.NewKeyDownEvent(new Key('m')));
        ui.Capture("mouseRecaptured");

        ui.Step("help", view => view.NewKeyDownEvent(Key.F1));
        ui.Capture("helpOpen");
        ui.Step("helpClose", view => view.NewKeyDownEvent(Key.Esc));
        ui.Step("menu", view => view.NewKeyDownEvent(Key.F10));
        ui.Capture("menuOpen");
        ui.Step("menuClose", view => view.NewKeyDownEvent(Key.Esc));

        ui.Step("backToLogs", view =>
        {
            view.NewKeyDownEvent(Key.Tab);
            view.NewKeyDownEvent(Key.Tab);
        });
        ui.Capture("logsFocusedAgain");
        ui.Step("detail", view => view.NewKeyDownEvent(Key.Enter));
        ui.Capture("detailOpen");
        ui.Step("detailClose", view => view.NewKeyDownEvent(Key.Esc));

        ui.Run(120, 30);

        Assert.Contains("Suche: timeout", ui.Screens["searchInput"]);
        Assert.Contains("Suche \"timeout\" 1/2", ui.Screens["afterSearch"]);
        Assert.Equal("Timeout while connecting", ui.Notes["selectedAfterSearch"]);
        Assert.Contains("Suche \"timeout\" 2/2", ui.Screens["afterNext"]);
        Assert.Contains("Suche \"timeout\" 1/2", ui.Screens["afterPrevious"]);

        Assert.Contains("Filter \"Db\"", ui.Screens["afterFilter"]);
        Assert.Contains("2/6 Einträge", ui.Screens["afterFilter"]);
        Assert.Contains("Suche \"timeout\" 1/1", ui.Screens["afterFilter"]);
        Assert.Equal("Timeout while connecting", ui.Notes["selectedAfterFilter"]);

        Assert.Contains("Level an/aus", ui.Screens["statsFocused"]);
        Assert.Equal("True", ui.Notes["errorHidden"]);
        Assert.Contains("1/6 Einträge", ui.Screens["afterErrorHidden"]);
        Assert.Contains("Suche \"timeout\" 0 Treffer", ui.Screens["afterErrorHidden"]);
        Assert.Contains("2/6 Einträge", ui.Screens["afterErrorShown"]);

        Assert.Contains("Anwenden", ui.Screens["timelineFocused"]);
        Assert.Contains("Zeitachse · Auswahl", ui.Screens["timeSelected"]);
        Assert.Equal("True", ui.Notes["hasTimeFilter"]);
        Assert.Contains("Zeitachse · Filter", ui.Screens["afterTimeFilter"]);
        Assert.Equal("False", ui.Notes["hasTimeFilterAfterEsc"]);
        Assert.DoesNotContain("Zeitachse · Filter", ui.Screens["afterTimeCleared"]);

        Assert.Contains("Maus freigegeben", ui.Screens["mouseReleased"]);
        Assert.DoesNotContain("Maus freigegeben", ui.Screens["mouseRecaptured"]);
        Assert.Contains("Hilfe und Tastenbelegung", ui.Screens["helpOpen"]);
        Assert.Contains("Dateien öffnen", ui.Screens["menuOpen"]);
        Assert.Contains("Detail", ui.Screens["logsFocusedAgain"]);
        Assert.Contains("MELDUNG", ui.Screens["detailOpen"]);
        Assert.Contains("ROHZEILE", ui.Screens["detailOpen"]);
        Assert.DoesNotContain("ROHZEILE", ui.Screens["detailClose"]);
    }

    [Fact]
    public async Task Timeline_PendingSelection_DrawsVisibleTintedFrame()
    {
        await LoadOneAsync();
        var ws = _fixture.Workspace;
        using var ui = new UiTestSession(ws);
        string tint = TuiTheme.SelectBg.Rgba.ToString();

        ui.Step("toTimeline", view =>
        {
            view.NewKeyDownEvent(Key.Tab);
            view.NewKeyDownEvent(Key.Tab);
        });
        ui.Capture("before");
        ui.Note("tintedBefore", _ => CountTimelineCellsWithBackground(ui, tint));

        ui.Step("select", view =>
        {
            view.NewKeyDownEvent(Key.CursorLeft.WithShift);
            view.NewKeyDownEvent(Key.CursorLeft.WithShift);
        });
        ui.Capture("selected");
        ui.Note("tintedSelected", _ => CountTimelineCellsWithBackground(ui, tint));
        ui.Step("cancel", view => view.NewKeyDownEvent(Key.Esc));
        ui.WaitIdle("cleared");
        ui.Capture("cleared");
        ui.Note("tintedCleared", _ => CountTimelineCellsWithBackground(ui, tint));

        ui.Run(120, 30);

        Assert.Equal("0", ui.Notes["tintedBefore"]);
        Assert.NotEqual("0", ui.Notes["tintedSelected"]);
        Assert.DoesNotContain("┏", ui.Screens["before"]);
        Assert.DoesNotContain("┗", ui.Screens["before"]);

        // Die offene Auswahl ist als Rahmen aus Eck- und Seitenzeichen erkennbar.
        string selected = ui.Screens["selected"];
        Assert.Contains("┏", selected);
        Assert.Contains("┓", selected);
        Assert.Contains("┗", selected);
        Assert.Contains("┛", selected);
        Assert.Contains("┃", selected);

        // Nach Esc verschwinden Rahmen und Tint wieder.
        Assert.DoesNotContain("┏", ui.Screens["cleared"]);
        Assert.Equal("0", ui.Notes["tintedCleared"]);
    }

    private static string CountTimelineCellsWithBackground(UiTestSession ui, string rgba)
    {
        int count = 0;
        for (int row = 23; row <= 25; row++)
            for (int column = 31; column <= 118; column++)
                if ((ui.BackgroundAt(column, row)?.Rgba.ToString() ?? string.Empty) == rgba)
                    count++;
        return count.ToString();
    }

    [Fact]
    public async Task AutoScroll_G_JumpsToTheLastRow_EvenAfterScrollingToTheTop()
    {
        string path = _fixture.WriteLog("many.log",
            Enumerable.Range(0, 40)
                .Select(i => $"2026-12-15 10:00:{i:00},000 INFO [Web] - Row {i:00}")
                .ToArray());
        var ws = _fixture.Workspace;
        await ws.LoadFilesAsync([path]);
        await ws.WaitForIdleAsync();

        using var ui = new UiTestSession(ws);
        ui.Step("toTop", view => view.NewKeyDownEvent(Key.Home));
        ui.Capture("top");
        ui.Note("topState", _ => $"{ws.FollowTail}|{ws.SelectedPosition}|{ws.ScrollTop}");

        // Auch das ungeshiftete G muss ans Ende springen, nicht an den Anfang.
        ui.Step("lowerG", view => view.NewKeyDownEvent(new Key('g')));
        ui.Capture("afterLowerG");
        ui.Note("lowerGState", _ => $"{ws.FollowTail}|{ws.SelectedPosition}|{ws.ScrollTop}");

        ui.Step("toTopAgain", view => view.NewKeyDownEvent(Key.Home));
        ui.Step("upperG", view => view.NewKeyDownEvent(new Key('G')));
        ui.Capture("afterUpperG");
        ui.Note("upperGState", _ => $"{ws.FollowTail}|{ws.SelectedPosition}|{ws.ScrollTop}");

        ui.Run(120, 30);

        Assert.Contains("Auto-Scroll pausiert", ui.Screens["top"]);
        Assert.Contains("Row 00", ui.Screens["top"]);
        Assert.DoesNotContain("Row 39", ui.Screens["top"]);
        Assert.Equal("False|0|0", ui.Notes["topState"]);

        Assert.Contains("Auto-Scroll aktiv", ui.Screens["afterLowerG"]);
        Assert.Contains("Row 39", ui.Screens["afterLowerG"]);
        Assert.DoesNotContain("Row 00", ui.Screens["afterLowerG"]);
        Assert.Equal("True|39|22", ui.Notes["lowerGState"]);

        Assert.Contains("Auto-Scroll aktiv", ui.Screens["afterUpperG"]);
        Assert.Contains("Row 39", ui.Screens["afterUpperG"]);
        Assert.Equal("True|39|22", ui.Notes["upperGState"]);
    }

    [Fact]
    public async Task Popups_HaveCloseButtonTopRight_AndMouseClickClosesThem()
    {
        await LoadOneAsync();
        using var ui = new UiTestSession(_fixture.Workspace);

        ui.Step("openDetail", view => view.NewKeyDownEvent(Key.Enter));
        ui.Capture("detail");
        ui.Step("closeDetail", view => UiTestSession.Click(view, 112, 2));
        ui.Capture("detailClosed");

        ui.Step("openMenu", view => view.NewKeyDownEvent(Key.F10));
        ui.Capture("menu");
        ui.Step("closeMenu", view => UiTestSession.Click(view, 24, 1));
        ui.Capture("menuClosed");

        ui.Step("openHelp", view => view.NewKeyDownEvent(Key.F1));
        ui.Capture("help");
        ui.Step("closeHelp", view => UiTestSession.Click(view, 112, 2));
        ui.Capture("helpClosed");

        ui.Run(120, 30);

        Assert.Contains("×", ui.Screens["detail"]);
        Assert.Contains("ROHZEILE", ui.Screens["detail"]);
        Assert.DoesNotContain("ROHZEILE", ui.Screens["detailClosed"]);

        Assert.Contains("×", ui.Screens["menu"]);
        Assert.Contains("Dateien öffnen", ui.Screens["menu"]);
        Assert.DoesNotContain("Dateien öffnen", ui.Screens["menuClosed"]);

        Assert.Contains("×", ui.Screens["help"]);
        Assert.Contains("Hilfe und Tastenbelegung", ui.Screens["help"]);
        Assert.DoesNotContain("Hilfe und Tastenbelegung", ui.Screens["helpClosed"]);
    }

    [Fact]
    public async Task Mouse_ClickHandlesSearchFooterLogRowsSourceVisibilityAndStatsLevels()
    {
        await LoadOneAsync();
        var ws = _fixture.Workspace;
        using var ui = new UiTestSession(ws);

        // Logs are focused initially: footer hint "/ Suche" starts at column 25 on the last row.
        ui.Step("footerSearch", view => UiTestSession.Click(view, 27, 29));
        ui.Capture("searchPrompt");
        ui.Step("cancelEditor", view => view.NewKeyDownEvent(Key.Esc));

        // First log row is screen row 3, the second row is 4; click row 2.
        ui.Step("clickLogRow", view => UiTestSession.Click(view, 40, 4));
        ui.Note("selectedAfterClick", _ => $"{ws.SelectedPosition}|{ws.FollowTail}");
        ui.Capture("logClicked");

        ui.Step("doubleClickLogRow", view => UiTestSession.DoubleClick(view, 40, 4));
        ui.Capture("doubleClickDetail");
        ui.Step("closeDetail", view => view.NewKeyDownEvent(Key.Esc));

        // The first source's visibility icon is at pane column 3, row 2.
        ui.Step("hideSource", view => UiTestSession.Click(view, 3, 2));
        ui.WaitIdle("sourceHidden");
        ui.Note("countHidden", _ => ws.FilteredCount.ToString());
        ui.Step("showSource", view => UiTestSession.Click(view, 3, 2));
        ui.WaitIdle("sourceShown");
        ui.Note("countShown", _ => ws.FilteredCount.ToString());

        // Statistics lines: five summary rows, Level header, then Critical and Error at screen rows 8 and 9.
        ui.Step("hideError", view => UiTestSession.Click(view, 95, 9));
        ui.WaitIdle("errorHiddenByClick");
        ui.Note("errorHidden", _ => (!ws.IsLevelVisible(LogLevel.Error)).ToString());
        ui.Step("showError", view => UiTestSession.Click(view, 95, 9));
        ui.WaitIdle("errorShownByClick");

        // The timeline bars occupy columns 31..118 and rows 23..25; click then Shift+click.
        ui.Step("clickTimeline", view => UiTestSession.Click(view, 40, 25));
        ui.Capture("timelineClicked");
        ui.Step("shiftClickTimeline", view => UiTestSession.Click(view, 80, 25, shift: true));
        ui.Capture("timelineRange");

        ui.Run(120, 30);

        Assert.Contains("Suche:", ui.Screens["searchPrompt"]);
        Assert.Equal("1|False", ui.Notes["selectedAfterClick"]);
        Assert.Contains("MELDUNG", ui.Screens["doubleClickDetail"]);
        Assert.Contains("ROHZEILE", ui.Screens["doubleClickDetail"]);
        Assert.DoesNotContain("ROHZEILE", ui.Screens["logClicked"]);

        Assert.Equal("0", ui.Notes["countHidden"]);
        Assert.Contains("Keine Einträge für den aktuellen Filter.", ui.Screens["sourceHidden"]);
        Assert.Equal("6", ui.Notes["countShown"]);
        Assert.Contains("Server started", ui.Screens["sourceShown"]);

        Assert.Equal("True", ui.Notes["errorHidden"]);
        Assert.Contains("4/6 Einträge", ui.Screens["errorHiddenByClick"]);
        Assert.Contains("6/6 Einträge", ui.Screens["errorShownByClick"]);

        Assert.Contains("Anwenden", ui.Screens["timelineClicked"]);
        Assert.Contains("Zeitachse · Auswahl", ui.Screens["timelineRange"]);
        Assert.False(ws.FollowTail);
    }

    [Fact]
    public async Task ClosingSeveralSourcesViaKeyboard_RedrawsSafelyAndShowsEmptyState()
    {
        string first = _fixture.WriteLog("app.log", SampleLogs.Mixed());
        string second = _fixture.WriteLog("api.log", SampleLogs.SecondFile());
        await _fixture.Workspace.LoadFilesAsync([first, second]);
        await _fixture.Workspace.WaitForIdleAsync();
        var ws = _fixture.Workspace;
        using var ui = new UiTestSession(ws);

        ui.Step("toSources", view => view.NewKeyDownEvent(Key.Tab.WithShift));
        ui.Capture("sourcesFocused");
        ui.Step("closeFirst", view => view.NewKeyDownEvent(Key.Delete));
        ui.WaitIdle("afterFirstClose");
        ui.Note("sourcesAfterFirst", _ => ws.Sources.Count.ToString());
        ui.Capture("firstClosed");
        ui.Step("closeSecond", view => view.NewKeyDownEvent(Key.Delete));
        ui.WaitIdle("afterSecondClose");
        ui.Note("sourcesAfterSecond", _ => ws.Sources.Count.ToString());
        ui.Capture("secondClosed");

        ui.Run(120, 30);

        Assert.Contains("app.log", ui.Screens["sourcesFocused"]);
        Assert.Equal("1", ui.Notes["sourcesAfterFirst"]);
        Assert.Contains("api.log", ui.Screens["firstClosed"]);
        Assert.DoesNotContain("Timeout while connecting", ui.Screens["firstClosed"]);
        Assert.Contains("Unhandled exception", ui.Screens["firstClosed"]);
        Assert.Equal("0", ui.Notes["sourcesAfterSecond"]);
        Assert.Contains("Noch keine Einträge.", ui.Screens["secondClosed"]);
        Assert.Contains("Keine Dateien geladen", ui.Screens["secondClosed"]);
    }

    [Fact]
    public async Task PendingSourceCard_ShowsFileNamePercentAndProgressBar()
    {
        var ws = _fixture.Workspace;
        ws.BeginPendingSource(Path.Combine(_fixture.TempDirectory, "loading.log"));
        ws.ApplyPendingProgress(new LoadProgress
        {
            FileName = "loading.log",
            BytesRead = 420,
            TotalBytes = 1000,
            EntriesParsed = 4711,
        });

        using (var ui = new UiTestSession(ws))
        {
            ui.Capture("pending");
            ui.Run(120, 30);

            string screen = ui.Screens["pending"];
            Assert.Contains("loading.log", screen);
            Assert.Contains("42 %", screen);
            Assert.Contains("█", screen);
            Assert.Contains("░", screen);
        }

        // Ohne Gesamtgröße zeigt die Karte keine Prozentzahl, sondern „Lädt …“.
        ws.ApplyPendingProgress(new LoadProgress { FileName = "loading.log", BytesRead = 4096 });
        using (var indeterminate = new UiTestSession(ws))
        {
            indeterminate.Capture("pending");
            indeterminate.Run(120, 30);
            Assert.Contains("Lädt …", indeterminate.Screens["pending"]);
        }

        ws.ClearPendingSource();

        // Mit geladener Quelle steht die Karte darunter und verschwindet beim Aufräumen wieder.
        string loaded = _fixture.WriteLog("app.log", SampleLogs.Mixed());
        await ws.LoadFilesAsync([loaded]);
        await ws.WaitForIdleAsync();
        ws.BeginPendingSource(Path.Combine(_fixture.TempDirectory, "next.log"));
        ws.ApplyPendingProgress(new LoadProgress
        {
            FileName = "next.log",
            BytesRead = 250,
            TotalBytes = 1000,
        });

        using (var belowSource = new UiTestSession(ws))
        {
            belowSource.Capture("pendingBelowSource");
            belowSource.Run(120, 30);
            string screen = belowSource.Screens["pendingBelowSource"];
            Assert.Contains("app.log", screen);
            Assert.Contains("next.log", screen);
            Assert.Contains("25 %", screen);
        }

        ws.ClearPendingSource();
        using (var cleared = new UiTestSession(ws))
        {
            cleared.Capture("cleared");
            cleared.Run(120, 30);
            Assert.DoesNotContain("next.log", cleared.Screens["cleared"]);
            Assert.Contains("app.log", cleared.Screens["cleared"]);
        }
    }

    [Fact]
    public async Task EmptyState_ShowsActionsRecentFilesAndMenuHint_AndClickingARecentFileLoadsIt()
    {
        string directory = Path.Combine(Path.GetTempPath(), "mlv2-tui-empty", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string recent = Path.Combine(directory, "recent.log");
            File.WriteAllLines(recent, SampleLogs.Mixed());
            using var fixture = new WorkspaceFixture(recentFiles: [recent]);
            var ws = fixture.Workspace;

            using var ui = new UiTestSession(ws);
            ui.Capture("empty");
            // Aufbau des leeren Zustands ab Zeile 4: Tagline, Performance-Hinweis, Leerzeile,
            // Meldung, Aktion O, Beispiellogs, Überschrift, recent.log.
            ui.Step("clickRecent", view => UiTestSession.Click(view, 35, 11));
            ui.Wait("recentLoaded", () => ws.TotalCount == 6 && !ws.IsLoading);
            ui.Note("sources", _ => string.Join(",", ws.Sources.Select(s => s.DisplayName)));

            ui.Run(120, 30);

            string empty = ui.Screens["empty"];
            Assert.Contains("Noch keine Einträge.", empty);
            Assert.Contains("O  Dateien öffnen", empty);
            Assert.Contains("Beispiellogs laden", empty);
            Assert.Contains("Zuletzt geöffnet:", empty);
            Assert.Contains("recent.log", empty);
            Assert.Contains("F10 öffnet das Menü.", empty);

            Assert.Equal("recent.log", ui.Notes["sources"]);
            Assert.Contains("Server started", ui.Screens["recentLoaded"]);
        }
        finally
        {
            try { Directory.Delete(directory, recursive: true); } catch (IOException) { }
        }
    }

    [Fact]
    public async Task EmptyState_SampleLinkLoadsTheSampleLogs()
    {
        _fixture.WriteSampleLog("sample-demo.log", SampleLogs.SecondFile());
        var ws = _fixture.Workspace;

        using var ui = new UiTestSession(ws);
        ui.Capture("empty");
        ui.Step("clickSamples", view => UiTestSession.Click(view, 35, 9));
        ui.Wait("samplesLoaded", () => ws.TotalCount == 3 && !ws.IsLoading);
        ui.Note("sources", _ => string.Join(",", ws.Sources.Select(s => s.DisplayName)));

        ui.Run(120, 30);

        Assert.Contains("Beispiellogs laden", ui.Screens["empty"]);
        Assert.DoesNotContain("Zuletzt geöffnet:", ui.Screens["empty"]);
        Assert.Equal("sample-demo.log", ui.Notes["sources"]);
        Assert.Contains("Unhandled exception", ui.Screens["samplesLoaded"]);
    }

    [Fact]
    public async Task EmptyState_KeyboardNavigation_MovesSelectionInLogsAndSourcesAndRunsSamples()
    {
        _fixture.WriteSampleLog("sample-demo.log", SampleLogs.SecondFile());
        string recent = _fixture.WriteLog("recent.log", SampleLogs.Mixed());
        var ws = _fixture.Workspace;
        ws.RememberRecentFile(recent);

        using var ui = new UiTestSession(ws);
        string selectBg = TuiTheme.SelectBg.Rgba.ToString();
        ui.Capture("initial");
        ui.Note("initialSelection", _ => string.Join("|",
            IsBackground(ui, 35, 8, selectBg),
            IsBackground(ui, 35, 9, selectBg),
            IsBackground(ui, 35, 11, selectBg),
            IsBackground(ui, 5, 5, selectBg)));

        ui.Step("toSources", view => view.NewKeyDownEvent(Key.Tab.WithShift));
        ui.Capture("sourcesFocused");
        ui.Note("sourcesSelection", _ => string.Join("|",
            IsBackground(ui, 5, 5, selectBg),
            IsBackground(ui, 35, 8, selectBg)));
        ui.Step("backToLogs", view => view.NewKeyDownEvent(Key.Tab));

        ui.Step("selectRecent", view =>
        {
            view.NewKeyDownEvent(Key.CursorDown);
            view.NewKeyDownEvent(Key.CursorDown);
        });
        ui.Capture("recentSelected");
        ui.Note("recentSelection", _ => string.Join("|",
            IsBackground(ui, 35, 8, selectBg),
            IsBackground(ui, 35, 9, selectBg),
            IsBackground(ui, 35, 11, selectBg)));

        ui.Step("backToSamples", view => view.NewKeyDownEvent(Key.CursorUp));
        ui.Capture("samplesSelected");
        ui.Note("samplesSelection", _ => string.Join("|",
            IsBackground(ui, 35, 8, selectBg),
            IsBackground(ui, 35, 9, selectBg),
            IsBackground(ui, 35, 11, selectBg)));
        ui.Step("runSamples", view => view.NewKeyDownEvent(Key.Enter));
        ui.Wait("samplesLoaded", () => ws.TotalCount == 3 && !ws.IsLoading && ws.Sources.Count == 1);
        ui.Note("loadedSource", _ => string.Join(",", ws.Sources.Select(s => s.DisplayName)));

        ui.Run(120, 30);

        // Start im Protokoll: „Dateien öffnen“ ist markiert, Quellenaktion links noch nicht.
        Assert.Equal("True|False|False|False", ui.Notes["initialSelection"]);
        // Quellenbereich fokussiert: dortige Aktion ist markiert, die Protokollauswahl tritt zurück.
        Assert.Equal("True|False", ui.Notes["sourcesSelection"]);
        Assert.Contains(">O  Dateien öffnen", ui.Screens["sourcesFocused"]);

        Assert.Equal("False|False|True", ui.Notes["recentSelection"]);
        Assert.Equal("False|True|False", ui.Notes["samplesSelection"]);
        Assert.Equal("sample-demo.log", ui.Notes["loadedSource"]);
        Assert.Contains("sample-demo.log", ui.Screens["samplesLoaded"]);
    }

    private static string IsBackground(UiTestSession ui, int column, int row, string rgba)
        => (ui.BackgroundAt(column, row)?.Rgba.ToString() ?? string.Empty) == rgba
            ? "True"
            : "False";

    [Fact]
    public async Task SourceFocus_ShowsHeaderChip_AndClickOrEscapeClearsItWithoutRemovingRows()
    {
        string first = _fixture.WriteLog("app.log", SampleLogs.Mixed());
        string second = _fixture.WriteLog("api.log", SampleLogs.SecondFile());
        var ws = _fixture.Workspace;
        await ws.LoadFilesAsync([first, second]);
        await ws.WaitForIdleAsync();

        using var ui = new UiTestSession(ws);
        ui.Step("toSources", view => view.NewKeyDownEvent(Key.Tab.WithShift));
        // f schaltet im Quellenbereich den Fokus um und öffnet dort nicht den Textfilter.
        ui.Step("focus", view => view.NewKeyDownEvent(new Key('f')));
        ui.WaitIdle("focused");
        ui.Note("rowsFocused", _ => $"{ws.FilteredCount}|{ws.Sources.Count}");
        ui.Note("focusedRowFg", _ => ui.ForegroundAt(65, 3)?.Rgba.ToString() ?? string.Empty);
        ui.Note("dimmedRowFg", _ => ui.ForegroundAt(65, 5)?.Rgba.ToString() ?? string.Empty);

        ui.Step("clickChip", view => UiTestSession.Click(view, 40, 0));
        ui.WaitIdle("clearedByClick");
        ui.Note("normalRowFg", _ => ui.ForegroundAt(65, 5)?.Rgba.ToString() ?? string.Empty);
        ui.Note("clicked", _ => ws.HasSourceFocus.ToString());

        ui.Step("refocus", view => view.NewKeyDownEvent(new Key('f')));
        ui.WaitIdle("refocused");
        ui.Capture("focusedAgain");
        ui.Step("clearWithEscape", view => view.NewKeyDownEvent(Key.Esc));
        ui.WaitIdle("clearedByEscape");
        ui.Note("escaped", _ => ws.HasSourceFocus.ToString());
        ui.Note("rowsAfterEscape", _ => $"{ws.FilteredCount}|{ws.Sources.Count}");

        ui.Run(120, 30);

        Assert.Contains("source: app.log", ui.Screens["focused"]);
        Assert.DoesNotContain("Filter:", ui.Screens["focused"]);
        Assert.Equal("9|2", ui.Notes["rowsFocused"]);
        // Der Fokus dimmt nur: beide Quellen und alle Zeilen bleiben sichtbar.
        Assert.Contains("Timeout while connecting", ui.Screens["focused"]);
        Assert.Contains("Unhandled exception", ui.Screens["focused"]);
        Assert.NotNull(ui.Notes["focusedRowFg"]);
        Assert.NotNull(ui.Notes["dimmedRowFg"]);
        Assert.NotEqual(ui.Notes["focusedRowFg"], ui.Notes["dimmedRowFg"]);
        Assert.Equal(ui.Notes["focusedRowFg"], ui.Notes["normalRowFg"]);
        Assert.NotEqual(ui.Notes["normalRowFg"], ui.Notes["dimmedRowFg"]);

        Assert.Equal("False", ui.Notes["clicked"]);
        Assert.DoesNotContain("source: app.log", ui.Screens["clearedByClick"]);
        Assert.Contains("app.log", ui.Screens["clearedByClick"]);
        Assert.Contains("api.log", ui.Screens["clearedByClick"]);

        Assert.Contains("source: app.log", ui.Screens["focusedAgain"]);
        Assert.Equal("False", ui.Notes["escaped"]);
        Assert.Equal("9|2", ui.Notes["rowsAfterEscape"]);
        Assert.DoesNotContain("source: app.log", ui.Screens["clearedByEscape"]);
    }

    [Fact]
    public async Task SourceFocus_DimsTimelineBarsOutsideTheFocusedSource()
    {
        string first = _fixture.WriteLog("app.log", SampleLogs.Mixed());
        string second = _fixture.WriteLog("api.log", SampleLogs.SecondFile());
        var ws = _fixture.Workspace;
        await ws.LoadFilesAsync([first, second]);
        await ws.WaitForIdleAsync();

        using var ui = new UiTestSession(ws);
        ui.Capture("unfocused");
        ui.Note("unfocusedColors", _ => TimelineForegrounds(ui));
        ui.Step("focus", view =>
        {
            view.NewKeyDownEvent(Key.Tab.WithShift);
            view.NewKeyDownEvent(new Key('f'));
        });
        ui.WaitIdle("focused");
        ui.Note("focusedColors", _ => TimelineForegrounds(ui));
        ui.Step("clear", view => view.NewKeyDownEvent(Key.Esc));
        ui.WaitIdle("cleared");
        ui.Note("clearedColors", _ => TimelineForegrounds(ui));

        ui.Run(120, 30);

        string info = TuiTheme.Info.Rgba.ToString();
        string warning = TuiTheme.Warning.Rgba.ToString();
        string error = TuiTheme.Error.Rgba.ToString();
        string infoDim = TuiTheme.InfoDim.Rgba.ToString();
        string warningDim = TuiTheme.WarningDim.Rgba.ToString();
        string errorDim = TuiTheme.ErrorDim.Rgba.ToString();

        // Ohne Fokus tragen alle Balken die vollen Level-Farben, keine gedimmten.
        Assert.Contains(info, ui.Notes["unfocusedColors"]);
        Assert.Contains(warning, ui.Notes["unfocusedColors"]);
        Assert.Contains(error, ui.Notes["unfocusedColors"]);
        Assert.DoesNotContain(infoDim, ui.Notes["unfocusedColors"]);
        Assert.DoesNotContain(warningDim, ui.Notes["unfocusedColors"]);
        Assert.DoesNotContain(errorDim, ui.Notes["unfocusedColors"]);

        // Mit Fokus bleiben die Balken der fokussierten Quelle voll und die übrigen Quellen
        // erscheinen gedimmt, aber farblich nach Level getrennt.
        Assert.Contains(info, ui.Notes["focusedColors"]);
        Assert.Contains(warning, ui.Notes["focusedColors"]);
        Assert.Contains(error, ui.Notes["focusedColors"]);
        Assert.Contains(infoDim, ui.Notes["focusedColors"]);
        Assert.Contains(warningDim, ui.Notes["focusedColors"]);
        Assert.Contains(errorDim, ui.Notes["focusedColors"]);

        // Nach dem Aufheben des Fokus ist die Zeitachse wieder unverändert.
        Assert.Equal(ui.Notes["unfocusedColors"], ui.Notes["clearedColors"]);
    }

    [Fact]
    public async Task SourceFocus_StacksFocusedShareBelowDimmedRemainderInTheSameTimelineBar()
    {
        string[] lines =
        [
            "2026-12-15 10:00:00,000 INFO [Web] - start",
            "2026-12-15 10:00:10,000 INFO [Web] - end",
        ];
        string first = _fixture.WriteLog("app.log", lines);
        string second = _fixture.WriteLog("api.log", lines);
        var ws = _fixture.Workspace;
        await ws.LoadFilesAsync([first, second]);
        await ws.WaitForIdleAsync();

        using var ui = new UiTestSession(ws);
        ui.Step("focus", view =>
        {
            view.NewKeyDownEvent(Key.Tab.WithShift);
            view.NewKeyDownEvent(new Key('f'));
        });
        ui.WaitIdle("focused");
        ui.Note("stackedColumns", _ => CountStackedTimelineColumns(ui));

        ui.Run(120, 30);

        // Beide Quellen liegen im selben Bucket: unten der fokussierte Anteil (voll),
        // darüber der gedimmte Rest.
        Assert.True(int.Parse(ui.Notes["stackedColumns"]) > 0,
            "Kein Zeitachsenbalken stapelt den fokussierten Anteil über dem gedimmten Rest.");
    }

    // Die Zeitachsenbalken liegen bei 120×30 in Spalten 31..118 und Zeilen 23..25.
    private static string TimelineForegrounds(UiTestSession ui)
    {
        var colors = new SortedSet<string>();
        for (int row = 23; row <= 25; row++)
            for (int column = 31; column <= 118; column++)
                if (ui.ForegroundAt(column, row) is { } color)
                    colors.Add(color.Rgba.ToString());
        return string.Join(",", colors);
    }

    private static string CountStackedTimelineColumns(UiTestSession ui)
    {
        string info = TuiTheme.Info.Rgba.ToString();
        string infoDim = TuiTheme.InfoDim.Rgba.ToString();
        int stacked = 0;
        for (int column = 31; column <= 118; column++)
        {
            string bottom = ui.ForegroundAt(column, 25)?.Rgba.ToString() ?? string.Empty;
            string top = ui.ForegroundAt(column, 23)?.Rgba.ToString() ?? string.Empty;
            if (bottom == info && top == infoDim) stacked++;
        }
        return stacked.ToString();
    }

    [Fact]
    public async Task SourceFocus_EscapeClearsFocusBeforeSearchAndBeforeAnActiveTimeFilter()
    {
        string first = _fixture.WriteLog("app.log", SampleLogs.Mixed());
        string second = _fixture.WriteLog("api.log", SampleLogs.SecondFile());
        var ws = _fixture.Workspace;
        await ws.LoadFilesAsync([first, second]);
        await ws.WaitForIdleAsync();

        // Protokoll: Esc nimmt zuerst den Fokus, danach erst die Suche.
        ws.MoveTimelineCursor(-1, extendSelection: true);
        await ws.ApplyTimelineSelectionAsync();
        await ws.SetSearchAsync("timeout");
        await ws.WaitForIdleAsync();
        Assert.True(ws.HasActiveTimeRange);
        Assert.Equal("timeout", ws.SearchQuery);
        using var ui = new UiTestSession(ws);
        ui.Step("focus", view =>
        {
            view.NewKeyDownEvent(Key.Tab.WithShift);
            view.NewKeyDownEvent(new Key('f'));
        });
        ui.WaitIdle("focused");
        ui.Note("beforeLogsEsc", _ => $"{ws.HasSourceFocus}|{ws.SearchQuery}|{ws.HasActiveTimeRange}");
        ui.Step("toLogs", view => view.NewKeyDownEvent(Key.Tab));
        ui.Step("escLogs", view => view.NewKeyDownEvent(Key.Esc));
        ui.WaitIdle("focusCleared");
        ui.Note("afterLogsEsc", _ => $"{ws.HasSourceFocus}|{ws.SearchQuery}|{ws.HasActiveTimeRange}");
        ui.Step("escLogsAgain", view => view.NewKeyDownEvent(Key.Esc));
        ui.WaitIdle("searchCleared");
        ui.Note("afterLogsSecondEsc", _ => $"{ws.HasSourceFocus}|{ws.SearchQuery}|{ws.HasActiveTimeRange}");

        // Zeitachse: Esc nimmt erst eine offene Auswahl, dann den Fokus, dann den Zeitfilter zurück.
        ui.Step("refocus", view =>
        {
            view.NewKeyDownEvent(Key.Tab.WithShift);
            view.NewKeyDownEvent(new Key('f'));
        });
        ui.WaitIdle("refocused");
        ui.Step("toTimeline", view =>
        {
            view.NewKeyDownEvent(Key.Tab);
            view.NewKeyDownEvent(Key.Tab);
            view.NewKeyDownEvent(Key.Tab);
        });
        ui.Capture("timelineFocused");
        ui.Step("escTimeline", view => view.NewKeyDownEvent(Key.Esc));
        ui.WaitIdle("timelineFocusCleared");
        ui.Note("afterTimelineEsc", _ => $"{ws.HasSourceFocus}|{ws.HasActiveTimeRange}");
        ui.Step("escTimelineAgain", view => view.NewKeyDownEvent(Key.Esc));
        ui.WaitIdle("timeFilterCleared");
        ui.Note("afterTimelineSecondEsc", _ => $"{ws.HasSourceFocus}|{ws.HasActiveTimeRange}");

        // Statistik: Esc hebt den Quellenfokus ebenfalls auf.
        ui.Step("refocusForStats", view =>
        {
            view.NewKeyDownEvent(Key.Tab);
            view.NewKeyDownEvent(new Key('f'));
        });
        ui.WaitIdle("refocusedForStats");
        ui.Step("toStats", view =>
        {
            view.NewKeyDownEvent(Key.Tab);
            view.NewKeyDownEvent(Key.Tab);
        });
        ui.Step("escStats", view => view.NewKeyDownEvent(Key.Esc));
        ui.WaitIdle("statsFocusCleared");
        ui.Note("afterStatsEsc", _ => ws.HasSourceFocus.ToString());

        ui.Run(120, 30);

        Assert.Equal("True|timeout|True", ui.Notes["beforeLogsEsc"]);
        Assert.Equal("False|timeout|True", ui.Notes["afterLogsEsc"]);
        Assert.Equal("False||True", ui.Notes["afterLogsSecondEsc"]);
        Assert.DoesNotContain("source: app.log", ui.Screens["focusCleared"]);
        Assert.Contains("Suche \"timeout\"", ui.Screens["focusCleared"]);
        Assert.Contains("Fokus weg", ui.Screens["timelineFocused"]);
        Assert.Equal("False|True", ui.Notes["afterTimelineEsc"]);
        Assert.Equal("False|False", ui.Notes["afterTimelineSecondEsc"]);
        Assert.Equal("False", ui.Notes["afterStatsEsc"]);
    }

    [Fact]
    public void EmptyState_ClickingADeletedRecentFileRemovesItAndReportsTheReason()
    {
        string directory = Path.Combine(Path.GetTempPath(), "mlv2-tui-deleted", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string recent = Path.Combine(directory, "vanished.log");
            File.WriteAllLines(recent, SampleLogs.Mixed());
            using var fixture = new WorkspaceFixture(recentFiles: [recent]);
            var ws = fixture.Workspace;
            File.Delete(recent);

            using var ui = new UiTestSession(ws);
            ui.Capture("empty");
            ui.Step("clickDeleted", view => UiTestSession.Click(view, 35, 11));
            ui.Wait("removed", () => ws.RecentFiles.Count == 0);
            ui.Note("status", _ => ws.StatusMessage);

            ui.Run(120, 30);

            Assert.Contains("vanished.log", ui.Screens["empty"]);
            Assert.Contains("Zuletzt geöffnet:", ui.Screens["empty"]);
            Assert.Contains("nicht gefunden", ui.Notes["status"]);
            Assert.DoesNotContain("vanished.log", ui.Screens["removed"]);
            Assert.DoesNotContain("Zuletzt geöffnet:", ui.Screens["removed"]);
        }
        finally
        {
            try { Directory.Delete(directory, recursive: true); } catch (IOException) { }
        }
    }

    [Fact]
    public async Task NarrowScreens_CollapseSidePanesAndReportTooSmallWindow()
    {
        await LoadOneAsync();
        var ws = _fixture.Workspace;

        using (var ui = new UiTestSession(ws))
        {
            ui.Capture("screen");
            ui.Run(80, 24);
            string screen = ui.Screens["screen"];
            Assert.Equal(24, screen.Split('\n').Length);
            Assert.Contains("Protokoll", screen);
            Assert.Contains("Quellen · 1/1", screen);
            Assert.Contains("Zeitachse", screen);
            Assert.DoesNotContain("Statistik", screen);
        }

        using (var ui = new UiTestSession(ws))
        {
            ui.Capture("screen");
            ui.Run(60, 15);
            string screen = ui.Screens["screen"];
            Assert.Equal(15, screen.Split('\n').Length);
            Assert.Contains("Protokoll", screen);
            Assert.Contains("Zeitachse", screen);
            Assert.DoesNotContain("Quellen · 1/1", screen);
        }

        using (var ui = new UiTestSession(ws))
        {
            ui.Capture("screen");
            ui.Run(50, 10);
            Assert.Contains("Fenster zu klein", ui.Screens["screen"]);
        }
    }
}
