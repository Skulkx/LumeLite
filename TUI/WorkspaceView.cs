using System.Drawing;
using LumeLite.Core.Models;
using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;

namespace LumeLite.TUI;

public enum PaneFocus
{
    Sources,
    Logs,
    Stats,
    Timeline,
    Analysis,
}

/// <summary>
/// Die sichtbare Arbeitsfläche. Sie zeichnet die Bereiche selbst, damit nur die sichtbaren
/// Logzeilen materialisiert werden, und leitet Tastatur und Maus an denselben Befehlen vorbei.
/// </summary>
public sealed partial class WorkspaceView : View
{
    private readonly TuiWorkspace _workspace;
    private readonly List<HitRegion> _regions = [];
    private readonly List<(int X, int Width)> _menuTitleRects = [];
    private PaneFocus _focus = PaneFocus.Logs;
    private ScreenLayout _layout;
    private InputMode _inputMode;
    private string _inputText = string.Empty;
    private int _inputCursor;
    private int _emptyLogSelection;

    private OverlayKind _overlay;
    private LogEntry? _detailEntry;
    private TuiAnalysisFinding? _detailFinding;
    private int _overlayScroll;
    private RightPane _rightPane = RightPane.Statistics;

    private enum RightPane
    {
        Statistics,
        Analysis,
    }

    private bool _menuOpen;
    private int _menuIndex;
    private int _menuItem;

    public WorkspaceView(TuiWorkspace workspace)
    {
        _workspace = workspace;
        CanFocus = true;
    }

    public event Action? OpenFilesRequested;
    public event Action? QuitRequested;
    public event Action? ToggleMouseRequested;

    /// <summary>True while mouse reporting is off so the terminal can select text natively.</summary>
    public bool MouseReleased { get; set; }

    private enum InputMode
    {
        None,
        Search,
        Filter,
    }

    private enum OverlayKind
    {
        None,
        Detail,
        Help,
        Finding,
    }

    private readonly record struct HitRegion(Rectangle Rect, Action Action, Action? DoubleClick = null);
    private sealed record MenuItemModel(string Label, Action? Action, bool Separator = false);
    private sealed record MenuModel(string Title, IReadOnlyList<MenuItemModel> Items);
    private sealed record EmptyStateItem(string Label, Action Invoke);

    // ── Tastatur ────────────────────────────────────────────────────────────────────────

    protected override bool OnKeyDown(Key key)
    {
        if (_overlay != OverlayKind.None)
        {
            HandleOverlayKey(key);
            return true;
        }
        if (_menuOpen)
        {
            HandleMenuKey(key);
            return true;
        }
        if (_inputMode != InputMode.None)
        {
            HandleInputKey(key);
            return true;
        }

        Key plain = key.NoShift.NoCtrl.NoAlt;

        if (key.IsCtrl && IsChar(plain, 'q'))
        {
            QuitRequested?.Invoke();
            return true;
        }
        if (plain == Key.F10)
        {
            OpenMenu(0);
            return true;
        }
        if (plain == Key.F1 || IsChar(plain, '?'))
        {
            OpenHelp();
            return true;
        }
        if (plain == Key.F2)
        {
            ToggleRightPane();
            return true;
        }
        if (plain == Key.Tab)
        {
            CycleFocus(key.IsShift ? -1 : 1);
            return true;
        }
        if (key.IsAlt && int.TryParse(plain.AsGrapheme, out int paneNumber) && paneNumber is >= 1 and <= 5)
        {
            FocusPaneByNumber(paneNumber);
            return true;
        }
        if (IsChar(plain, '/'))
        {
            BeginInput(InputMode.Search, _workspace.SearchQuery);
            return true;
        }
        // Im Quellenbereich schaltet f den Quellenfokus; überall sonst öffnet es den Textfilter.
        if (IsChar(plain, 'f') && _focus != PaneFocus.Sources)
        {
            BeginInput(InputMode.Filter, _workspace.FilterText);
            return true;
        }
        if (IsChar(plain, 'o'))
        {
            OpenFilesRequested?.Invoke();
            return true;
        }
        if (IsChar(plain, 'm'))
        {
            ToggleMouseRequested?.Invoke();
            return true;
        }

        switch (_focus)
        {
            case PaneFocus.Sources:
                HandleSourcesKey(key, plain);
                break;
            case PaneFocus.Logs:
                HandleLogsKey(key, plain);
                break;
            case PaneFocus.Stats:
                HandleStatsKey(key, plain);
                break;
            case PaneFocus.Timeline:
                HandleTimelineKey(key, plain);
                break;
            case PaneFocus.Analysis:
                HandleAnalysisKey(key, plain);
                break;
        }
        return true;
    }

