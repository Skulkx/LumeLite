using System.Drawing;
using System.Globalization;
using LumeLite.Core.Models;
using LumeLite.Core.Storage;
using Terminal.Gui.Drawing;
using Terminal.Gui.Input;
using Terminal.Gui.Text;
using Terminal.Gui.ViewBase;
using Wcwidth;
using Attribute = Terminal.Gui.Drawing.Attribute;
using Color = Terminal.Gui.Drawing.Color;

namespace LumeLite.TUI;

public sealed partial class WorkspaceView
{
    private int _sourceScrollTop;

    private readonly record struct ScreenLayout(
        Rectangle Sources,
        Rectangle Logs,
        Rectangle Stats,
        Rectangle Analysis,
        Rectangle Timeline,
        Rectangle TimelineBars,
        Rectangle TimelineLabels,
        bool ShowSources,
        bool ShowStats,
        bool ShowAnalysis,
        bool ShowTimeline)
    {
        public static ScreenLayout Empty => new(
            Rectangle.Empty, Rectangle.Empty, Rectangle.Empty, Rectangle.Empty, Rectangle.Empty,
            Rectangle.Empty, Rectangle.Empty, false, false, false, false);
    }

    private sealed record Hint(string Key, string Label, Action? Action);
    private sealed record OverlayLine(string Text, Attribute Attr);

    protected override bool OnDrawingContent(DrawContext? context)
    {
        _regions.Clear();
        _layout = ComputeLayout();
        if (!_layout.ShowSources && _focus == PaneFocus.Sources) _focus = PaneFocus.Logs;
        if (!_layout.ShowStats && _focus == PaneFocus.Stats)
            _focus = _layout.ShowAnalysis ? PaneFocus.Analysis : PaneFocus.Logs;
        if (!_layout.ShowAnalysis && _focus == PaneFocus.Analysis)
            _focus = _layout.ShowStats ? PaneFocus.Stats : PaneFocus.Logs;
        if (!_layout.ShowTimeline && _focus == PaneFocus.Timeline) _focus = PaneFocus.Logs;

        int width = Viewport.Width;
        int height = Viewport.Height;
        if (width <= 0 || height <= 0) return true;

        FillArea(new Rectangle(0, 0, width, height), TuiTheme.Base);

        if (width < 60 || height < 12)
        {
            PutClipped(1, 0, "LumeLite", TuiTheme.OverlayBorder, width - 1);
            PutClipped(1, 2, $"Window too small ({width}×{height}). Minimum 60×12, recommended 100×28.",
                TuiTheme.OverlayBg, width - 2);
            PutClipped(1, 4, "Ctrl+Q quits.", TuiTheme.OverlayMuted, width - 2);
            return true;
        }

        _menuTitleRects.Clear();
        DrawHeader(width);
        DrawSourcesPane();
        DrawLogsPane();
        if (_layout.ShowStats) DrawStatsPane();
        if (_layout.ShowAnalysis) DrawAnalysisPane();
        if (_layout.ShowTimeline) DrawTimelinePane();
        DrawCommandLine(width, height);
        DrawFooter(width, height);
        if (_menuOpen) DrawMenu(width, height);
        if (_overlay == OverlayKind.Detail) DrawDetail(width, height);
        else if (_overlay == OverlayKind.Finding) DrawFinding(width, height);
        else if (_overlay == OverlayKind.Help) DrawHelp(width, height);
        return true;
    }

    private ScreenLayout ComputeLayout()
    {
        int width = Viewport.Width;
        int height = Viewport.Height;
        if (width <= 0 || height <= 0) return ScreenLayout.Empty;

        int contentY = 1;
        int contentHeight = Math.Max(1, height - 3);
        bool showSources = width >= 80;
        bool showRight = width >= 105;
        bool showStats = showRight && _rightPane == RightPane.Statistics;
        bool showAnalysis = showRight && _rightPane == RightPane.Analysis;
        int leftWidth = showSources ? Math.Clamp(width / 4, 22, 30) : 0;
        int rightWidth = showRight ? Math.Clamp(width / 4, 26, 36) : 0;
        int centerWidth = Math.Max(1, width - leftWidth - rightWidth);

        bool showTimeline = contentHeight >= 9;
        int timelineHeight = showTimeline ? Math.Clamp(contentHeight / 4, 4, 6) : 0;
        int upperHeight = Math.Max(1, contentHeight - timelineHeight);

        var sources = showSources
            ? new Rectangle(0, contentY, leftWidth, contentHeight)
            : Rectangle.Empty;
        var logs = new Rectangle(leftWidth, contentY, centerWidth, upperHeight);
        var stats = showStats
            ? new Rectangle(leftWidth + centerWidth, contentY, rightWidth, upperHeight)
            : Rectangle.Empty;
        var analysis = showAnalysis
            ? new Rectangle(leftWidth + centerWidth, contentY, rightWidth, upperHeight)
            : Rectangle.Empty;
        var timeline = showTimeline
            ? new Rectangle(leftWidth, contentY + upperHeight, centerWidth + rightWidth, timelineHeight)
            : Rectangle.Empty;

        Rectangle timelineInner = timeline.IsEmpty ? Rectangle.Empty : Deflate(timeline);
        Rectangle timelineBars = Rectangle.Empty;
        Rectangle timelineLabels = Rectangle.Empty;
        if (!timelineInner.IsEmpty)
        {
            timelineBars = new Rectangle(timelineInner.X, timelineInner.Y, timelineInner.Width,
                Math.Max(1, timelineInner.Height - 1));
            timelineLabels = new Rectangle(timelineInner.X, timelineInner.Bottom - 1, timelineInner.Width, 1);
        }

        int logRows = Math.Max(1, logs.Height - 3);
        int statRows = stats.IsEmpty ? 10 : Math.Max(1, stats.Height - 2);
        int analysisRows = analysis.IsEmpty ? 10 : Math.Max(1, analysis.Height - 3);
        _workspace.SetLogViewportRows(logRows);
        _workspace.SetStatsViewportRows(statRows);
        _workspace.SetAnalysisViewportRows(analysisRows);

        return new ScreenLayout(
            sources, logs, stats, analysis, timeline, timelineBars, timelineLabels,
            showSources, showStats, showAnalysis, showTimeline);
    }

    // ── Kopfzeile ───────────────────────────────────────────────────────────────────────

    private void DrawHeader(int width)
    {
        Fill(0, 0, width, TuiTheme.Bar);
        IReadOnlyList<MenuModel> menus = BuildMenus();
        int x = 1;
        for (int i = 0; i < menus.Count; i++)
        {
            string label = $" {menus[i].Title} ";
            bool active = _menuOpen && _menuIndex == i;
            Attribute attr = active ? TuiTheme.MenuSelected : TuiTheme.BarAccent;
            Put(x, 0, label, attr);
            _menuTitleRects.Add((x, Columns(label)));
            int menuIndex = i;
            AddRegion(new Rectangle(x, 0, Columns(label), 1),
                () => { if (_menuOpen && _menuIndex == menuIndex) CloseMenu(); else OpenMenu(menuIndex); });
            x += Columns(label) + 1;
        }

        int visibleSources = _workspace.Sources.Count(s => s.IsVisible);
        var parts = new List<string>
        {
            $"{visibleSources}/{_workspace.Sources.Count} sources",
            $"{_workspace.FilteredCount:N0}/{_workspace.TotalCount:N0} entries",
        };
        bool hasFilter = !string.IsNullOrEmpty(_workspace.FilterText)
                         || _workspace.LevelMask != FilterSpec.AllLevels
                         || _workspace.HasActiveTimeRange
                         || visibleSources != _workspace.Sources.Count;
        if (!string.IsNullOrEmpty(_workspace.FilterText))
            parts.Add($"Filter \"{_workspace.FilterText}\"");
        if (_workspace.LevelMask != FilterSpec.AllLevels)
            parts.Add($"Level {CountSetBits(_workspace.LevelMask)}/7");
        if (_workspace.HasActiveTimeRange)
            parts.Add($"Time {ShortTime(_workspace.ActiveTimeRangeStart)}–{ShortTime(_workspace.ActiveTimeRangeEnd)}");
        if (visibleSources != _workspace.Sources.Count)
            parts.Add("Sources filtered");

        int summaryX = x + 1;
        if (summaryX >= width) return;

        Attribute summaryAttr = hasFilter ? TuiTheme.BarText : TuiTheme.BarMuted;
        int cursor = summaryX;
        PutClipped(cursor, 0, "  ", summaryAttr, width - cursor - 1);
        cursor += 2;

        // Der Fokus-Chip steht vor der Zusammenfassung; die Zahlen bleiben dahinter lesbar.
        if (_workspace.HasSourceFocus)
        {
            string chip = $"source: {_workspace.FocusedSourceDisplayName} {TuiGlyphs.Close}";
            string fitted = Fit(chip, Math.Max(0, width - cursor - 1));
            int chipWidth = Columns(fitted);
            if (chipWidth > 0)
            {
                Put(cursor, 0, fitted, TuiTheme.BarAccent);
                AddRegion(new Rectangle(cursor, 0, chipWidth, 1), () => Run(_workspace.ClearSourceFocusAsync()));
                cursor += chipWidth;
                if (cursor + 3 < width)
                {
                    Put(cursor, 0, " · ", summaryAttr);
                    cursor += 3;
                }
            }
        }

        string summary = string.Join(" · ", parts);
        if (cursor < width)
            PutClipped(cursor, 0, summary, summaryAttr, width - cursor - 1);
    }

    // ── Quellen ─────────────────────────────────────────────────────────────────────────

