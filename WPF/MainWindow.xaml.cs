using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using LumeLite.Core.Models;
using LumeLite.Core.Plugins;
using LumeLite.WPF.ViewModels;

namespace LumeLite.WPF;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm;
    private readonly IReadOnlyList<string> _startupFiles;

    public MainWindow(MainViewModel vm, PluginHost? pluginHost = null, IReadOnlyList<string>? startupFiles = null)
    {
        InitializeComponent();
        _vm = vm;
        _startupFiles = startupFiles ?? [];
        DataContext = vm;

        if (pluginHost is not null)
            PluginToolbarItems.ItemsSource = pluginHost.ToolbarItems;

        foreach (var panel in _vm.PanelLayout.All)
            panel.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName is nameof(PanelStateViewModel.State)
                                   or nameof(PanelStateViewModel.Size))
                    SyncPanelSlots();
            };

        // Die Reihenfolge trägt sich selbst: PanelLayoutViewModel hängt seinen eigenen Handler
        // schon im Konstruktor an die Panels und räumt FlyoutPanel ab, sobald eines AutoHidden
        // verlässt. Dieser Handler fährt daraufhin ein — und zwar noch während der Panel-Handler
        // oben auf dieselbe State-Änderung wartet. Ein Panel, das aus dem Ausgefahrenen heraus
        // angeheftet wird, ist deshalb zurück in seiner Hülle, bevor der Slot seine Größe bekommt.
        _vm.PanelLayout.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PanelLayoutViewModel.FlyoutPanel)) SyncFlyout();
        };

        // Wire VM events
        _vm.ScrollToBottomRequested      += ScrollToBottom;
        _vm.ScrollToEntryRequested       += ScrollToEntry;
        _vm.ClearListSelectionRequested  += () => LogListView.UnselectAll();
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        await _vm.RestoreSession(reopenSources: _startupFiles.Count == 0);
        if (_startupFiles.Count > 0) await _vm.OpenCommandLineFilesAsync(_startupFiles);

        // Nach RestoreSession, nicht davor: sonst spiegelt das Fenster die Vorgaben statt der
        // wiederhergestellten Zustaende, und ein geschlossen beendetes Panel kaeme offen zurueck.
        SyncPanelSlots();

        _ = Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, WireScrollbarSync);
    }

    private void WireScrollbarSync()
    {
        var sv = GetListViewScrollViewer();
        if (sv == null) return;

        CustomScrollBar.Maximum      = sv.ScrollableHeight;
        CustomScrollBar.ViewportSize = sv.ViewportHeight;
        CustomScrollBar.SmallChange  = 1;
        CustomScrollBar.Value        = sv.VerticalOffset;

        sv.ScrollChanged += (_, _) =>
        {
            CustomScrollBar.Maximum      = sv.ScrollableHeight;
            CustomScrollBar.ViewportSize = sv.ViewportHeight;
            if (Math.Abs(CustomScrollBar.Value - sv.VerticalOffset) > 0.1)
                CustomScrollBar.Value = sv.VerticalOffset;
        };

        CustomScrollBar.ValueChanged += (_, args) =>
        {
            if (Math.Abs(sv.VerticalOffset - args.NewValue) > 0.1)
                sv.ScrollToVerticalOffset(args.NewValue);
        };
    }

    private void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e)
    {
        _vm.SaveSession();

        // CloseSource/CloseAllSources both clean up a BlgMetricReader's temp CSV as their
        // source closes, but the window closing directly — the ordinary way to end the
        // session — goes through neither.
        _vm.CleanupMetricTempFiles();
    }

    // ── Detail / Timeline height splitter ────────────────────────────────

    /// <summary>
    /// Zieht die Höhe der Timeline. Der Hauptbereich darüber ist sternförmig bemessen und
    /// nimmt die Differenz von selbst auf — es braucht deshalb keinen Tausch zwischen zwei
    /// Zeilen mehr. Ein gewöhnlicher GridSplitter käme trotzdem nicht in Frage: zwischen Thumb
    /// und Timeline liegt die Zeile der Metrik-Legende, und ein GridSplitter fasst nur die
    /// Zeilen unmittelbar über und unter seiner eigenen an.
    /// <para>
    /// Die Zeile wird über ihren Namen geholt und nicht über <c>RowDefinitions[8]</c>. Genau
    /// dieser Index war der Fehler: als das Detail-Panel in die Spalte des Log-Grids wanderte
    /// und zwei Zeilen entfielen, warf jeder Zug am Splitter eine Ausnahme und riss die
    /// Anwendung mit.
    /// </para>
    /// </summary>
    private void TimelineHeightThumb_DragDelta(object sender, System.Windows.Controls.Primitives.DragDeltaEventArgs e)
    {
        double newTimeline = TimelineRow.ActualHeight - e.VerticalChange;
        if (newTimeline < TimelineRow.MinHeight) return;

        TimelineRow.Height = new GridLength(newTimeline);
    }

    // ── Panel-Slots ──────────────────────────────────────────────────────

    /// <summary>
    /// Spiegelt den Zustand der vier Panels auf Zeilen-, Spalten- und Splittermaße.
    /// <para>
    /// Maß und Mindestmaß müssen beide weichen: ein stehengebliebenes MinWidth/MinHeight hält
    /// den Slot offen, egal was das Maß sagt. Genau daran scheiterte das frühere Aus- und
    /// Einblenden, das nur die Visibility des Steuerelements setzte und den Leerraum stehen
    /// ließ.
    /// </para>
    /// </summary>
    private void SyncPanelSlots()
    {
        var l = _vm.PanelLayout;

        ApplyColumn(l.Sources,  SourcesColumn,  SourcesSplitter,  minWhenDocked: 140);
        ApplyColumn(l.Analysis, AnalysisColumn, AnalysisSplitter, minWhenDocked: 200);
        ApplyRow   (l.Detail,   DetailRow,      DetailSplitter,   minWhenDocked: 60);
        ApplyRow   (l.Timeline, TimelineRow,    TimelineHeightThumb, minWhenDocked: 90);

        // Der Reiter gehört nur dem eingeklappten Zustand: angedockt steht das Panel selbst da,
        // geschlossen führt der Weg zurück ausschließlich über View → Panels.
        SourcesTab.Visibility  = TabVisibility(l.Sources);
        AnalysisTab.Visibility = TabVisibility(l.Analysis);
        DetailTab.Visibility   = TabVisibility(l.Detail);
        TimelineTab.Visibility = TabVisibility(l.Timeline);
    }

    private static Visibility TabVisibility(PanelStateViewModel panel)
        => panel.State == PanelState.AutoHidden ? Visibility.Visible : Visibility.Collapsed;

    private static void ApplyColumn(PanelStateViewModel panel, ColumnDefinition slot,
                                    UIElement splitter, double minWhenDocked)
    {
        var (length, min) = PanelLayoutViewModel.SlotSize(panel.State, panel.Size, minWhenDocked);
        slot.Width    = length;
        slot.MinWidth = min;
        splitter.Visibility = panel.State == PanelState.Docked
            ? Visibility.Visible : Visibility.Collapsed;
    }

    private static void ApplyRow(PanelStateViewModel panel, RowDefinition slot,
                                 UIElement splitter, double minWhenDocked)
    {
        var (length, min) = PanelLayoutViewModel.SlotSize(panel.State, panel.Size, minWhenDocked);
        slot.Height    = length;
        slot.MinHeight = min;
        splitter.Visibility = panel.State == PanelState.Docked
            ? Visibility.Visible : Visibility.Collapsed;
    }

    // Der Splitter wird über sein Element ausgeblendet, nicht über seinen Slot: die
    // Splitterspalten und -zeilen sind Auto bemessen (der Splitter trägt seine Größe selbst,
    // 4px) und schrumpfen dadurch von selbst auf null, sobald er auf Collapsed steht.

    // Die gezogene Größe wandert beim Loslassen des Splitters zurück in den Zustand. Das setzt
    // Size, was über den PropertyChanged-Handler im Konstruktor erneut SyncPanelSlots auslöst —
    // das schreibt denselben Wert zurück und steht dann still. Harmlos, aber beim Lesen sonst
    // nicht offensichtlich.
    // Bei Escape bricht GridSplitter den Zug ab und setzt Width/Height zurück, aber
    // ActualWidth/ActualHeight trägt bis zum nächsten Layoutdurchlauf noch das gezogene Maß.
    // Ohne die Prüfung schriebe der Handler dieses Maß trotzdem nach Size, und SyncPanelSlots
    // reichte es weiter in den Slot — der Abbruch wäre wirkungslos gewesen.

    private void SourcesSplitter_DragCompleted(object sender, DragCompletedEventArgs e)
    {
        if (e.Canceled) return;
        _vm.PanelLayout.Sources.Size = SourcesColumn.ActualWidth;
    }

    private void AnalysisSplitter_DragCompleted(object sender, DragCompletedEventArgs e)
    {
        if (e.Canceled) return;
        _vm.PanelLayout.Analysis.Size = AnalysisColumn.ActualWidth;
    }

    private void DetailSplitter_DragCompleted(object sender, DragCompletedEventArgs e)
    {
        if (e.Canceled) return;
        _vm.PanelLayout.Detail.Size = DetailRow.ActualHeight;
    }

    private void TimelineHeightThumb_DragCompleted(object sender, DragCompletedEventArgs e)
    {
        if (e.Canceled) return;
        _vm.PanelLayout.Timeline.Size = TimelineRow.ActualHeight;
    }

    // ── Ausfahren eingeklappter Panels ───────────────────────────────────

    private void SourcesTab_Click(object sender, RoutedEventArgs e)
        => _vm.PanelLayout.ToggleFlyout(_vm.PanelLayout.Sources);

    private void AnalysisTab_Click(object sender, RoutedEventArgs e)
        => _vm.PanelLayout.ToggleFlyout(_vm.PanelLayout.Analysis);

    private void DetailTab_Click(object sender, RoutedEventArgs e)
        => _vm.PanelLayout.ToggleFlyout(_vm.PanelLayout.Detail);

    private void TimelineTab_Click(object sender, RoutedEventArgs e)
        => _vm.PanelLayout.ToggleFlyout(_vm.PanelLayout.Timeline);

    /// <summary>Welches Panel gerade in einer Overlay-Ebene hängt; null, wenn keines.</summary>
    private PanelId? _flownOut;

    /// <summary>Hülle im Grid und Overlay-Ebene, in die dieses Panel ausfährt.</summary>
    private (ContentControl Dock, Grid Layer, ContentControl Host) SlotsFor(PanelId id) => id switch
    {
        PanelId.Sources  => (SourcesHost,  WindowFlyoutLayer, WindowFlyoutHost),
        PanelId.Analysis => (AnalysisHost, WindowFlyoutLayer, WindowFlyoutHost),
        PanelId.Detail   => (DetailHost,   DetailFlyoutLayer, DetailFlyoutHost),
        PanelId.Timeline => (TimelineHost, WindowFlyoutLayer, WindowFlyoutHost),
        // Ein künftiges fünftes PanelId landete hier sonst stillschweigend beim Timeline-Host,
        // statt dass fehlende Slot-Zuordnung auffällt.
        _ => throw new ArgumentOutOfRangeException(nameof(id), id, "Kein Slot für dieses Panel."),
    };

    /// <summary>
    /// Hängt das ausgefahrene Panel in die Overlay-Ebene und wieder zurück.
    /// <para>
    /// Bewusst eine Ebene im selben Fenster statt eines Popups: die Panels beziehen ihren
    /// DataContext über die Elternkette vom Fenster, und die bleibt beim Umhängen innerhalb
    /// desselben Fensters intakt.
    /// </para>
    /// </summary>
    private void SyncFlyout()
    {
        // Immer zuerst zurückräumen: so gibt es genau einen Weg in den Ruhezustand, statt einer
        // Fallunterscheidung je Übergang.
        ReturnFlyoutToDock();

        var panel = _vm.PanelLayout.FlyoutPanel;
        if (panel == null) return;

        var (dock, layer, host) = SlotsFor(panel.Id);

        Move(dock, host);
        ApplyFlyoutGeometry(panel, host);
        layer.Visibility = Visibility.Visible;
        _flownOut = panel.Id;
    }

    private void ReturnFlyoutToDock()
    {
        if (_flownOut is not { } id) return;

        var (dock, layer, host) = SlotsFor(id);

        Move(host, dock);
        layer.Visibility = Visibility.Collapsed;
        _flownOut = null;
    }

    /// <summary>
    /// Erst lösen, dann anhängen. Anders als bei <c>Panel.Children</c>, wo ein zweites Elternteil
    /// sofort wirft, stiehlt <see cref="ContentControl"/> den Inhalt stillschweigend und lässt
    /// beim alten Halter eine <c>Content</c>-Referenz auf ein Element stehen, das längst woanders
    /// hängt — ein Zustand, aus dem <see cref="ReturnFlyoutToDock"/> das Falsche zurückräumte.
    /// </summary>
    private static void Move(ContentControl from, ContentControl to)
    {
        var content = from.Content;
        from.Content = null;
        to.Content   = content;
    }

    /// <summary>
    /// Richtet das ausgefahrene Panel an seiner Kante aus und gibt ihm die gemerkte Größe des
    /// Slots. Bei Sources und Analysis trifft das nur auf die Breite zu: die Höhe folgt
    /// <c>VerticalAlignment.Stretch</c> über <c>WindowFlyoutLayer</c>, die mehrere Zeilen
    /// überspannt — das ausgefahrene Panel wird dadurch höher als der angedockte Zustand und
    /// legt sich auch über Metrik-Legende und Timeline. Ob das so bleiben soll, entscheidet der
    /// noch ausstehende Sichtdurchgang; bewusst unverändert gelassen.
    /// Alle drei Zweige setzen beide Ausrichtungen, weil sich Sources, Analysis und Timeline
    /// dieselbe Hülle teilen und sonst die Einstellung des Vorgängers erbten.
    /// </summary>
    private static void ApplyFlyoutGeometry(PanelStateViewModel panel, ContentControl host)
    {
        host.Width  = double.NaN;
        host.Height = double.NaN;

        switch (panel.Id)
        {
            case PanelId.Sources:
                host.HorizontalAlignment = HorizontalAlignment.Left;
                host.VerticalAlignment   = VerticalAlignment.Stretch;
                host.Width  = panel.Size;
                break;
            case PanelId.Analysis:
                host.HorizontalAlignment = HorizontalAlignment.Right;
                host.VerticalAlignment   = VerticalAlignment.Stretch;
                host.Width  = panel.Size;
                break;
            default:                                  // Detail und Timeline liegen unten
                host.HorizontalAlignment = HorizontalAlignment.Stretch;
                host.VerticalAlignment   = VerticalAlignment.Bottom;
                host.Height = panel.Size;
                break;
        }
    }

    private void FlyoutLayer_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        // Ein Klick im ausgefahrenen Panel selbst darf es nicht zuklappen.
        if (e.OriginalSource is DependencyObject d && IsWithinFlyout(d)) return;

        _vm.PanelLayout.CloseFlyout();
    }

    /// <summary>
    /// Steigt vom Klickziel zur Overlay-Hülle auf. Der rein visuelle Weg reicht nicht: eine
    /// aufgeklappte ComboBox-Liste lebt in einem eigenen PopupRoot mit eigenem Fenster-Handle,
    /// <c>VisualTreeHelper.GetParent</c> liefert dort <c>null</c> und der Aufstieg bräche
    /// mitten im Panel ab, obwohl die Liste inhaltlich dazugehört — <c>PreviewMouseDown</c>
    /// tunnelt durch diesen Teilbaum, bevor der Listeneintrag selbst reagiert. Der logische
    /// Baum überspringt die Popup-Grenze dagegen: ein ComboBoxItem hängt darin weiter unter
    /// seiner ComboBox im Panel, deshalb der Rückgriff auf <see cref="LogicalTreeHelper"/>
    /// dort, wo der visuelle Aufstieg ins Leere läuft.
    /// </summary>
    private bool IsWithinFlyout(DependencyObject source)
    {
        for (var node = source; node != null; )
        {
            if (ReferenceEquals(node, WindowFlyoutHost) || ReferenceEquals(node, DetailFlyoutHost))
                return true;

            node = (node is Visual ? VisualTreeHelper.GetParent(node) : null)
                   ?? LogicalTreeHelper.GetParent(node);
        }
        return false;
    }

    /// <summary>
    /// Escape fährt zuerst ein ausgefahrenes Panel ein; erst der nächste Druck löscht den
    /// Quellenfokus. Andernfalls verlöre man beim Zuklappen unbemerkt den Fokus — ein
    /// Nebeneffekt, den niemand mit dieser Taste verbindet. Das <c>Handled</c> hält die
    /// KeyBinding auf ClearFocusCommand zurück, die erst nach dem Ereignis ausgewertet wird.
    /// </summary>
    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        // Ctrl+F opens and focuses the find bar. It deliberately does not use the toggle
        // command: pressing the advertised shortcut while the bar is open must not close it.
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            _vm.IsSearchBarVisible = true;
            FocusSearchBox();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.L && Keyboard.Modifiers == ModifierKeys.Control)
        {
            FilterBox.Focus();
            FilterBox.SelectAll();
            e.Handled = true;
            return;
        }

        if (Keyboard.FocusedElement is TextBoxBase)
        {
            // Let text boxes own their editing and clipboard shortcuts.
            if (e.Key != Key.Escape || _vm.PanelLayout.FlyoutPanel == null) return;
        }
        else
        {
            if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control)
            {
                _vm.CopySelectedRawCommand.Execute(null);
                e.Handled = true;
                return;
            }
            if (e.Key == Key.C && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
            {
                _vm.CopySelectedMessagesCommand.Execute(null);
                e.Handled = true;
                return;
            }
            if (e.Key == Key.B && Keyboard.Modifiers == ModifierKeys.Control)
            {
                _vm.ToggleBookmarkSelectionCommand.Execute(null);
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None
                && LogListView.IsKeyboardFocusWithin && _vm.SelectedEntry is { } selected)
            {
                _vm.ShowDetailsCommand.Execute(selected);
                e.Handled = true;
                return;
            }
        }

        if (e.Key != Key.Escape || _vm.PanelLayout.FlyoutPanel == null) return;

        _vm.PanelLayout.CloseFlyout();
        e.Handled = true;
    }

    private void FocusSearchBox()
        => Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
        });

    /// <summary>
    /// The menu item is bound two-way to IsSearchBarVisible; this only moves focus once the
    /// binding has made the bar visible.
    /// </summary>
    private void MenuSearchBar_Checked(object sender, RoutedEventArgs e) => FocusSearchBox();

    // ── Menu: File ───────────────────────────────────────────────────────
    private void MenuFileLoad_Click(object sender, RoutedEventArgs e)
        => _vm.LoadFilesCommand.Execute(null);

    private void MenuFileAdd_Click(object sender, RoutedEventArgs e)
        => _vm.AddFilesCommand.Execute(null);

    private void MenuExportCsv_Click(object sender, RoutedEventArgs e)
        => _vm.ExportCommand.Execute("csv");

    private void MenuExportTxt_Click(object sender, RoutedEventArgs e)
        => _vm.ExportCommand.Execute("txt");

    private void MenuExportHtml_Click(object sender, RoutedEventArgs e)
        => _vm.ExportCommand.Execute("html");

    private void MenuFileExit_Click(object sender, RoutedEventArgs e)
        => Application.Current.Shutdown();

    // ── Menu: View ───────────────────────────────────────────────────────
    private void MenuLightTheme_Click(object sender, RoutedEventArgs e)
        => _vm.IsLightTheme = true;

    private void MenuDarkTheme_Click(object sender, RoutedEventArgs e)
        => _vm.IsLightTheme = false;

    // ── Menu: Tools ──────────────────────────────────────────────────────
    private void MenuHighlightRules_Click(object sender, RoutedEventArgs e) => _vm.ShowHighlightPanel = true;

    // ── Menu: Help ───────────────────────────────────────────────────────
    private void MenuAbout_Click(object sender, RoutedEventArgs e)
    {
        Version? version = typeof(MainWindow).Assembly.GetName().Version;
        string versionLine = version is null
            ? string.Empty
            : $"\nVersion {version.Major}.{version.Minor}.{version.Build}\n";
        MessageBox.Show(
            $"LumeLite – Your spotlight on errors.\n{versionLine}\n" +
            "Built for huge logs: memory-mapped I/O, parallel indexing and 40-byte records —\n" +
            "30M entries need ~1.2 GB of RAM.",
            "About LumeLite",
            MessageBoxButton.OK,
            MessageBoxImage.Information);
    }

    // ── Toolbar ──────────────────────────────────────────────────────────
    private void ToolbarLoad_Click(object sender, RoutedEventArgs e)
        => _vm.LoadFilesCommand.Execute(null);

    private void ToolbarAdd_Click(object sender, RoutedEventArgs e)
        => _vm.AddFilesCommand.Execute(null);

    private void ToolbarExport_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.ContextMenu != null)
        {
            btn.ContextMenu.DataContext = _vm;
            btn.ContextMenu.PlacementTarget = btn;
            btn.ContextMenu.IsOpen = true;
        }
    }

    private void ToolbarSeverity_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.ContextMenu != null)
        {
            // The menu lives in its own popup tree; give it the VM explicitly so the
            // preset commands and level checkboxes bind reliably.
            btn.ContextMenu.DataContext = _vm;
            btn.ContextMenu.PlacementTarget = btn;
            btn.ContextMenu.IsOpen = true;
        }
    }

    private void ToolbarToggleTheme_Click(object sender, RoutedEventArgs e)
        => _vm.ToggleThemeCommand.Execute(null);

    private void ClearFilter_Click(object sender, RoutedEventArgs e)
        => FilterBox.Clear();

    private void ToolbarSearch_Click(object sender, RoutedEventArgs e)
    {
        _vm.ToggleSearchBarCommand.Execute(null);
        if (_vm.IsSearchBarVisible) FocusSearchBox();
    }

    // ── Search bar controls ──────────────────────────────────────────────
    private void PrevMatch_Click(object sender, RoutedEventArgs e)
        => _vm.SearchPreviousCommand.Execute(null);

    private void NextMatch_Click(object sender, RoutedEventArgs e)
        => _vm.SearchNextCommand.Execute(null);

    private void CloseSearch_Click(object sender, RoutedEventArgs e)
        => _vm.IsSearchBarVisible = false;

    // ── Start screen and drop target ─────────────────────────────────────
    private void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop)
            ? DragDropEffects.Copy
            : DragDropEffects.None;
        e.Handled = true;
    }

    private async void Window_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] paths) return;

        var files = paths.Where(File.Exists).ToArray();
        if (files.Length == 0) return;

        await _vm.OpenCommandLineFilesAsync(files);
    }

    private async void EmptyStateSamples_Click(object sender, RoutedEventArgs e)
    {
        string dir = Path.Combine(AppContext.BaseDirectory, "samples");
        if (!Directory.Exists(dir))
        {
            MessageBox.Show(
                "The sample logs are generated during the WPF build. Rebuild the solution and try again.",
                "Sample logs", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var files = Directory.EnumerateFiles(dir, "sample-*.*")
                             .Where(f => Path.GetExtension(f) is ".log" or ".json")
                             .OrderBy(f => f)
                             .ToArray();

        if (files.Length == 0)
        {
            MessageBox.Show(
                "No sample logs were found next to the executable. Rebuild the WPF project to generate them.",
                "Sample logs", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        await _vm.OpenCommandLineFilesAsync(files);
    }

    // ── Scroll helpers ───────────────────────────────────────────────────
    private void ScrollToBottom()
    {
        if (LogListView.Items.Count == 0) return;
        LogListView.ScrollIntoView(LogListView.Items[^1]);
    }

    /// <summary>
    /// A right-click acts on the row under the cursor, not on whatever happened to be
    /// selected before. ListView does not select on right-click by itself.
    /// </summary>
    private void LogListView_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        var item = ItemsControl.ContainerFromElement(
            LogListView, e.OriginalSource as DependencyObject) as ListViewItem;
        if (item is not null) item.IsSelected = true;
    }

    /// <summary>The menu lives in its own popup tree; give it the VM explicitly.</summary>
    private void LogListMenu_Opening(object sender, ContextMenuEventArgs e)
    {
        if (sender is ListView { ContextMenu: { } menu } list)
            menu.DataContext = list.DataContext;
    }

    private void LogListView_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        foreach (var entry in e.RemovedItems.OfType<LogEntry>())
            _vm.RemoveSelectedEntry(entry);
        foreach (var entry in e.AddedItems.OfType<LogEntry>())
            _vm.AddSelectedEntry(entry);
    }

    private void LogListView_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (_vm.SelectedEntry is { } entry)
            _vm.ShowDetailsCommand.Execute(entry);
    }

    private void ScrollToEntry(LogEntry entry)
    {
        LogListView.ScrollIntoView(entry);
        LogListView.SelectedItem = entry;
    }

    private ScrollViewer? GetListViewScrollViewer()
    {
        if (VisualTreeHelper.GetChildrenCount(LogListView) == 0) return null;
        var border = VisualTreeHelper.GetChild(LogListView, 0);
        return border is Decorator d ? d.Child as ScrollViewer : null;
    }
}