    private void HandleSourcesKey(Key key, Key plain)
    {
        if (IsSourceEmptyState)
        {
            if (plain == Key.Enter) OpenFilesRequested?.Invoke();
            return;
        }

        string? selected = _workspace.SelectedSourcePath;
        if (plain == Key.CursorUp) _workspace.MoveSourceSelection(-1);
        else if (plain == Key.CursorDown) _workspace.MoveSourceSelection(1);
        else if (plain == Key.Home) SelectBoundarySource(first: true);
        else if (plain == Key.End) SelectBoundarySource(first: false);
        else if (plain == Key.Space && selected != null) Run(_workspace.ToggleSourceVisibilityAsync(selected));
        else if (plain == Key.Enter && selected != null) Run(_workspace.ShowOnlySourceAsync(selected));
        else if (IsChar(plain, 'f') && selected != null) Run(_workspace.ToggleSourceFocusAsync(selected));
        else if (IsChar(plain, 'l') && selected != null) _workspace.ToggleLive(selected);
        else if ((plain == Key.Delete || plain == Key.Backspace) && selected != null) _workspace.RemoveSource(selected);
        else if (plain == Key.Esc && _workspace.HasSourceFocus) Run(_workspace.ClearSourceFocusAsync());
        else if (plain == Key.Esc) _workspace.SetSelectedSource(selected ?? string.Empty);
    }

    private void SelectBoundarySource(bool first)
    {
        if (_workspace.Sources.Count == 0) return;
        _workspace.SetSelectedSource(first
            ? _workspace.Sources[0].FilePath
            : _workspace.Sources[^1].FilePath);
    }

    private void HandleLogsKey(Key key, Key plain)
    {
        if (IsLogEmptyState)
        {
            IReadOnlyList<EmptyStateItem> items = BuildLogEmptyStateItems();
            if (items.Count == 0) return;
            _emptyLogSelection = Math.Clamp(_emptyLogSelection, 0, items.Count - 1);
            if (plain == Key.CursorUp) SetEmptyLogSelection(_emptyLogSelection - 1, items.Count);
            else if (plain == Key.CursorDown) SetEmptyLogSelection(_emptyLogSelection + 1, items.Count);
            else if (plain == Key.Home) SetEmptyLogSelection(0, items.Count);
            else if (plain == Key.End) SetEmptyLogSelection(items.Count - 1, items.Count);
            else if (plain == Key.Enter) items[_emptyLogSelection].Invoke();
            return;
        }

        int page = Math.Max(1, _workspace.LogViewportRows - 1);
        if (plain == Key.CursorUp) _workspace.MoveSelection(-1);
        else if (plain == Key.CursorDown) _workspace.MoveSelection(1);
        else if (plain == Key.PageUp) _workspace.MoveSelection(-page);
        else if (plain == Key.PageDown) _workspace.MoveSelection(page);
        else if (plain == Key.Home) _workspace.GoToStart();
        else if (plain == Key.End) _workspace.GoToEnd();
        // G ist der Auto-Scroll-/Ans-Ende-Kurzbefehl; bewusst case-insensitiv, damit
        // ein gedrücktes G nicht versehentlich an den Anfang springt.
        else if (IsChar(plain, 'g')) _workspace.GoToEnd();
        else if (plain == Key.Enter) OpenDetail();
        else if (IsChar(plain, 'n') && !key.IsShift) _workspace.SearchNext();
        else if (IsChar(plain, 'n') && key.IsShift) _workspace.SearchPrevious();
        // Esc nimmt zuerst den Quellenfokus zurück, erst danach die Suche.
        else if (plain == Key.Esc && _workspace.HasSourceFocus) Run(_workspace.ClearSourceFocusAsync());
        else if (plain == Key.Esc && !string.IsNullOrEmpty(_workspace.SearchQuery)) _workspace.ClearSearch();
    }