    private void DrawSourcesPane()
    {
        Rectangle rect = _layout.Sources;
        if (rect.IsEmpty) return;

        int visible = _workspace.Sources.Count(s => s.IsVisible);
        DrawBox(rect, $"{TuiGlyphs.Folder} Sources · {visible}/{_workspace.Sources.Count}", _focus == PaneFocus.Sources);
        Rectangle inner = Deflate(rect);
        AddRegion(inner, () => FocusPane(PaneFocus.Sources));

        TuiPendingSource? pending = _workspace.PendingSource;
        if (_workspace.Sources.Count == 0 && pending == null)
        {
            int y = inner.Y + 1;
            PutClipped(inner.X + 1, y, $"{TuiGlyphs.Folder} No files loaded", TuiTheme.AccentText, inner.Width - 2);
            if (inner.Height > 3)
            {
                int openY = y + 2;
                string open = "O  Open files";
                bool selected = _focus == PaneFocus.Sources;
                Color bg = selected ? TuiTheme.SelectBg : TuiTheme.PanelBg;
                if (selected)
                {
                    Fill(inner.X, openY, inner.Width, bg);
                    Put(inner.X, openY, ">", new Attribute(TuiTheme.Accent, bg, TextStyle.Bold));
                }
                Attribute openAttr = selected
                    ? new Attribute(TuiTheme.Text, bg, TextStyle.Bold)
                    : TuiTheme.Base;
                PutClipped(inner.X + 1, openY, open, openAttr, inner.Width - 2);
                AddRegion(new Rectangle(inner.X, openY, inner.Width, 1), () => OpenFilesRequested?.Invoke());
            }
            if (inner.Height > 5)
                PutClipped(inner.X + 1, y + 4, "F10 opens the menu.", TuiTheme.MutedText, inner.Width - 2);
            return;
        }

        // Die Ladekarte zählt als Zeile mit, damit Scrollen und Zeilenhöhe zu den echten Quellen passen.
        int pendingIndex = pending != null ? _workspace.Sources.Count : -1;
        int itemCount = _workspace.Sources.Count + (pending != null ? 1 : 0);
        int rowHeight = inner.Height >= itemCount * 2 + 1 ? 2 : 1;
        int visibleRows = Math.Max(1, inner.Height / rowHeight);
        int selectedIndex = _workspace.Sources.ToList().FindIndex(s =>
            string.Equals(s.FilePath, _workspace.SelectedSourcePath, StringComparison.OrdinalIgnoreCase));
        if (selectedIndex < 0 && _workspace.Sources.Count > 0) selectedIndex = 0;
        if (selectedIndex >= 0)
        {
            if (selectedIndex < _sourceScrollTop) _sourceScrollTop = selectedIndex;
            if (selectedIndex >= _sourceScrollTop + visibleRows) _sourceScrollTop = selectedIndex - visibleRows + 1;
        }
        // Eine laufende Quelle soll sofort sichtbar sein, auch wenn die Liste schon voll ist.
        if (pendingIndex >= 0 && pendingIndex >= _sourceScrollTop + visibleRows)
            _sourceScrollTop = pendingIndex - visibleRows + 1;
        _sourceScrollTop = Math.Clamp(_sourceScrollTop, 0, Math.Max(0, itemCount - visibleRows));

        for (int slot = 0; slot < visibleRows; slot++)
        {
            int index = _sourceScrollTop + slot;
            if (index >= itemCount) break;
            int y = inner.Y + slot * rowHeight;
            if (index == pendingIndex)
            {
                DrawPendingSourceCard(inner, y, rowHeight, pending!);
                continue;
            }
            TuiSourceItem source = _workspace.Sources[index];
            bool selected = index == selectedIndex;
            bool focused = _focus == PaneFocus.Sources;
            Color bg = selected ? (focused ? TuiTheme.SelectBg : TuiTheme.SelectDimBg) : TuiTheme.PanelBg;
            Fill(inner.X, y, inner.Width, bg);

            int dotX = inner.X;
            int visX = inner.X + 2;
            int nameX = inner.X + 4;
            int liveWidth = 6;
            int liveX = inner.Right - liveWidth;
            int nameWidth = Math.Max(1, liveX - nameX - 1);

            Color sourceColor = TuiTheme.ParseHex(source.ColorHex, TuiTheme.Accent);
            Attribute textAttr = new(source.IsVisible ? TuiTheme.Text : TuiTheme.Muted, bg);
            Attribute mutedAttr = new(TuiTheme.Muted, bg);
            Attribute sourceAttr = new(source.IsVisible ? sourceColor : TuiTheme.Dim, bg, TextStyle.Bold);

            Put(dotX, y, TuiGlyphs.Circle, sourceAttr);
            Put(visX, y, source.IsVisible ? TuiGlyphs.Eye : TuiGlyphs.EyeSlash, sourceAttr);

            string fileName = Fit(source.DisplayName, nameWidth);
            Put(nameX, y, fileName, selected ? new Attribute(textAttr.Foreground, bg, TextStyle.Bold) : textAttr);

            Attribute liveAttr = source.IsLive
                ? new Attribute(TuiTheme.Live, bg, TextStyle.Bold)
                : mutedAttr;
            string liveText = source.IsLive ? $"{TuiGlyphs.Play} LIVE" : $"{TuiGlyphs.Pause} off";
            Put(liveX, y, Fit(liveText, liveWidth), liveAttr);

            string path = source.FilePath;
            AddRegion(new Rectangle(inner.X, y, inner.Width, rowHeight),
                () => { FocusPane(PaneFocus.Sources); _workspace.SetSelectedSource(path); });
            AddRegion(new Rectangle(visX, y, 2, 1),
                () => { FocusPane(PaneFocus.Sources); _workspace.SetSelectedSource(path); Run(_workspace.ToggleSourceVisibilityAsync(path)); });
            AddRegion(new Rectangle(liveX, y, liveWidth, 1),
                () => { FocusPane(PaneFocus.Sources); _workspace.SetSelectedSource(path); _workspace.ToggleLive(path); });

            if (rowHeight == 2)
            {
                Fill(inner.X, y + 1, inner.Width, bg);
                string details = $"{TuiGlyphs.File} {source.EntryCount:N0} · {source.ParserName}";
                PutClipped(nameX, y + 1, details, selected ? new Attribute(TuiTheme.Muted, bg) : mutedAttr,
                    inner.Width - (nameX - inner.X));
            }
        }
    }

    /// <summary>
    /// Karte für eine Datei, die gerade indexiert wird. Sie belegt denselben Platz wie eine
    /// Quellenzeile und erscheint schon, bevor die erste echte Quelle im Speicher liegt.
    /// </summary>
    private void DrawPendingSourceCard(Rectangle inner, int y, int rowHeight, TuiPendingSource pending)
    {
        Color bg = TuiTheme.PanelBg;
        Fill(inner.X, y, inner.Width, bg);
        if (rowHeight == 2) Fill(inner.X, y + 1, inner.Width, bg);

        Attribute nameAttr = new(TuiTheme.Accent, bg, TextStyle.Bold);
        Attribute percentAttr = new(TuiTheme.Accent, bg, TextStyle.Bold);
        Attribute trackAttr = new(TuiTheme.Dim, bg);
        Attribute fillAttr = new(TuiTheme.Accent, bg);

        string percent = pending.IsIndeterminate
            ? "Loading …"
            : $"{Math.Round(pending.ProgressRatio * 100):0} %";
        int percentWidth = Math.Min(inner.Width, Columns(percent));
        int percentX = inner.Right - percentWidth;

        int iconX = inner.X;
        int nameX = inner.X + 4;
        int nameWidth = Math.Max(1, percentX - nameX - 1);
        string fileName = Fit(pending.DisplayName, nameWidth);

        Put(iconX, y, TuiGlyphs.Play, nameAttr);
        Put(nameX, y, fileName, nameAttr);
        Put(percentX, y, percent, percentAttr);

        if (rowHeight == 2)
        {
            DrawProgressBar(inner.X, y + 1, inner.Width, pending, fillAttr, trackAttr);
        }
        else
        {
            int barX = nameX + Columns(fileName) + 1;
            int barWidth = Math.Max(0, percentX - barX - 1);
            DrawProgressBar(barX, y, barWidth, pending, fillAttr, trackAttr);
        }

        AddRegion(new Rectangle(inner.X, y, inner.Width, rowHeight), () => FocusPane(PaneFocus.Sources));
    }

    private void DrawProgressBar(int x, int y, int width, TuiPendingSource pending,
                                 Attribute fill, Attribute track)
    {
        if (width <= 0) return;
        int filled = pending.IsIndeterminate
            ? 0
            : Math.Clamp((int)Math.Round(pending.ProgressRatio * width), 0, width);
        if (filled > 0) Put(x, y, new string('█', filled), fill);
        if (filled < width) Put(x + filled, y, new string('░', width - filled), track);
    }

    // ── Protokoll ───────────────────────────────────────────────────────────────────────