    private bool IsLogEmptyState =>
        _workspace.FilteredCount == 0 && _workspace.TotalCount == 0 && !_workspace.IsLoading;

    private bool IsSourceEmptyState =>
        _workspace.Sources.Count == 0 && _workspace.PendingSource == null;

    private void SetEmptyLogSelection(int index, int count)
    {
        _emptyLogSelection = Math.Clamp(index, 0, Math.Max(0, count - 1));
        SetNeedsDraw();
    }

    private void RunSelectedEmptyLogItem()
    {
        IReadOnlyList<EmptyStateItem> items = BuildLogEmptyStateItems();
        if (items.Count == 0) return;
        _emptyLogSelection = Math.Clamp(_emptyLogSelection, 0, items.Count - 1);
        items[_emptyLogSelection].Invoke();
    }

    private IReadOnlyList<EmptyStateItem> BuildLogEmptyStateItems()
    {
        var items = new List<EmptyStateItem>
        {
            new("O  Open files", () => OpenFilesRequested?.Invoke()),
            new("Load sample logs", () => Run(_workspace.LoadSampleLogsAsync())),
        };
        foreach (TuiRecentFile recent in _workspace.RecentFiles)
        {
            string path = recent.FilePath;
            items.Add(new($"{TuiGlyphs.File} {recent.DisplayName}",
                () => Run(_workspace.LoadRecentFileAsync(path))));
        }
        return items;
    }

    private void HandleStatsKey(Key key, Key plain)
    {
        int page = Math.Max(1, _workspace.StatsViewportRows - 1);
        if (plain == Key.CursorUp) MoveStatSelection(-1);
        else if (plain == Key.CursorDown) MoveStatSelection(1);
        else if (plain == Key.Space || plain == Key.Enter) Run(_workspace.ToggleSelectedLevelAsync());
        else if (plain == Key.PageUp) _workspace.ScrollStats(-page);
        else if (plain == Key.PageDown) _workspace.ScrollStats(page);
        else if (plain == Key.Home) _workspace.SetStatsScrollTop(0);
        else if (plain == Key.End) _workspace.SetStatsScrollTop(int.MaxValue / 2);
        else if (plain == Key.Esc && _workspace.HasSourceFocus) Run(_workspace.ClearSourceFocusAsync());
    }

    private void HandleTimelineKey(Key key, Key plain)
    {
        int last = Math.Max(0, _workspace.TimelineBuckets.Count - 1);
        if (plain == Key.CursorLeft) _workspace.MoveTimelineCursor(-1, key.IsShift);
        else if (plain == Key.CursorRight) _workspace.MoveTimelineCursor(1, key.IsShift);
        else if (plain == Key.Home) _workspace.MoveTimelineCursor(-last - 1, key.IsShift);
        else if (plain == Key.End) _workspace.MoveTimelineCursor(last + 1, key.IsShift);
        else if (plain == Key.Enter) Run(_workspace.ApplyTimelineSelectionAsync());
        else if (plain == Key.Esc && _workspace.HasPendingTimeSelection)
            Run(_workspace.CancelTimelineSelectionOrClearFilterAsync());
        else if (plain == Key.Esc && _workspace.HasSourceFocus)
            Run(_workspace.ClearSourceFocusAsync());
        else if (plain == Key.Esc) Run(_workspace.CancelTimelineSelectionOrClearFilterAsync());
    }

    private void HandleAnalysisKey(Key key, Key plain)
    {
        if (plain == Key.CursorUp) _workspace.MoveAnalysisSelection(-1);
        else if (plain == Key.CursorDown) _workspace.MoveAnalysisSelection(1);
        else if (plain == Key.PageUp) _workspace.MoveAnalysisSelection(-Math.Max(1, _workspace.AnalysisViewportRows - 1));
        else if (plain == Key.PageDown) _workspace.MoveAnalysisSelection(Math.Max(1, _workspace.AnalysisViewportRows - 1));
        else if (plain == Key.Home) _workspace.GoToAnalysisStart();
        else if (plain == Key.End) _workspace.GoToAnalysisEnd();
        else if (plain == Key.Enter || plain == Key.Space) OpenFindingDetail();
        else if (IsChar(plain, 'j')) JumpToSelectedFindingEntry();
        else if (IsChar(plain, 't')) _workspace.CycleAnalysisSeverityFilter();
        else if (plain == Key.Esc && _workspace.HasSourceFocus) Run(_workspace.ClearSourceFocusAsync());
    }

    private void MoveStatSelection(int delta)
    {
        _workspace.MoveStatLevelSelection(delta);
        EnsureStatsLevelVisible();
        SetNeedsDraw();
    }

    private void EnsureStatsLevelVisible()
    {
        var lines = TuiStatsLines.Build(_workspace);
        int lineIndex = lines.FindIndex(l =>
            l.Kind == TuiStatLineKind.Level && l.LevelIndex == _workspace.StatLevelSelection);
        if (lineIndex < 0) return;

        int top = _workspace.StatsScrollTop;
        int rows = Math.Max(1, _workspace.StatsViewportRows);
        if (lineIndex < top) top = lineIndex;
        else if (lineIndex >= top + rows) top = lineIndex - rows + 1;
        _workspace.SetStatsScrollTop(top);
    }

    // ── Eingabezeile ────────────────────────────────────────────────────────────────────

    private void BeginInput(InputMode mode, string initial)
    {
        _inputMode = mode;
        _inputText = initial;
        _inputCursor = initial.Length;
        SetNeedsDraw();
    }

    private void CloseInput()
    {
        _inputMode = InputMode.None;
        _inputText = string.Empty;
        _inputCursor = 0;
        SetNeedsDraw();
    }

    private void HandleInputKey(Key key)
    {
        Key plain = key.NoShift.NoCtrl.NoAlt;
        if (plain == Key.Esc)
        {
            CloseInput();
            return;
        }
        if (plain == Key.Enter)
        {
            string text = _inputText;
            InputMode mode = _inputMode;
            CloseInput();
            Run(mode == InputMode.Search
                ? _workspace.SetSearchAsync(text)
                : _workspace.SetFilterTextAsync(text));
            return;
        }
        if (plain == Key.CursorLeft)
        {
            _inputCursor = Math.Max(0, _inputCursor - 1);
            SetNeedsDraw();
            return;
        }
        if (plain == Key.CursorRight)
        {
            _inputCursor = Math.Min(_inputText.Length, _inputCursor + 1);
            SetNeedsDraw();
            return;
        }
        if (plain == Key.Home)
        {
            _inputCursor = 0;
            SetNeedsDraw();
            return;
        }
        if (plain == Key.End)
        {
            _inputCursor = _inputText.Length;
            SetNeedsDraw();
            return;
        }
        if (plain == Key.Backspace || plain == Key.Delete)
        {
            bool backwards = plain == Key.Backspace;
            if (backwards && _inputCursor > 0)
            {
                _inputText = _inputText.Remove(_inputCursor - 1, 1);
                _inputCursor--;
            }
            else if (!backwards && _inputCursor < _inputText.Length)
            {
                _inputText = _inputText.Remove(_inputCursor, 1);
            }
            SetNeedsDraw();
            return;
        }
        if (key.IsCtrl && IsChar(plain, 'u'))
        {
            _inputText = string.Empty;
            _inputCursor = 0;
            SetNeedsDraw();
            return;
        }
        if (!key.IsCtrl && !key.IsAlt && !key.IsShiftAltGr())
        {
            string text = key.AsGrapheme;
            if (!string.IsNullOrEmpty(text) && !text.Any(char.IsControl))
            {
                _inputText = _inputText.Insert(_inputCursor, text);
                _inputCursor += text.Length;
                SetNeedsDraw();
            }
        }
    }

    // ── Menü, Detail und Hilfe ──────────────────────────────────────────────────────────