    private void DrawLogsPane()
    {
        Rectangle rect = _layout.Logs;
        DrawBox(rect, $"Log · {_workspace.FilteredCount:N0} / {_workspace.TotalCount:N0}",
            _focus == PaneFocus.Logs);
        Rectangle inner = Deflate(rect);
        if (inner.Width <= 0 || inner.Height <= 0) return;
        AddRegion(inner, () => FocusPane(PaneFocus.Logs));

        int markerW = 1;
        int timeW = 12;
        int levelW = 5;
        int sourceW = inner.Width >= 58 ? Math.Clamp(inner.Width / 7, 8, 12) : 0;
        int x = inner.X;
        int markerX = x;
        x += markerW + 1;
        int timeX = x;
        x += timeW + 1;
        int levelX = x;
        x += levelW + 1;
        int sourceX = x;
        if (sourceW > 0) x += sourceW + 1;
        int messageX = x;
        int messageW = Math.Max(0, inner.Right - messageX);

        int headerY = inner.Y;
        Attribute headerAttr = TuiTheme.DimText;
        Put(timeX, headerY, Fit("Time", timeW), headerAttr);
        Put(levelX, headerY, Fit("Level", levelW), headerAttr);
        if (sourceW > 0) Put(sourceX, headerY, Fit("Source", sourceW), headerAttr);
        Put(messageX, headerY, Fit("Message", messageW), headerAttr);

        int rowsTop = inner.Y + 1;
        int rows = Math.Max(0, inner.Height - 1);
        _workspace.SetLogViewportRows(Math.Max(1, rows));

        if (_workspace.FilteredCount == 0)
        {
            if (_workspace.TotalCount == 0 && !_workspace.IsLoading)
            {
                DrawEmptyState(inner, rowsTop, rows);
                return;
            }

            int messageY = rowsTop + Math.Min(2, Math.Max(0, rows / 3));
            string first;
            string second;
            if (_workspace.IsLoading)
            {
                first = _workspace.LoadingText ?? "Loading files …";
                second = "";
            }
            else
            {
                first = "No entries match the current filter.";
                second = "f Filter · Space Level (Stats) · Sources left";
            }
            if (rows > 0)
                PutClipped(inner.X + 1, messageY, first, TuiTheme.MutedText, inner.Width - 2);
            if (rows > 1 && messageY + 1 < rowsTop + rows)
                PutClipped(inner.X + 1, messageY + 1, second, TuiTheme.DimText, inner.Width - 2);
            return;
        }

        int top = _workspace.ScrollTop;
        int selectedPosition = _workspace.SelectedPosition;
        string search = _workspace.SearchQuery;

        for (int slot = 0; slot < rows; slot++)
        {
            int position = top + slot;
            if (position >= _workspace.FilteredCount) break;
            LogEntry? entry = _workspace.EntryAtPosition(position);
            if (entry == null) continue;

            int y = rowsTop + slot;
            bool selected = position == selectedPosition;
            bool focused = _focus == PaneFocus.Logs;
            bool dimmed = _workspace.HasSourceFocus
                          && !string.Equals(entry.SourceFile, _workspace.FocusedSourcePath,
                              StringComparison.OrdinalIgnoreCase);
            Color bg = selected ? (focused ? TuiTheme.SelectBg : TuiTheme.SelectDimBg) : TuiTheme.PanelBg;
            Fill(inner.X, y, inner.Width, bg);

            // Fremde Quellen bleiben stehen, treten bei aktivem Quellenfokus aber zurück.
            Attribute textAttr = new(dimmed ? TuiTheme.Dim : TuiTheme.Text, bg);
            Attribute mutedAttr = new(dimmed ? TuiTheme.Dim : TuiTheme.Muted, bg);

            Color sourceColor = dimmed ? TuiTheme.Dim : TuiTheme.ParseHex(entry.SourceColorHex, TuiTheme.Accent);
            Put(markerX, y, TuiGlyphs.Circle, new Attribute(sourceColor, bg, TextStyle.Bold));

            string time = entry.Timestamp?.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture) ?? "(no time)";
            Put(timeX, y, Fit(time, timeW), mutedAttr);

            string level = LevelAbbreviation(entry.Level);
            Color levelColor = dimmed ? TuiTheme.Dim : TuiTheme.LevelColor(entry.Level);
            TextStyle style = entry.Level is LogLevel.Critical or LogLevel.Error or LogLevel.Warning
                ? TextStyle.Bold : TextStyle.None;
            Put(levelX, y, Fit(level, levelW), new Attribute(levelColor, bg, style));

            if (sourceW > 0)
            {
                string sourceName = entry.SourceFileName;
                Put(sourceX, y, Fit(sourceName, sourceW), new Attribute(sourceColor, bg));
            }

            if (messageW > 0)
                DrawMessage(messageX, y, messageW, SanitizeLine(entry.Message), textAttr, search);

            int captured = position;
            int capturedY = y;
            AddRegion(new Rectangle(inner.X, capturedY, inner.Width, 1),
                () => { FocusPane(PaneFocus.Logs); _workspace.SelectPosition(captured); },
                () =>
                {
                    FocusPane(PaneFocus.Logs);
                    _workspace.SelectPosition(captured);
                    OpenDetail();
                });
        }