    private IReadOnlyList<MenuModel> BuildMenus() =>
    [
        new MenuModel("File",
        [
            new MenuItemModel("Open files …            O", () => OpenFilesRequested?.Invoke()),
            new MenuItemModel("Load sample logs", () => Run(_workspace.LoadSampleLogsAsync())),
            new MenuItemModel("", null, Separator: true),
            new MenuItemModel("Quit                  ^Q", () => QuitRequested?.Invoke()),
        ]),
        new MenuModel("Filter",
        [
            new MenuItemModel("Edit filter …          f", () => BeginInput(InputMode.Filter, _workspace.FilterText)),
            new MenuItemModel("Edit search …          /", () => BeginInput(InputMode.Search, _workspace.SearchQuery)),
            new MenuItemModel("Clear source focus", () => Run(_workspace.ClearSourceFocusAsync())),
            new MenuItemModel("", null, Separator: true),
            new MenuItemModel("Clear search", () => _workspace.ClearSearch()),
            new MenuItemModel("Clear time filter", () => Run(_workspace.ClearTimeFilterAsync())),
            new MenuItemModel("Clear all filters", () => Run(_workspace.ClearAllFiltersAsync())),
        ]),
        new MenuModel("Time",
        [
            new MenuItemModel("Apply time selection     Enter", () => Run(_workspace.ApplyTimelineSelectionAsync())),
            new MenuItemModel("Discard selection        Esc", () => Run(_workspace.CancelTimelineSelectionOrClearFilterAsync())),
        ]),
        new MenuModel("Help",
        [
            new MenuItemModel("Help and keys            F1", OpenHelp),
            new MenuItemModel("Release / capture mouse  M", () => ToggleMouseRequested?.Invoke()),
        ]),
    ];

    private void OpenMenu(int index)
    {
        _menuOpen = true;
        _menuIndex = Math.Clamp(index, 0, BuildMenus().Count - 1);
        _menuItem = FirstSelectableItem(_menuIndex, 0, +1);
        SetNeedsDraw();
    }

    private void CloseMenu()
    {
        _menuOpen = false;
        SetNeedsDraw();
    }

    private int FirstSelectableItem(int menuIndex, int start, int direction)
    {
        IReadOnlyList<MenuItemModel> items = BuildMenus()[menuIndex].Items;
        for (int step = 0; step < items.Count; step++)
        {
            int index = ((start + step * direction) % items.Count + items.Count) % items.Count;
            if (!items[index].Separator) return index;
        }
        return 0;
    }

    private void HandleMenuKey(Key key)
    {
        Key plain = key.NoShift.NoCtrl.NoAlt;
        IReadOnlyList<MenuModel> menus = BuildMenus();
        IReadOnlyList<MenuItemModel> items = menus[_menuIndex].Items;

        if (plain == Key.Esc || plain == Key.F10)
        {
            CloseMenu();
            return;
        }
        if (plain == Key.CursorUp)
        {
            _menuItem = FirstSelectableItem(_menuIndex, _menuItem - 1, -1);
            SetNeedsDraw();
            return;
        }
        if (plain == Key.CursorDown)
        {
            _menuItem = FirstSelectableItem(_menuIndex, _menuItem + 1, +1);
            SetNeedsDraw();
            return;
        }
        if (plain == Key.CursorLeft || plain == Key.CursorRight)
        {
            _menuIndex = (_menuIndex + (plain == Key.CursorLeft ? -1 : 1) + menus.Count) % menus.Count;
            _menuItem = FirstSelectableItem(_menuIndex, 0, +1);
            SetNeedsDraw();
            return;
        }
        if (plain == Key.Enter)
        {
            Action? action = _menuItem >= 0 && _menuItem < items.Count ? items[_menuItem].Action : null;
            CloseMenu();
            action?.Invoke();
        }
    }

    private void OpenDetail()
    {
        LogEntry? entry = _workspace.SelectedEntry;
        if (entry == null) return;
        _detailEntry = entry;
        _overlay = OverlayKind.Detail;
        _overlayScroll = 0;
        SetNeedsDraw();
    }

    private void OpenHelp()
    {
        _overlay = OverlayKind.Help;
        _overlayScroll = 0;
        SetNeedsDraw();
    }

    private void OpenFindingDetail()
    {
        if (_workspace.SelectedAnalysisFinding is not { } finding)
        {
            _workspace.SetStatusMessage("No analysis finding selected.");
            return;
        }
        _detailFinding = finding;
        _overlay = OverlayKind.Finding;
        _overlayScroll = 0;
        SetNeedsDraw();
    }

    private void JumpToSelectedFindingEntry()
    {
        if (!_workspace.JumpToSelectedAnalysisEntry()) return;
        if (_overlay == OverlayKind.Finding) CloseOverlay();
        FocusPane(PaneFocus.Logs);
        SetNeedsDraw();
    }

    private void CloseOverlay()
    {
        _overlay = OverlayKind.None;
        _detailEntry = null;
        _detailFinding = null;
        _overlayScroll = 0;
        SetNeedsDraw();
    }

    private void HandleOverlayKey(Key key)
    {
        Key plain = key.NoShift.NoCtrl.NoAlt;
        int page = Math.Max(1, Math.Max(3, Viewport.Height - 10));
        if (_overlay == OverlayKind.Finding && IsChar(plain, 'j'))
        {
            JumpToSelectedFindingEntry();
            return;
        }
        if (plain == Key.Esc || plain == Key.Enter || IsChar(plain, 'q'))
        {
            CloseOverlay();
            return;
        }
        if (plain == Key.CursorUp) _overlayScroll = Math.Max(0, _overlayScroll - 1);
        else if (plain == Key.CursorDown) _overlayScroll += 1;
        else if (plain == Key.PageUp) _overlayScroll = Math.Max(0, _overlayScroll - page);
        else if (plain == Key.PageDown) _overlayScroll += page;
        else if (plain == Key.Home) _overlayScroll = 0;
        else if (plain == Key.End) _overlayScroll = int.MaxValue / 2;
        SetNeedsDraw();
    }

    // ── Fokus und Maus ──────────────────────────────────────────────────────────────────

    private void FocusPane(PaneFocus pane)
    {
        if (!IsPaneVisible(pane)) return;
        if (_focus == pane) return;
        _focus = pane;
        if (pane == PaneFocus.Stats) EnsureStatsLevelVisible();
        SetNeedsDraw();
    }

    private void FocusPaneByNumber(int number)
    {
        switch (number)
        {
            case 1: FocusPane(PaneFocus.Sources); break;
            case 2: FocusPane(PaneFocus.Logs); break;
            case 3: ShowRightPane(RightPane.Statistics); break;
            case 4: FocusPane(PaneFocus.Timeline); break;
            case 5: ShowRightPane(RightPane.Analysis); break;
        }
    }

    private void ToggleRightPane()
        => ShowRightPane(_rightPane == RightPane.Statistics ? RightPane.Analysis : RightPane.Statistics);

    private void ShowRightPane(RightPane pane)
    {
        _layout = ComputeLayout();
        if (!_layout.ShowStats && !_layout.ShowAnalysis) return;

        _rightPane = pane;
        _focus = pane == RightPane.Analysis ? PaneFocus.Analysis : PaneFocus.Stats;
        if (_focus == PaneFocus.Stats) EnsureStatsLevelVisible();
        SetNeedsDraw();
    }

    private void CycleFocus(int direction)
    {
        _layout = ComputeLayout();
        var panes = new List<PaneFocus> { PaneFocus.Logs };
        if (_layout.ShowSources) panes.Insert(0, PaneFocus.Sources);
        if (_layout.ShowStats) panes.Add(PaneFocus.Stats);
        else if (_layout.ShowAnalysis) panes.Add(PaneFocus.Analysis);
        if (_layout.ShowTimeline) panes.Add(PaneFocus.Timeline);

        int index = panes.IndexOf(_focus);
        index = index < 0 ? 0 : (index + direction + panes.Count) % panes.Count;
        _focus = panes[index];
        if (_focus == PaneFocus.Stats) EnsureStatsLevelVisible();
        SetNeedsDraw();
    }

    private bool IsPaneVisible(PaneFocus pane)
    {
        _layout = ComputeLayout();
        return pane switch
        {
            PaneFocus.Sources => _layout.ShowSources,
            PaneFocus.Logs => true,
            PaneFocus.Stats => _layout.ShowStats,
            PaneFocus.Timeline => _layout.ShowTimeline,
            PaneFocus.Analysis => _layout.ShowAnalysis,
            _ => false,
        };
    }