        // A subtle continuation hint when more rows exist below the viewport.
        if (rows > 0 && top + rows < _workspace.FilteredCount)
        {
            // The pane border already shows the total; no extra row is taken from the data.
        }
    }

    /// <summary>
    /// Leerer Zustand des Protokolls: Die ersten Schritte stehen als anklickbare Zeilen dort,
    /// wo sonst die Logzeilen liegen. Es werden nur die Zeilen gezeichnet, die hineinpassen;
    /// jede Aktion bekommt genau eine anklickbare Zeile.
    /// </summary>
    private void DrawEmptyState(Rectangle inner, int rowsTop, int rows)
    {
        int x = inner.X + 1;
        int width = inner.Width - 2;
        int limit = rowsTop + rows;
        if (width <= 0 || rows <= 0) return;

        IReadOnlyList<EmptyStateItem> items = BuildLogEmptyStateItems();
        _emptyLogSelection = Math.Clamp(_emptyLogSelection, 0, Math.Max(0, items.Count - 1));
        int y = rowsTop + 1;

        void Line(string text, Attribute attr)
        {
            if (y >= limit) return;
            PutClipped(x, y, text, attr, width);
            y++;
        }

        void ActionLine(int index, string text, Attribute normalAttr)
        {
            if (y >= limit)
            {
                y++;
                return;
            }
            int row = y;
            bool selected = index == _emptyLogSelection;
            bool focused = _focus == PaneFocus.Logs;
            Color bg = selected ? (focused ? TuiTheme.SelectBg : TuiTheme.SelectDimBg) : TuiTheme.PanelBg;
            if (selected)
            {
                Fill(inner.X, row, inner.Width, bg);
                if (focused)
                    Put(inner.X, row, ">", new Attribute(TuiTheme.Accent, bg, TextStyle.Bold));
            }
            Attribute attr = selected ? new Attribute(TuiTheme.Text, bg, TextStyle.Bold) : normalAttr;
            PutClipped(x, row, text, attr, width);
            EmptyStateItem item = items[index];
            AddRegion(new Rectangle(inner.X, row, inner.Width, 1), () =>
            {
                _emptyLogSelection = index;
                item.Invoke();
            });
            y++;
        }

        Line("LumeLite – Your spotlight on errors.", TuiTheme.AccentText);
        Line("Huge logs: memory-mapped · 40-byte records · 30M entries ≈ 1.2 GB", TuiTheme.MutedText);
        Line("", TuiTheme.Base);
        Line("No entries yet.", TuiTheme.MutedText);
        for (int i = 0; i < items.Count; i++)
        {
            if (i == 2) Line("Recently opened:", TuiTheme.MutedText);
            ActionLine(i, items[i].Label, i < 2 ? TuiTheme.AccentText : TuiTheme.Base);
        }
        Line("F10 opens the menu.", TuiTheme.DimText);
    }

    private void DrawMessage(int x, int y, int width, string message, Attribute baseAttr, string search)
    {
        if (string.IsNullOrEmpty(message) || width <= 0) return;
        if (string.IsNullOrEmpty(search))
        {
            PutClipped(x, y, message, baseAttr, width);
            return;
        }

        int used = 0;
        int pos = 0;
        while (pos < message.Length && used < width)
        {
            int hit = message.IndexOf(search, pos, StringComparison.OrdinalIgnoreCase);
            if (hit < 0)
            {
                used += DrawPlainSegment(x + used, y, width - used, message[pos..], baseAttr);
                break;
            }
            if (hit > pos)
                used += DrawPlainSegment(x + used, y, width - used, message[pos..hit], baseAttr);
            if (used >= width) break;
            used += DrawPlainSegment(x + used, y, width - used, message.Substring(hit, search.Length), TuiTheme.SearchMatch);
            pos = hit + search.Length;
        }
    }

    private int DrawPlainSegment(int x, int y, int remaining, string text, Attribute attr)
    {
        if (remaining <= 0 || text.Length == 0) return 0;
        string clipped = ClipNoPad(text, remaining);
        if (clipped.Length == 0) return 0;
        Put(x, y, clipped, attr);
        return Math.Min(remaining, Columns(clipped));
    }

    private static string LevelAbbreviation(LogLevel level) => level switch
    {
        LogLevel.Critical => "CRIT",
        LogLevel.Error => "ERROR",
        LogLevel.Warning => "WARN",
        LogLevel.Info => "INFO",
        LogLevel.Debug => "DEBUG",
        LogLevel.Trace => "TRACE",
        _ => "UNK",
    };

    // ── Statistik ───────────────────────────────────────────────────────────────────────

    private void DrawStatsPane()
    {
        Rectangle rect = _layout.Stats;
        string title = _workspace.IsStatsComputing
            ? "Statistics · computing…"
            : "Statistics · F2:Analysis";
        DrawBox(rect, title, _focus == PaneFocus.Stats);
        Rectangle inner = Deflate(rect);
        if (inner.Width <= 0 || inner.Height <= 0) return;
        AddRegion(inner, () => FocusPane(PaneFocus.Stats));

        List<TuiStatLine> lines = TuiStatsLines.Build(_workspace);
        int rows = inner.Height;
        int maxTop = Math.Max(0, lines.Count - rows);
        int top = Math.Clamp(_workspace.StatsScrollTop, 0, maxTop);
        _workspace.SetStatsScrollTop(top);

        for (int slot = 0; slot < rows; slot++)
        {
            int index = top + slot;
            if (index >= lines.Count) break;
            DrawStatLine(lines[index], inner, inner.Y + slot);
        }
    }

    private void DrawStatLine(TuiStatLine line, Rectangle inner, int y)
    {
        int x = inner.X;
        int width = inner.Width;
        LogStatistics? stats = _workspace.Statistics;

        switch (line.Kind)
        {
            case TuiStatLineKind.Summary:
            {
                int valueWidth = Math.Min(width, Columns(line.Value));
                int labelWidth = Math.Max(0, width - valueWidth - 1);
                PutClipped(x, y, line.Text, TuiTheme.MutedText, labelWidth);
                Put(x + width - valueWidth, y, line.Value, TuiTheme.Base);
                break;
            }
            case TuiStatLineKind.Header:
            {
                string label = line.Text.ToUpperInvariant();
                PutClipped(x, y, label, TuiTheme.AccentText, width);
                int labelWidth = Columns(label);
                if (labelWidth + 2 < width)
                    Put(x + labelWidth + 1, y, new string('─', width - labelWidth - 1), TuiTheme.DimText);
                break;
            }
            case TuiStatLineKind.Level:
            {
                int levelIndex = line.LevelIndex;
                bool selected = _focus == PaneFocus.Stats && levelIndex == _workspace.StatLevelSelection;
                Color bg = selected ? TuiTheme.SelectBg : TuiTheme.PanelBg;
                Fill(inner.X, y, inner.Width, bg);

                LogLevel level = line.Level ?? LogLevel.Unknown;
                Color levelColor = TuiTheme.LevelColor(level);
                Attribute iconAttr = new(line.IsActive ? levelColor : TuiTheme.Dim, bg, TextStyle.Bold);
                Attribute labelAttr = line.IsActive
                    ? new Attribute(TuiTheme.Text, bg, selected ? TextStyle.Bold : TextStyle.None)
                    : new Attribute(TuiTheme.Muted, bg);
                Attribute countAttr = line.IsActive
                    ? new Attribute(TuiTheme.Text, bg)
                    : new Attribute(TuiTheme.Muted, bg);

                Put(x, y, line.IsActive ? TuiGlyphs.Eye : TuiGlyphs.EyeSlash, iconAttr);
                const int labelWidth = 8;
                Put(x + 2, y, Fit(line.Text, labelWidth), labelAttr);

                string countText = line.Value;
                int countWidth = Math.Min(7, Columns(countText));
                int countX = inner.Right - countWidth;
                Put(countX, y, countText, countAttr);

                int barX = x + 2 + labelWidth + 1;
                int barWidth = countX - barX - 1;
                if (barWidth >= 2)
                {
                    long total = Math.Max(1, stats?.TotalEntries ?? 1);
                    long count = countForLevel(stats, level);
                    double ratio = Math.Clamp((double)count / total, 0, 1);
                    int filled = line.IsActive ? (int)Math.Round(ratio * barWidth) : 0;
                    if (count > 0 && filled == 0 && line.IsActive) filled = 1;
                    filled = Math.Clamp(filled, 0, barWidth);
                    Attribute fillAttr = new(line.IsActive ? levelColor : TuiTheme.Dim, bg);
                    Attribute restAttr = new(TuiTheme.Dim, bg);
                    if (filled > 0) Put(barX, y, new string('█', filled), fillAttr);
                    if (filled < barWidth) Put(barX + filled, y, new string('░', barWidth - filled), restAttr);
                }

                int captured = levelIndex;
                AddRegion(new Rectangle(inner.X, y, inner.Width, 1), () =>
                {
                    FocusPane(PaneFocus.Stats);
                    _workspace.SelectStatLevel(captured);
                    Run(_workspace.ToggleSelectedLevelAsync());
                });
                break;
            }
            case TuiStatLineKind.Source:
            {
                Color sourceColor = TuiTheme.ParseHex(line.ColorHex, TuiTheme.Accent);
                Put(x, y, TuiGlyphs.Circle, new Attribute(sourceColor, TuiTheme.PanelBg, TextStyle.Bold));
                DrawTextValue(x + 2, y, width - 2, line.Text, line.Value,
                    new Attribute(TuiTheme.Text, TuiTheme.PanelBg), TuiTheme.MutedText);
                break;
            }
            case TuiStatLineKind.Message:
            {
                Color color = TuiTheme.LevelColor(line.Level ?? LogLevel.Unknown);
                Put(x, y, TuiGlyphs.Circle, new Attribute(color, TuiTheme.PanelBg));
                DrawTextValue(x + 2, y, width - 2, line.Text, line.Value,
                    new Attribute(TuiTheme.Text, TuiTheme.PanelBg), TuiTheme.MutedText);
                break;
            }
            case TuiStatLineKind.Category:
                DrawTextValue(x, y, width, line.Text, line.Value, TuiTheme.Base, TuiTheme.MutedText);
                break;
            case TuiStatLineKind.Empty:
                PutClipped(x, y, line.Text, TuiTheme.MutedText, width);
                break;
        }
    }

    private static long countForLevel(LogStatistics? stats, LogLevel level)
    {
        if (stats == null) return 0;
        return level switch
        {
            LogLevel.Critical => stats.CriticalCount,
            LogLevel.Error => stats.ErrorCount,
            LogLevel.Warning => stats.WarningCount,
            LogLevel.Info => stats.InfoCount,
            LogLevel.Debug => stats.DebugCount,
            LogLevel.Trace => stats.TraceCount,
            _ => stats.UnknownCount,
        };
    }

    private void DrawTextValue(int x, int y, int width, string text, string value, Attribute textAttr, Attribute valueAttr)
    {
        if (width <= 0) return;
        int valueWidth = Columns(value);
        if (valueWidth >= width)
        {
            Put(x, y, Fit(value, width), valueAttr);
            return;
        }
        int textWidth = width - valueWidth - 1;
        if (textWidth > 0) PutClipped(x, y, text, textAttr, textWidth);
        Put(x + width - valueWidth, y, value, valueAttr);
    }

    // ── Analyse ────────────────────────────────────────────────────────────────────────

    private void DrawAnalysisPane()
    {
        Rectangle rect = _layout.Analysis;
        if (rect.IsEmpty) return;
        string title = _workspace.IsAnalyzing && _workspace.AnalysisFindings.Count == 0
            ? "Analysis · computing…"
            : "Analysis · F2:Statistics";
        DrawBox(rect, title, _focus == PaneFocus.Analysis);
        Rectangle inner = Deflate(rect);
        if (inner.Width <= 0 || inner.Height <= 0) return;
        AddRegion(inner, () => FocusPane(PaneFocus.Analysis));

        DrawAnalysisFilterRow(inner);
        int rows = Math.Max(1, inner.Height - 1);
        int y0 = inner.Y + 1;
        _workspace.SetAnalysisViewportRows(rows);

        if (_workspace.TotalCount == 0)
        {
            PutClipped(inner.X, y0, "Open a log to run analysis.", TuiTheme.MutedText, inner.Width);
            return;
        }
        if (_workspace.IsAnalyzing && _workspace.AnalysisFindings.Count == 0)
        {
            PutClipped(inner.X, y0, "Analyzing…", TuiTheme.MutedText, inner.Width);
            return;
        }
        if (_workspace.AnalysisFindings.Count == 0)
        {
            PutClipped(inner.X, y0,
                $"No issues detected in {_workspace.TotalCount:N0} entries.", TuiTheme.MutedText, inner.Width);
            return;
        }
        if (_workspace.VisibleAnalysisFindings.Count == 0)
        {
            PutClipped(inner.X, y0, "No findings match this filter.", TuiTheme.MutedText, inner.Width);
            return;
        }

        int top = _workspace.AnalysisScrollTop;
        int selected = _workspace.SelectedAnalysisIndex;
        for (int slot = 0; slot < rows; slot++)
        {
            int index = top + slot;
            if (index >= _workspace.VisibleAnalysisFindings.Count) break;
            TuiAnalysisFinding finding = _workspace.VisibleAnalysisFindings[index];
            int y = y0 + slot;
            bool selectedRow = index == selected;
            bool focused = _focus == PaneFocus.Analysis;
            Color bg = selectedRow
                ? (focused ? TuiTheme.SelectBg : TuiTheme.SelectDimBg)
                : TuiTheme.PanelBg;
            Fill(inner.X, y, inner.Width, bg);

            Color severityColor = TuiTheme.LevelColor(finding.Result.Severity);
            Put(inner.X, y, TuiGlyphs.Circle, new Attribute(severityColor, bg, TextStyle.Bold));
            Attribute textAttr = new(TuiTheme.Text, bg,
                selectedRow && focused ? TextStyle.Bold : TextStyle.None);
            PutClipped(inner.X + 2, y, finding.Result.Title, textAttr, inner.Width - 2);

            int captured = index;
            int capturedY = y;
            AddRegion(new Rectangle(inner.X, capturedY, inner.Width, 1),
                () => { FocusPane(PaneFocus.Analysis); _workspace.SelectAnalysisIndex(captured); },
                () =>
                {
                    FocusPane(PaneFocus.Analysis);
                    _workspace.SelectAnalysisIndex(captured);
                    OpenFindingDetail();
                });
        }
    }

    private void DrawAnalysisFilterRow(Rectangle inner)
    {
        int x = inner.X;
        int y = inner.Y;
        TuiAnalysisSeverityFilter current = _workspace.AnalysisSeverityFilter;
        foreach (TuiAnalysisSeverityFilter filter in
                 new[]
                 {
                     TuiAnalysisSeverityFilter.All,
                     TuiAnalysisSeverityFilter.Critical,
                     TuiAnalysisSeverityFilter.Warning,
                 })
        {
            string label = filter switch
            {
                TuiAnalysisSeverityFilter.Critical => "Critical",
                TuiAnalysisSeverityFilter.Warning => "Warning",
                _ => "All",
            };
            int width = Columns(label);
            Attribute attr = filter == current ? TuiTheme.AccentText : TuiTheme.MutedText;
            Put(x, y, label, attr);
            TuiAnalysisSeverityFilter captured = filter;
            AddRegion(new Rectangle(x, y, width, 1), () =>
            {
                FocusPane(PaneFocus.Analysis);
                _workspace.SetAnalysisSeverityFilter(captured);
            });
            x += width;
            if (filter != TuiAnalysisSeverityFilter.Warning)
            {
                Put(x, y, " · ", TuiTheme.DimText);
                x += 3;
            }
        }
    }

    // ── Zeitachse ───────────────────────────────────────────────────────────────────────

    private void DrawTimelinePane()
    {
        Rectangle rect = _layout.Timeline;
        string title = $"{TuiGlyphs.Clock} Timeline";
        if (_workspace.HasPendingTimeSelection)
        {
            int start = _workspace.PendingTimeRangeStart;
            int end = _workspace.PendingTimeRangeEnd;
            title += $" · Selection {ShortTime(_workspace.TimelineBuckets[start].StartUtcTicks)}–{ShortTime(_workspace.TimelineBuckets[end].EndUtcTicks)}";
        }
        else if (_workspace.HasActiveTimeRange)
        {
            title += $" · Filter {ShortTime(_workspace.ActiveTimeRangeStart)}–{ShortTime(_workspace.ActiveTimeRangeEnd)}";
        }

        DrawBox(rect, title, _focus == PaneFocus.Timeline);
        Rectangle inner = Deflate(rect);
        if (inner.Width <= 0 || inner.Height <= 0) return;
        AddRegion(inner, () => FocusPane(PaneFocus.Timeline));

        IReadOnlyList<TimelineBucket> buckets = _workspace.TimelineBuckets;
        if (buckets.Count == 0)
        {
            PutClipped(inner.X, inner.Y, "No time data.", TuiTheme.MutedText, inner.Width);
            return;
        }

        Rectangle bars = _layout.TimelineBars;
        Rectangle labels = _layout.TimelineLabels;
        if (bars.Width <= 0 || bars.Height <= 0) return;

        int columns = bars.Width;
        int bucketCount = buckets.Count;
        var counts = new long[columns];
        var errors = new long[columns];
        var warnings = new long[columns];
        var outside = new long[columns];
        var focusCounts = new long[columns];
        var focusErrors = new long[columns];
        var focusWarnings = new long[columns];

        for (int column = 0; column < columns; column++)
        {
            int startBucket = (int)((long)column * bucketCount / columns);
            int endBucket = Math.Max(startBucket + 1, (int)((long)(column + 1) * bucketCount / columns));
            endBucket = Math.Min(endBucket, bucketCount);
            for (int b = startBucket; b < endBucket; b++)
            {
                TimelineBucket bucket = buckets[b];
                counts[column] += bucket.Count;
                errors[column] += bucket.ErrorCount;
                warnings[column] += bucket.WarningCount;
                outside[column] += bucket.OutsideCount;
                focusCounts[column] += bucket.FocusCount;
                focusErrors[column] += bucket.FocusError;
                focusWarnings[column] += bucket.FocusWarning;
            }
        }

        long maxTotal = 1;
        for (int column = 0; column < columns; column++)
            maxTotal = Math.Max(maxTotal, counts[column] + outside[column]);

        int cursorColumnStart = -1, cursorColumnEnd = -1;
        if (_workspace.TimelineCursor >= 0)
        {
            cursorColumnStart = MapBucketToColumn(_workspace.TimelineCursor, bucketCount, columns);
            cursorColumnEnd = Math.Max(cursorColumnStart, MapBucketToColumn(_workspace.TimelineCursor + 1, bucketCount, columns) - 1);
            cursorColumnEnd = Math.Min(columns - 1, cursorColumnEnd);
        }
        int selectionStart = -1, selectionEnd = -1;
        if (_workspace.HasPendingTimeSelection)
        {
            selectionStart = MapBucketToColumn(_workspace.PendingTimeRangeStart, bucketCount, columns);
            selectionEnd = Math.Max(selectionStart, MapBucketToColumn(_workspace.PendingTimeRangeEnd + 1, bucketCount, columns) - 1);
            selectionEnd = Math.Min(columns - 1, selectionEnd);
        }

        int totalCells = bars.Height * 8;
        bool hasSourceFocus = _workspace.HasSourceFocus;
        for (int column = 0; column < columns; column++)
        {
            Color bg = TuiTheme.PanelBg;
            if (column >= selectionStart && column <= selectionEnd) bg = TuiTheme.SelectBg;
            if (column >= cursorColumnStart && column <= cursorColumnEnd) bg = TuiTheme.AccentBg;

            long total = counts[column] + outside[column];
            if (total <= 0)
            {
                for (int row = 0; row < bars.Height; row++)
                    Fill(bars.X + column, bars.Y + row, 1, bg);
                continue;
            }

            int totalUnits = (int)Math.Round((double)total / maxTotal * totalCells);
            if (totalUnits < 1) totalUnits = 1;
            totalUnits = Math.Min(totalUnits, totalCells);

            int outsideUnits = (int)Math.Round((double)outside[column] / total * totalUnits);
            outsideUnits = Math.Clamp(outsideUnits, 0, totalUnits);
            int insideUnits = totalUnits - outsideUnits;
            if (insideUnits == 0 && counts[column] > 0)
            {
                insideUnits = 1;
                outsideUnits = totalUnits - 1;
            }

            // Bei aktivem Quellenfokus steht der Anteil der fokussierten Quelle voll deckend
            // unten; der Rest derselben Auswahl stapelt sich gedimmt darüber, außerhalb der
            // Auswahl folgt wie bisher der gedimmteste Abschnitt. Ohne Fokus ist der gesamte
            // Auswahlanteil der Fokusabschnitt und das Verhalten unverändert.
            long focusCount = hasSourceFocus ? Math.Clamp(focusCounts[column], 0, counts[column]) : counts[column];
            long remainderCount = counts[column] - focusCount;
            int focusUnits;
            if (insideUnits <= 0 || counts[column] <= 0)
            {
                focusUnits = 0;
            }
            else if (remainderCount == 0)
            {
                focusUnits = insideUnits;
            }
            else if (insideUnits == 1)
            {
                focusUnits = focusCount > 0 ? 1 : 0;
            }
            else
            {
                focusUnits = (int)Math.Round((double)focusCount / counts[column] * insideUnits);
                focusUnits = Math.Clamp(focusUnits, focusCount > 0 ? 1 : 0, insideUnits - 1);
            }
            int remainderUnits = insideUnits - focusUnits;

            long focusedErrors = hasSourceFocus ? focusErrors[column] : errors[column];
            long focusedWarnings = hasSourceFocus ? focusWarnings[column] : warnings[column];
            var focusSections = SplitSeverityUnits(focusUnits, focusCount, focusedWarnings, focusedErrors);
            var remainderSections = SplitSeverityUnits(remainderUnits, remainderCount,
                Math.Max(0, warnings[column] - focusedWarnings),
                Math.Max(0, errors[column] - focusedErrors));
            int outsideStart = insideUnits;

            for (int row = 0; row < bars.Height; row++)
            {
                int y = bars.Y + row;
                int rowBottom = bars.Y + bars.Height - 1;
                int fromBottom = rowBottom - y;
                int unitStart = fromBottom * 8;
                int covered = Math.Clamp(totalUnits - unitStart, 0, 8);
                if (covered <= 0)
                {
                    Fill(bars.X + column, y, 1, bg);
                    continue;
                }

                int topUnit = unitStart + covered - 1;
                Color color;
                if (topUnit >= outsideStart) color = TuiTheme.Border;
                else if (topUnit < focusUnits) color = SeverityColor(topUnit, focusSections, dimmed: false);
                else color = SeverityColor(topUnit - focusUnits, remainderSections, dimmed: true);

                char block = covered >= 8 ? '█' : "▁▂▃▄▅▆▇"[covered - 1];
                Put(bars.X + column, y, block.ToString(), new Attribute(color, bg));
            }
        }

        DrawTimelineSelectionFrame(bars, selectionStart, selectionEnd,
            cursorColumnStart, cursorColumnEnd);

        // Labels and cursor marker.
        Fill(labels.X, labels.Y, labels.Width, TuiTheme.PanelBg);
        string left = ShortDateTime(buckets[0].StartUtcTicks);
        string right = ShortDateTime(buckets[bucketCount - 1].StartUtcTicks);
        PutClipped(labels.X, labels.Y, left, TuiTheme.MutedText, labels.Width);
        int rightWidth = Math.Min(labels.Width, Columns(right));
        int rightStart = labels.X + labels.Width - rightWidth;
        int leftEnd = labels.X + Columns(left);
        if (rightWidth > 0 && rightStart > leftEnd + 1)
            Put(rightStart, labels.Y, right, TuiTheme.MutedText);
        else
            rightStart = labels.X + labels.Width;

        if (cursorColumnStart >= 0)
        {
            int markerX = labels.X + Math.Clamp((cursorColumnStart + cursorColumnEnd) / 2, 0, labels.Width - 1);
            if (markerX > leftEnd && markerX < rightStart)
                Put(markerX, labels.Y, "▲", new Attribute(TuiTheme.Accent, TuiTheme.PanelBg, TextStyle.Bold));
        }
    }

    private static int MapBucketToColumn(int bucket, int bucketCount, int columns)
        => (int)((long)Math.Clamp(bucket, 0, bucketCount) * columns / bucketCount);

    /// <summary>
    /// Umrandet eine offene Zeitauswahl in der Balkenfläche. Der Tint allein reduziert
    /// manche Terminals auf dieselbe dunkle Hintergrundfarbe; Rahmenzeichen bleiben auch
    /// dann sichtbar, wenn die Palette auf 16 Farben zusammenschrumpft.
    /// </summary>
    private void DrawTimelineSelectionFrame(Rectangle bars,
        int selectionStart, int selectionEnd, int cursorColumnStart, int cursorColumnEnd)
    {
        if (selectionStart < 0 || selectionEnd < selectionStart || bars.Height <= 0) return;

        int left = bars.X + selectionStart;
        int right = bars.X + selectionEnd;
        int top = bars.Y;
        int bottom = bars.Y + bars.Height - 1;

        Attribute FrameAttr(int column)
        {
            Color bg = column >= cursorColumnStart && column <= cursorColumnEnd
                ? TuiTheme.AccentBg
                : TuiTheme.SelectBg;
            return new Attribute(TuiTheme.Text, bg, TextStyle.Bold);
        }

        if (selectionStart == selectionEnd)
        {
            for (int y = top; y <= bottom; y++)
                Put(left, y, "┃", FrameAttr(left));
            return;
        }

        if (bars.Height == 1)
        {
            Put(left, top, "┏", FrameAttr(left));
            Put(right, top, "┓", FrameAttr(right));
            return;
        }

        Put(left, top, "┏", FrameAttr(left));
        Put(right, top, "┓", FrameAttr(right));
        Put(left, bottom, "┗", FrameAttr(left));
        Put(right, bottom, "┛", FrameAttr(right));
        for (int y = top + 1; y < bottom; y++)
        {
            Put(left, y, "┃", FrameAttr(left));
            Put(right, y, "┃", FrameAttr(right));
        }
    }

    /// <summary>
    /// Teilt die Zeichenzellen eines Balkenabschnitts von unten nach oben in normale,
    /// Warn- und Fehleranteile; unten liegt der Normalfall, oben die Fehler.
    /// </summary>
    private static (int Normal, int Warning, int Error) SplitSeverityUnits(
        int units, long count, long warnings, long errors)
    {
        if (units <= 0 || count <= 0) return (0, 0, 0);
        int errorUnits = (int)Math.Round((double)errors / count * units);
        errorUnits = Math.Clamp(errorUnits, 0, units);
        int warningUnits = (int)Math.Round((double)warnings / count * units);
        warningUnits = Math.Clamp(warningUnits, 0, units - errorUnits);
        return (units - errorUnits - warningUnits, warningUnits, errorUnits);
    }

    private static Color SeverityColor(
        int offset, (int Normal, int Warning, int Error) sections, bool dimmed)
    {
        if (offset >= sections.Normal + sections.Warning)
            return dimmed ? TuiTheme.ErrorDim : TuiTheme.Error;
        if (offset >= sections.Normal)
            return dimmed ? TuiTheme.WarningDim : TuiTheme.Warning;
        return dimmed ? TuiTheme.InfoDim : TuiTheme.Info;
    }

    // ── Eingabe, Status und Fußzeile ────────────────────────────────────────────────────

    private void DrawCommandLine(int width, int height)
    {
        int y = height - 2;
        Fill(0, y, width, TuiTheme.Bar);

        if (_inputMode != InputMode.None)
        {
            string prefix = _inputMode == InputMode.Search ? $"{TuiGlyphs.Search} Search: " : $"{TuiGlyphs.Filter} Filter: ";
            Put(0, y, prefix, TuiTheme.FooterKey);
            int startX = Columns(prefix);
            int available = Math.Max(1, width - startX - 1);
            int start = 0;
            if (_inputText.Length > available)
                start = Math.Clamp(_inputCursor - available + 1, 0, _inputText.Length - available);
            int cursor = Math.Clamp(_inputCursor - start, 0, available - 1);
            string window = _inputText.Substring(start, Math.Min(available, _inputText.Length - start));
            if (cursor < window.Length)
            {
                PutClipped(startX, y, window[..cursor], TuiTheme.BarText, available);
                Put(startX + cursor, y, " ", new Attribute(TuiTheme.Bg, TuiTheme.Accent));
                if (cursor + 1 < window.Length)
                    PutClipped(startX + cursor + 1, y, window[(cursor + 1)..], TuiTheme.BarText,
                        available - cursor - 1);
            }
            else
            {
                PutClipped(startX, y, window, TuiTheme.BarText, available);
                if (startX + cursor < width)
                    Put(startX + cursor, y, " ", new Attribute(TuiTheme.Bg, TuiTheme.Accent));
            }
            Put(0, y, prefix, TuiTheme.FooterKey);
            return;
        }

        var rightParts = new List<(string Text, Attribute Attr, Action? Action)>();
        if (!string.IsNullOrEmpty(_workspace.SearchQuery))
        {
            int current = _workspace.SearchCurrentNumber;
            string search = _workspace.IsSearching
                ? $"Search running: \"{_workspace.SearchQuery}\""
                : current > 0
                    ? $"Search \"{_workspace.SearchQuery}\" {current}/{_workspace.SearchMatchCount:N0}"
                    : $"Search \"{_workspace.SearchQuery}\" 0 matches";
            rightParts.Add((search, TuiTheme.Footer, () => BeginInput(InputMode.Search, _workspace.SearchQuery)));
        }
        if (!_workspace.FollowTail)
        {
            string follow = _workspace.PendingNewCount > 0
                ? $"↓ Auto-Scroll paused · {_workspace.PendingNewCount:N0} new (G)"
                : "↓ Auto-Scroll paused (G)";
            rightParts.Add((follow, new Attribute(TuiTheme.Warning, TuiTheme.HeaderBg, TextStyle.Bold),
                () => _workspace.GoToEnd()));
        }
        else
        {
            rightParts.Add(("↓ Auto-Scroll active", new Attribute(TuiTheme.Info, TuiTheme.HeaderBg), null));
        }

        string right = string.Join("  ", rightParts.Select(p => p.Text));
        int rightWidth = Math.Min(width / 2, Columns(right));
        int rightX = width - rightWidth;
        if (rightWidth > 0)
        {
            int x = rightX;
            foreach (var part in rightParts)
            {
                string fitted = Fit(part.Text, width - x);
                if (fitted.Length == 0 || x >= width) break;
                Put(x, y, fitted, part.Attr);
                int w = Columns(fitted);
                if (part.Action != null)
                {
                    Action action = part.Action;
                    AddRegion(new Rectangle(x, y, w, 1), action);
                }
                x += w + 2;
            }
        }

        string left = "";
        if (_workspace.IsLoading && !string.IsNullOrEmpty(_workspace.LoadingText))
            left = _workspace.LoadingText;
        else
        {
            var activity = new List<string>();
            if (_workspace.IsFiltering) activity.Add("Filtering…");
            if (_workspace.IsSearching) activity.Add("Searching…");
            if (_workspace.IsStatsComputing && _workspace.Statistics == null) activity.Add("Computing statistics…");
            if (_workspace.IsAnalyzing) activity.Add("Analyzing…");
            left = activity.Count > 0
                ? string.Join(" · ", activity) + (_workspace.StatusMessage.Length > 0 ? "  ·  " + _workspace.StatusMessage : "")
                : _workspace.StatusMessage;
        }
        if (MouseReleased)
            left = "Mouse released: select terminal text with the mouse · M captures it again"
                   + (left.Length > 0 ? "  ·  " + left : "");
        if (!string.IsNullOrEmpty(left))
        {
            Attribute attr = (_workspace.IsLoading || MouseReleased) ? TuiTheme.FooterKey : TuiTheme.BarText;
            PutClipped(1, y, left, attr, Math.Max(0, rightX - 3));
        }
    }

    private void DrawFooter(int width, int height)
    {
        int y = height - 1;
        Fill(0, y, width, TuiTheme.Bar);
        List<Hint> hints = BuildHints();

        string quitKey = "^Q";
        string quitLabel = "Quit";
        int quitWidth = Columns(quitKey) + 1 + Columns(quitLabel);
        int quitX = width - quitWidth - 1;
        Put(quitX, y, quitKey, TuiTheme.FooterKey);
        Put(quitX + Columns(quitKey) + 1, y, quitLabel, TuiTheme.FooterMuted);
        AddRegion(new Rectangle(quitX, y, quitWidth, 1), () => QuitRequested?.Invoke());

        int limit = quitX - 2;
        int x = 1;
        foreach (Hint hint in hints)
        {
            int keyWidth = Columns(hint.Key);
            int labelWidth = Columns(hint.Label);
            int total = keyWidth + 1 + labelWidth;
            if (x + total > limit) break;
            Put(x, y, hint.Key, TuiTheme.FooterKey);
            Put(x + keyWidth + 1, y, hint.Label, TuiTheme.Footer);
            if (hint.Action != null)
            {
                Action action = hint.Action;
                AddRegion(new Rectangle(x, y, total, 1), action);
            }
            x += total + 2;
        }
    }

    private List<Hint> BuildHints()
    {
        string? source = _workspace.SelectedSourcePath;
        var hints = new List<Hint>();
        switch (_focus)
        {
            case PaneFocus.Sources:
                if (IsSourceEmptyState)
                {
                    hints.Add(new Hint("↑↓", "Select", null));
                    hints.Add(new Hint("Enter", "Open", () => OpenFilesRequested?.Invoke()));
                    hints.Add(new Hint("O", "Files", () => OpenFilesRequested?.Invoke()));
                    break;
                }
                hints.Add(new Hint("↑↓", "Source", null));
                if (source != null)
                {
                    string path = source;
                    hints.Add(new Hint("Space", "Visible",
                        () => Run(_workspace.ToggleSourceVisibilityAsync(path))));
                    hints.Add(new Hint("Enter", "Only this", () => Run(_workspace.ShowOnlySourceAsync(path))));
                    hints.Add(new Hint("F", _workspace.HasSourceFocus ? "Focus off" : "Focus",
                        () => Run(_workspace.ToggleSourceFocusAsync(path))));
                    hints.Add(new Hint("L", "Live", () => _workspace.ToggleLive(path)));
                    hints.Add(new Hint("Del", "Close", () => _workspace.RemoveSource(path)));
                }
                hints.Add(new Hint("O", "Files", () => OpenFilesRequested?.Invoke()));
                break;
            case PaneFocus.Logs:
                if (IsLogEmptyState)
                {
                    hints.Add(new Hint("↑↓", "Select", null));
                    hints.Add(new Hint("Enter", "Run", () => RunSelectedEmptyLogItem()));
                    hints.Add(new Hint("O", "Files", () => OpenFilesRequested?.Invoke()));
                    break;
                }
                hints.Add(new Hint("↑↓", "Line", null));
                hints.Add(new Hint("Enter", "Detail", OpenDetail));
                hints.Add(new Hint("/", "Search", () => BeginInput(InputMode.Search, _workspace.SearchQuery)));
                hints.Add(new Hint("f", "Filter", () => BeginInput(InputMode.Filter, _workspace.FilterText)));
                hints.Add(new Hint("n/N", "Match", () => _workspace.SearchNext()));
                hints.Add(new Hint("End", "Auto-scroll", () => _workspace.GoToEnd()));
                if (_workspace.HasSourceFocus)
                    hints.Add(new Hint("Esc", "Clear focus", () => Run(_workspace.ClearSourceFocusAsync())));
                break;
            case PaneFocus.Stats:
                hints.Add(new Hint("↑↓", "Level", null));
                hints.Add(new Hint("Space", "Level on/off", () => Run(_workspace.ToggleSelectedLevelAsync())));
                hints.Add(new Hint("PgUp/PgDn", "Scroll", null));
                hints.Add(new Hint("F2", "Analysis", ToggleRightPane));
                break;
            case PaneFocus.Analysis:
                hints.Add(new Hint("↑↓", "Finding", null));
                hints.Add(new Hint("Enter", "Detail", OpenFindingDetail));
                hints.Add(new Hint("J", "Jump", () => JumpToSelectedFindingEntry()));
                hints.Add(new Hint("T", "Filter", () => _workspace.CycleAnalysisSeverityFilter()));
                hints.Add(new Hint("F2", "Stats", ToggleRightPane));
                break;
            case PaneFocus.Timeline:
                hints.Add(new Hint("←→", "Time", null));
                hints.Add(new Hint("Shift+←→", "Select", null));
                hints.Add(new Hint("Enter", "Apply", () => Run(_workspace.ApplyTimelineSelectionAsync())));
                hints.Add(new Hint("Esc",
                    _workspace.HasSourceFocus && !_workspace.HasPendingTimeSelection ? "Clear focus" : "Discard/Clear",
                    () =>
                    {
                        if (_workspace.HasPendingTimeSelection || !_workspace.HasSourceFocus)
                            Run(_workspace.CancelTimelineSelectionOrClearFilterAsync());
                        else
                            Run(_workspace.ClearSourceFocusAsync());
                    }));
                break;
        }
        hints.Add(new Hint("Tab", "Pane", () => CycleFocus(1)));
        hints.Add(new Hint("F1", "Help", OpenHelp));
        return hints;
    }

    // ── Menü ────────────────────────────────────────────────────────────────────────────

    private void DrawMenu(int width, int height)
    {
        IReadOnlyList<MenuModel> menus = BuildMenus();
        if (_menuIndex < 0 || _menuIndex >= menus.Count) return;
        IReadOnlyList<MenuItemModel> items = menus[_menuIndex].Items;

        int menuWidth = 26;
        foreach (MenuItemModel item in items)
            menuWidth = Math.Max(menuWidth, Columns(item.Label) + 4);
        menuWidth = Math.Min(menuWidth, Math.Max(10, width - 2));
        int menuHeight = Math.Min(items.Count + 2, Math.Max(3, height - 3));
        int x = 1;
        if (_menuIndex < _menuTitleRects.Count) x = _menuTitleRects[_menuIndex].X;
        x = Math.Clamp(x, 0, Math.Max(0, width - menuWidth));
        int y = 1;
        var rect = new Rectangle(x, y, menuWidth, menuHeight);
        DrawBox(rect, string.Empty, focused: true, CloseMenu);

        for (int i = 0; i < items.Count && y + 1 + i < y + menuHeight - 1; i++)
        {
            int rowY = y + 1 + i;
            MenuItemModel item = items[i];
            if (item.Separator)
            {
                Put(x + 1, rowY, new string('─', menuWidth - 2), TuiTheme.DimText);
                continue;
            }
            bool selected = i == _menuItem;
            Fill(x + 1, rowY, menuWidth - 2, selected ? TuiTheme.SelectBg : TuiTheme.PanelBg);
            Put(x + 2, rowY, Fit(item.Label, menuWidth - 4), selected ? TuiTheme.MenuSelected : TuiTheme.Base);
            Action? action = item.Action;
            AddRegion(new Rectangle(x + 1, rowY, menuWidth - 2, 1), () =>
            {
                CloseMenu();
                action?.Invoke();
            });
        }
    }

    // ── Detail- und Hilfe-Overlay ───────────────────────────────────────────────────────

    private void DrawDetail(int width, int height)
    {
        if (_detailEntry == null)
        {
            CloseOverlay();
            return;
        }
        int overlayWidth = Math.Clamp(width - 6, 30, Math.Min(110, width - 2));
        int textWidth = Math.Max(10, overlayWidth - 2);
        List<OverlayLine> lines = BuildDetailLines(_detailEntry, textWidth);
        DrawOverlay(width, height, $"Detail · {_detailEntry.SourceFileName}:{_detailEntry.LineNumber}",
            lines, "↑↓ PgUp/PgDn Scroll   Esc/Enter/× Close");
    }

    private void DrawFinding(int width, int height)
    {
        if (_detailFinding is not { } finding)
        {
            CloseOverlay();
            return;
        }
        int overlayWidth = Math.Clamp(width - 6, 30, Math.Min(110, width - 2));
        List<OverlayLine> lines = BuildFindingLines(finding, Math.Max(10, overlayWidth - 2));
        DrawOverlay(width, height, $"Finding · {finding.Result.AnalyzerName}", lines,
            "↑↓ PgUp/PgDn Scroll   J Jump to entry   Esc/Enter/× Close");
    }

    private void DrawHelp(int width, int height)
    {
        int overlayWidth = Math.Clamp(width - 6, 34, Math.Min(100, width - 2));
        List<OverlayLine> lines = BuildHelpLines(Math.Max(10, overlayWidth - 2));
        DrawOverlay(width, height, $"{TuiGlyphs.Info} Help and key bindings", lines,
            "↑↓ PgUp/PgDn Scroll   Esc/Enter/× Close");
    }

    private void DrawOverlay(int screenWidth, int screenHeight, string title,
                             List<OverlayLine> lines, string footerText)
    {
        int overlayWidth = Math.Clamp(screenWidth - 6, 30, Math.Min(110, screenWidth - 2));
        int overlayHeight = Math.Clamp(screenHeight - 4, 10, Math.Min(32, screenHeight - 2));
        int x = Math.Max(0, (screenWidth - overlayWidth) / 2);
        int y = Math.Max(0, (screenHeight - overlayHeight) / 2);
        var rect = new Rectangle(x, y, overlayWidth, overlayHeight);
        DrawBox(rect, title, focused: true, CloseOverlay);
        Rectangle inner = Deflate(rect);
        int contentRows = Math.Max(1, inner.Height - 1);
        int maxScroll = Math.Max(0, lines.Count - contentRows);
        _overlayScroll = Math.Clamp(_overlayScroll, 0, maxScroll);

        for (int row = 0; row < contentRows; row++)
        {
            int index = _overlayScroll + row;
            if (index >= lines.Count) break;
            OverlayLine line = lines[index];
            PutClipped(inner.X, inner.Y + row, line.Text, line.Attr, inner.Width);
        }

        int hintY = inner.Y + contentRows;
        Fill(inner.X, hintY, inner.Width, TuiTheme.HeaderBg);
        PutClipped(inner.X + 1, hintY, footerText, TuiTheme.BarMuted, inner.Width - 2);
        AddRegion(new Rectangle(inner.X, hintY, inner.Width, 1), CloseOverlay);
    }

    private List<OverlayLine> BuildDetailLines(LogEntry entry, int width)
    {
        var lines = new List<OverlayLine>();
        Attribute label = new(TuiTheme.Muted, TuiTheme.PanelBg);
        Attribute value = new(TuiTheme.Text, TuiTheme.PanelBg);
        Attribute section = new(TuiTheme.Accent, TuiTheme.PanelBg, TextStyle.Bold);

        void AddWrapped(string text, Attribute attr)
        {
            foreach (string part in WrapText(text, width))
                lines.Add(new OverlayLine(part, attr));
        }

        void AddPair(string name, string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            AddWrapped($"{name}: {text}", value);
        }

        AddPair("Time", entry.Timestamp?.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture) ?? "(no time)");
        AddPair("Level", TuiStatsLines.LevelLabel(entry.Level));
        AddPair("Source", $"{entry.SourceFileName}:{entry.LineNumber}");
        AddPair("Category", entry.Category);
        AddPair("Process", entry.ProcessId);
        AddPair("Thread", entry.ThreadId);
        lines.Add(new OverlayLine("", value));
        lines.Add(new OverlayLine("MESSAGE", section));
        AddWrapped(string.IsNullOrEmpty(entry.Message) ? "(empty)" : entry.Message, value);
        lines.Add(new OverlayLine("", value));
        lines.Add(new OverlayLine("RAW LINE", section));
        AddWrapped(string.IsNullOrEmpty(entry.RawLine) ? "(empty)" : entry.RawLine, new Attribute(TuiTheme.Text, TuiTheme.PanelBg));
        return lines;
    }

    private static List<OverlayLine> BuildFindingLines(TuiAnalysisFinding finding, int width)
    {
        var lines = new List<OverlayLine>();
        Attribute normal = new(TuiTheme.Text, TuiTheme.PanelBg);
        Attribute muted = new(TuiTheme.Muted, TuiTheme.PanelBg);
        Attribute section = new(TuiTheme.Accent, TuiTheme.PanelBg, TextStyle.Bold);
        Attribute fixAttr = new(TuiTheme.Live, TuiTheme.PanelBg);

        void AddWrapped(string text, Attribute attr)
        {
            foreach (string part in WrapText(text, width))
                lines.Add(new OverlayLine(part, attr));
        }

        void AddSection(string title)
        {
            lines.Add(new OverlayLine("", normal));
            lines.Add(new OverlayLine(title, section));
        }

        void AddPair(string name, string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            AddWrapped($"{name}: {text}", normal);
        }

        AnalysisResult result = finding.Result;
        AddWrapped(result.Title, new Attribute(TuiTheme.LevelColor(result.Severity),
            TuiTheme.PanelBg, TextStyle.Bold));
        lines.Add(new OverlayLine("", normal));
        AddPair("Severity", TuiStatsLines.LevelLabel(result.Severity));
        AddPair("Analyzer", result.AnalyzerName);
        AddPair("Source", finding.SourceName);
        AddPair("Time", finding.Timestamp?.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture));
        AddPair("Related entries", result.RelatedEntryIds.Count.ToString("N0", CultureInfo.InvariantCulture));

        AddSection("DESCRIPTION");
        AddWrapped(string.IsNullOrWhiteSpace(result.Description) ? "(none)" : result.Description, normal);
        if (!string.IsNullOrWhiteSpace(result.SuggestedFix))
        {
            AddSection("SUGGESTED FIX");
            AddWrapped(result.SuggestedFix, fixAttr);
        }
        if (result.RelatedEntryIds.Count > 0)
        {
            lines.Add(new OverlayLine("", normal));
            AddWrapped("Press J to jump to the first visible related log entry.", muted);
        }
        return lines;
    }

    private static List<OverlayLine> BuildHelpLines(int width)
    {
        var lines = new List<OverlayLine>();
        Attribute section = new(TuiTheme.Accent, TuiTheme.PanelBg, TextStyle.Bold);
        Attribute keyAttr = new(TuiTheme.Accent, TuiTheme.PanelBg, TextStyle.Bold);
        Attribute normal = new(TuiTheme.Text, TuiTheme.PanelBg);

        lines.Add(new OverlayLine("LumeLite – Your spotlight on errors.", section));
        foreach (string part in WrapText(
                     "Huge logs: memory-mapped · 40-byte records · 30M entries ≈ 1.2 GB", width))
            lines.Add(new OverlayLine(part, normal));

        void AddSection(string title)
        {
            lines.Add(new OverlayLine("", normal));
            lines.Add(new OverlayLine(title.ToUpperInvariant(), section));
        }

        void Add(string key, string description)
        {
            string prefix = key.PadRight(22);
            foreach (string part in WrapText(prefix + description, width))
                lines.Add(new OverlayLine(part, normal));
        }

        AddSection("General");
        Add("Tab / Shift+Tab", "Switch pane");
        Add("Alt+1 … Alt+5", "Sources, Log, Statistics, Timeline, Analysis");
        Add("F2", "Switch right pane (Statistics / Analysis)");
        Add("F10", "Open menu");
        Add("F1 or ?", "This help");
        Add("O", "Open or add files");
        Add("Ctrl+Q", "Quit application");

        AddSection("Empty state");
        Add("↑ / ↓, Enter", "Select and run an action (Log)");
        Add("Tab, ↑ / ↓, Enter", "Open files in the Sources pane");
        Add("O / Click", "Open file dialog");
        Add("Sample logs", "Load sample-*.* from the samples folder");
        Add("Recently opened", "Load an entry again with arrows and Enter or a click");
        Add("F10", "All actions are also available in the menu");

        AddSection("Sources");
        Add("↑ / ↓", "Select source");
        Add("Space", "Show or hide source");
        Add("Enter", "Show only this source / show all");
        Add("F", "Set or clear source focus");
        Add("L", "Toggle file live mode (read new lines)");
        Add("Del", "Close source");

        AddSection("Log");
        Add("↑ / ↓, PgUp / PgDn", "Move by line or page");
        Add("Home / End", "Start or end");
        Add("G", "Jump to the end and enable auto-scroll");
        Add("Enter", "Show the full line");
        Add("/", "Search the filtered lines");
        Add("n / N", "Next / previous match");
        Add("f", "Edit text filter (! excludes)");
        Add("Esc", "Clear source focus or search");

        AddSection("Statistics");
        Add("↑ / ↓", "Select level");
        Add("Space / Enter", "Show or hide the selected level");
        Add("PgUp / PgDn", "Scroll statistics");
        Add("Esc", "Clear source focus");

        AddSection("Analysis");
        Add("↑ / ↓, PgUp / PgDn", "Select finding");
        Add("Home / End", "First / last finding");
        Add("T", "Cycle severity filter (All, Critical, Warning)");
        Add("Enter / Space", "Show finding details");
        Add("J", "Jump to related log entry");
        Add("Esc", "Clear source focus");

        AddSection("Timeline");
        Add("← / →", "Move time cursor and jump to the time");
        Add("Shift+← / →", "Select a time range");
        Add("Enter", "Apply the time range as a filter");
        Add("Esc", "Discard selection, clear source focus, or clear time filter");

        AddSection("Mouse");
        Add("Click", "Focus pane, select line or source");
        Add("Double-click", "Open log line in Detail");
        Add("Mouse wheel", "Scroll the pane under the pointer");
        Add("Shift+click", "Select a time range in the Timeline");
        Add("Focus chip", "Click in the header to clear source focus");
        Add("Footer", "Labeled commands are clickable");
        Add("M", "Release mouse for terminal text selection / capture again");
        return lines;
    }

    // ── Zeichenhelfer ───────────────────────────────────────────────────────────────────

    private void DrawBox(Rectangle rect, string title, bool focused, Action? closeAction = null)
    {
        if (rect.Width < 2 || rect.Height < 2) return;
        FillArea(rect, TuiTheme.Base);
        Color borderColor = focused ? TuiTheme.BorderFocus : TuiTheme.Border;
        Attribute borderAttr = new(borderColor, TuiTheme.PanelBg, focused ? TextStyle.Bold : TextStyle.None);
        Attribute titleAttr = new(focused ? TuiTheme.Accent : TuiTheme.Muted, TuiTheme.PanelBg,
            focused ? TextStyle.Bold : TextStyle.None);

        Put(rect.X, rect.Y, "┌" + new string('─', rect.Width - 2) + "┐", borderAttr);
        for (int row = 1; row < rect.Height - 1; row++)
        {
            Put(rect.X, rect.Y + row, "│", borderAttr);
            Put(rect.Right - 1, rect.Y + row, "│", borderAttr);
        }
        Put(rect.X, rect.Bottom - 1, "└" + new string('─', rect.Width - 2) + "┘", borderAttr);
        if (!string.IsNullOrEmpty(title) && rect.Width > 6)
        {
            int titleWidth = closeAction != null ? Math.Max(1, rect.Width - 8) : rect.Width - 4;
            string fitted = Fit($" {title} ", titleWidth);
            Put(rect.X + 2, rect.Y, fitted, titleAttr);
        }
        if (closeAction != null && rect.Width > 8)
        {
            int closeX = rect.Right - 4;
            Put(closeX, rect.Y, " × ", new Attribute(TuiTheme.Text, TuiTheme.PanelBg, TextStyle.Bold));
            AddRegion(new Rectangle(closeX, rect.Y, 3, 1), closeAction);
        }
    }

    private void Fill(int x, int y, int width, Color background)
        => Fill(x, y, width, new Attribute(TuiTheme.Text, background));

    private void Fill(int x, int y, int width, Attribute attr)
    {
        int clipped = Math.Min(width, Viewport.Width - x);
        if (clipped <= 0 || y < 0 || y >= Viewport.Height) return;
        SetAttribute(attr);
        AddStr(x, y, new string(' ', clipped));
    }

    private void FillArea(Rectangle rect, Attribute attr)
    {
        for (int y = rect.Y; y < rect.Y + rect.Height; y++)
            Fill(rect.X, y, rect.Width, attr);
    }

    private void AddRegion(Rectangle rect, Action action, Action? doubleClick = null)
    {
        if (rect.Width <= 0 || rect.Height <= 0) return;
        _regions.Add(new HitRegion(rect, action, doubleClick));
    }

    private void Put(int x, int y, string text, Attribute attr)
    {
        if (string.IsNullOrEmpty(text) || x < 0 || y < 0 || x >= Viewport.Width || y >= Viewport.Height) return;
        string fitted = FitNoEllipsis(SanitizeLine(text), Viewport.Width - x);
        if (fitted.Length == 0) return;
        SetAttribute(attr);
        AddStr(x, y, fitted);
    }

    private void PutClipped(int x, int y, string text, Attribute attr, int maxWidth)
    {
        if (string.IsNullOrEmpty(text) || maxWidth <= 0 || x < 0 || y < 0
            || x >= Viewport.Width || y >= Viewport.Height) return;
        int allowed = Math.Min(maxWidth, Viewport.Width - x);
        if (allowed <= 0) return;
        string fitted = Fit(SanitizeLine(text), allowed);
        if (fitted.Length == 0) return;
        SetAttribute(attr);
        AddStr(x, y, fitted);
    }

    /// <summary>Keeps a single log line from smuggling control characters into the screen buffer.</summary>
    private static string SanitizeLine(string text)
    {
        int bad = -1;
        for (int i = 0; i < text.Length; i++)
        {
            char ch = text[i];
            if (ch < ' ' || ch == '\u007F')
            {
                bad = i;
                break;
            }
        }
        if (bad < 0) return text;

        var builder = new System.Text.StringBuilder(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            char ch = text[i];
            builder.Append(ch < ' ' || ch == '\u007F' ? ' ' : ch);
        }
        return builder.ToString();
    }

    private static string Fit(string text, int width)
    {
        if (width <= 0 || text.Length == 0) return string.Empty;
        if (Columns(text) <= width) return text;
        if (width == 1) return "…";
        string head = TextFormatter.ClipOrPad(text, width - 1);
        return head + "…";
    }

    private static string FitNoEllipsis(string text, int width)
    {
        if (width <= 0 || text.Length == 0) return string.Empty;
        if (Columns(text) <= width) return text;
        return ClipNoPad(text, width);
    }

    private static string ClipNoPad(string text, int width)
    {
        if (width <= 0 || text.Length == 0) return string.Empty;
        if (Columns(text) <= width) return text;
        return TextFormatter.ClipOrPad(text, width);
    }

    private static int Columns(string text)
        => string.IsNullOrEmpty(text) ? 0 : UnicodeCalculator.GetWidth(text, null);

    private static Rectangle Deflate(Rectangle rect)
        => rect.Width <= 2 || rect.Height <= 2
            ? Rectangle.Empty
            : new Rectangle(rect.X + 1, rect.Y + 1, rect.Width - 2, rect.Height - 2);

    private static string ShortTime(long utcTicks)
        => new DateTime(utcTicks, DateTimeKind.Utc).ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture);

    private static string ShortDateTime(long utcTicks)
        => new DateTime(utcTicks, DateTimeKind.Utc).ToLocalTime().ToString("dd.MM. HH:mm:ss", CultureInfo.InvariantCulture);

    private static int CountSetBits(uint value)
    {
        int count = 0;
        while (value != 0)
        {
            value &= value - 1;
            count++;
        }
        return count;
    }

    private static List<string> WrapText(string text, int width)
    {
        var result = new List<string>();
        if (string.IsNullOrEmpty(text)) return result;
        string normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
        foreach (string rawParagraph in normalized.Split('\n'))
        {
            if (rawParagraph.Length == 0)
            {
                result.Add(string.Empty);
                continue;
            }
            string paragraph = rawParagraph.Replace("\t", "    ");
            string rest = paragraph;
            while (rest.Length > 0)
            {
                if (Columns(rest) <= width)
                {
                    result.Add(rest);
                    break;
                }
                string piece = ClipNoPad(rest, width);
                if (piece.Length == 0) break;
                result.Add(piece);
                rest = rest[piece.Length..];
            }
        }
        return result;
    }
}