    protected override bool OnMouseEvent(Mouse mouse)
    {
        _layout = ComputeLayout();
        Point point = mouse.Position ?? mouse.ScreenPosition;
        bool wheelUp = mouse.Flags.HasFlag(MouseFlags.WheeledUp);
        bool wheelDown = mouse.Flags.HasFlag(MouseFlags.WheeledDown);

        if (wheelUp || wheelDown)
        {
            int direction = wheelUp ? -1 : 1;
            if (_overlay != OverlayKind.None)
            {
                _overlayScroll = Math.Max(0, _overlayScroll + direction * 3);
                SetNeedsDraw();
                return true;
            }
            if (_menuOpen || _inputMode != InputMode.None) return true;

            if (_layout.ShowStats && Contains(_layout.Stats, point))
            {
                FocusPane(PaneFocus.Stats);
                _workspace.ScrollStats(direction * 3);
            }
            else if (_layout.ShowAnalysis && Contains(_layout.Analysis, point))
            {
                FocusPane(PaneFocus.Analysis);
                _workspace.MoveAnalysisSelection(direction);
            }
            else if (_layout.ShowSources && Contains(_layout.Sources, point))
            {
                FocusPane(PaneFocus.Sources);
                _workspace.MoveSourceSelection(direction);
            }
            else if (_layout.ShowTimeline && Contains(_layout.Timeline, point))
            {
                FocusPane(PaneFocus.Timeline);
                _workspace.MoveTimelineCursor(direction, extendSelection: false);
            }
            else if (Contains(_layout.Logs, point))
            {
                FocusPane(PaneFocus.Logs);
                _workspace.MoveSelection(direction * 3);
            }
            return true;
        }

        bool clicked = mouse.Flags.HasFlag(MouseFlags.LeftButtonClicked)
                        || mouse.Flags.HasFlag(MouseFlags.LeftButtonDoubleClicked);
        if (!clicked) return false;
        bool doubleClick = mouse.Flags.HasFlag(MouseFlags.LeftButtonDoubleClicked);

        if (_overlay != OverlayKind.None)
        {
            InvokeRegionAt(point, doubleClick);
            return true;
        }
        if (_menuOpen)
        {
            if (!InvokeRegionAt(point, doubleClick)) CloseMenu();
            return true;
        }
        if (_inputMode != InputMode.None) return true;

        if (_layout.ShowTimeline && Contains(_layout.TimelineBars, point))
        {
            int columns = Math.Max(1, _layout.TimelineBars.Width);
            int buckets = _workspace.TimelineBuckets.Count;
            if (buckets > 0)
            {
                int column = Math.Clamp(point.X - _layout.TimelineBars.X, 0, columns - 1);
                int bucket = (int)((long)column * buckets / columns);
                FocusPane(PaneFocus.Timeline);
                _workspace.ClickTimelineBucket(bucket, mouse.Flags.HasFlag(MouseFlags.Shift));
            }
            return true;
        }

        return InvokeRegionAt(point, doubleClick);
    }

    private bool InvokeRegionAt(Point point, bool doubleClick)
    {
        for (int i = _regions.Count - 1; i >= 0; i--)
        {
            HitRegion region = _regions[i];
            if (!Contains(region.Rect, point)) continue;
            if (doubleClick && region.DoubleClick != null) region.DoubleClick();
            else region.Action();
            return true;
        }
        return false;
    }

    private static bool Contains(Rectangle rect, Point point)
        => point.X >= rect.X && point.X < rect.X + rect.Width
           && point.Y >= rect.Y && point.Y < rect.Y + rect.Height;

    // ── Kleine Helfer ──────────────────────────────────────────────────────────────────

    private static bool IsChar(Key key, char expected)
    {
        string text = key.AsGrapheme;
        return text.Length == 1 && char.ToLowerInvariant(text[0]) == char.ToLowerInvariant(expected);
    }

    private static void Run(Task task) => _ = ObserveAsync(task);

    private static async Task ObserveAsync(Task task)
    {
        try
        {
            await task.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Superseded work is expected while typing or resizing.
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
        }
    }
}

internal static class KeyExtensions
{
    /// <summary>AltGr arrives as Ctrl+Alt on Windows and must still insert text.</summary>
    public static bool IsShiftAltGr(this Key key) => key.IsCtrl && key.IsAlt;
}
