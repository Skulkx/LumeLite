using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Data;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using LumeLite.Core.Interfaces;
using LumeLite.Core.Metrics;
using LumeLite.Core.Models;
using LumeLite.Core.Services;
using LumeLite.Core.Storage;
using LumeLite.WPF.Controls;
using LumeLite.WPF.Services;

namespace LumeLite.WPF.ViewModels;

public partial class MainViewModel : ObservableObject, Controls.ITimelineHost
{
    private readonly LogService       _logService;
    private readonly SessionService   _sessionService;
    private readonly SearchService    _searchService;
    private readonly HighlightService _highlightService;
    private readonly ExportService    _exportService;
    private readonly BookmarkService  _bookmarkService;
    private readonly MetricStore                  _metricStore;
    private readonly IReadOnlyList<IMetricReader> _metricReaders;
    private readonly IParserRegistry              _parserRegistry;

    /// <summary>Filtering waits this long after the last keystroke before it starts.</summary>
    private const int FilterDebounceMs = 150;

    /// <summary>
    /// Die Analyse wartet länger als der Filter: sie läuft über den ganzen Store, und beim Laden
    /// mehrerer Dateien folgt ohnehin gleich der nächste Auslöser.
    /// </summary>
    private const int AnalysisDebounceMs = 400;

    private readonly DispatcherTimer _filterTimer;
    private CancellationTokenSource? _filterCts;
    private CancellationTokenSource? _searchCts;

    private readonly DispatcherTimer _analysisTimer;
    private CancellationTokenSource? _analysisCts;

    private FilterResult _lastResult = FilterResult.Empty;

    // ── Right-panel tabs ──────────────────────────────────────────────────
    [ObservableProperty] private bool _showStatisticsPanel;
    [ObservableProperty] private bool _showHighlightPanel;
    [ObservableProperty] private bool _showAnalysisPanel = true;

    // ── Theme ─────────────────────────────────────────────────────────────
    [ObservableProperty] private bool _isLightTheme;
    partial void OnIsLightThemeChanged(bool value) => ThemeService.Apply(value);

    [RelayCommand]
    private void ToggleTheme() => IsLightTheme = !IsLightTheme;

    // ── Global live mode ──────────────────────────────────────────────────
    // This flag is both set by the user and derived from the sources, which without a
    // rule would feed itself: setting it toggles every source, and toggling a source
    // recomputes it. The guard breaks that loop — same approach as
    // _isApplyingHighlightRuleEdit further down.
    private bool _isApplyingGlobalLiveMode;

    [ObservableProperty] private bool _isGlobalLiveMode;

    partial void OnIsGlobalLiveModeChanged(bool value)
    {
        if (_isApplyingGlobalLiveMode) return;

        _isApplyingGlobalLiveMode = true;
        try
        {
            foreach (var vm in Sources)
            {
                vm.IsLiveMode = value;
                _logService.ToggleLiveMode(vm.FilePath, value);
            }
        }
        finally { _isApplyingGlobalLiveMode = false; }
    }

    /// <summary>
    /// ON only while every open source is live, so the switch never claims a state that
    /// is not true. Writes the property inside the guard, which updates the UI without
    /// re-running the apply-to-all path above.
    /// </summary>
    private void RecomputeGlobalLiveMode()
    {
        if (_isApplyingGlobalLiveMode) return;

        bool allLive = Sources.Count > 0 && Sources.All(s => s.IsLiveMode);
        if (allLive == IsGlobalLiveMode) return;

        _isApplyingGlobalLiveMode = true;
        try { IsGlobalLiveMode = allLive; }
        finally { _isApplyingGlobalLiveMode = false; }
    }

    // ── Source focus ──────────────────────────────────────────────────────
    // Focus is not visibility: no row is removed, the others are only drawn back. That is
    // why it never touches VisibleSliceMask.

    [ObservableProperty] private FileSourceViewModel? _focusedSource;

    public string? FocusedSourcePath => FocusedSource?.FilePath;
    public bool    HasFocusedSource  => FocusedSource is not null;

    partial void OnFocusedSourceChanged(FileSourceViewModel? oldValue, FileSourceViewModel? newValue)
    {
        if (oldValue is not null) oldValue.IsFocused = false;
        if (newValue is not null) newValue.IsFocused = true;

        OnPropertyChanged(nameof(FocusedSourcePath));
        OnPropertyChanged(nameof(HasFocusedSource));
        OnPropertyChanged(nameof(HasActiveFilters));

        // The chart needs to redraw at once; the focus buckets themselves arrive with the
        // next filter pass.
        TimelineChanged?.Invoke();
        ScheduleFilter();
    }

    /// <summary>
    /// Clicking the focused card again clears the focus. A hidden source is refused: it
    /// would dim every other row in favour of one that shows nothing.
    /// </summary>
    [RelayCommand]
    private void FocusSource(FileSourceViewModel? vm)
    {
        if (vm is null || !vm.IsVisible) return;
        FocusedSource = ReferenceEquals(FocusedSource, vm) ? null : vm;
    }

    [RelayCommand]
    private void ClearFocus() => FocusedSource = null;

    /// <summary>
    /// Drops the focus when the source holding it is hidden. Lives here rather than inline
    /// in the PropertyChanged hook so the rule is reachable from a test — the hook itself is
    /// only ever attached from OnSourcesChanged, which needs a running WPF application.
    /// </summary>
    public void ClearFocusIfHidden(FileSourceViewModel vm)
    {
        if (!vm.IsVisible && ReferenceEquals(FocusedSource, vm)) FocusedSource = null;
    }

    // ── Status ────────────────────────────────────────────────────────────
    [ObservableProperty] private bool   _isLoading;
    [ObservableProperty] private string _statusText = "Ready - open log files to begin";
    [ObservableProperty] private double _loadProgressValue;
    [ObservableProperty] private bool   _isProgressIndeterminate;

    /// <summary>Card shown in the sources panel while a log file is still being indexed.</summary>
    [ObservableProperty] private PendingSourceViewModel? _pendingSource;

    partial void OnIsLoadingChanged(bool value) => OnPropertyChanged(nameof(IsEmptyWorkspace));

    /// <summary>
    /// Adds a transient message above the status bar. Errors stay until dismissed; successful
    /// operations disappear after five seconds. Kept separate from StatusText so a filter
    /// pass can never overwrite the load/export confirmation.
    /// </summary>
    private void Notify(string message, bool isError = false)
    {
        var notification = new NotificationViewModel(message, isError);
        Notifications.Add(notification);

        // Cap the strip, but never evict an error that the user still has to read.
        while (Notifications.Count > 5)
        {
            var oldestSuccess = Notifications.FirstOrDefault(n => !n.IsError);
            if (oldestSuccess is null) break;
            Notifications.Remove(oldestSuccess);
        }

        // A headless host has no message loop to tick the dismissal timer.
        if (isError || Application.Current is null) return;

        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            Notifications.Remove(notification);
        };
        timer.Start();
    }

    [RelayCommand]
    private void DismissNotification(NotificationViewModel? notification)
    {
        if (notification is not null) Notifications.Remove(notification);
    }

    // ── Filter ────────────────────────────────────────────────────────────
    // Ein Schalter je Loglevel. Vorher waren es vier für sieben Level; die Kopplung
    // ist am 10.08.2026 entfallen, siehe FilterSpec.LevelMaskFrom.
    [ObservableProperty] private string _filterText = string.Empty;
    [ObservableProperty] private bool   _showTrace    = true;
    [ObservableProperty] private bool   _showDebug    = true;
    [ObservableProperty] private bool   _showInfo     = true;
    [ObservableProperty] private bool   _showWarnings = true;
    [ObservableProperty] private bool   _showErrors   = true;
    [ObservableProperty] private bool   _showCritical = true;
    [ObservableProperty] private bool   _showUnknown  = true;
    [ObservableProperty] private bool   _hasTimeRangeFilter;

    /// <summary>Active timeline selections in UTC ticks; multiple ranges combine with OR.</summary>
    private readonly List<TimeRange> _activeTimeRanges = new();

    public uint SeverityMask => FilterSpec.LevelMaskFrom(
        ShowTrace, ShowDebug, ShowInfo, ShowWarnings, ShowErrors, ShowCritical, ShowUnknown);

    public string SeveritySummary
    {
        get
        {
            uint mask = SeverityMask;
            if (mask == FilterSpec.AllLevels) return "Severity: All";
            if (mask == FilterSpec.LevelMaskFrom(false, false, false, false, true, true, false))
                return "Severity: Errors+";
            if (mask == FilterSpec.LevelMaskFrom(false, false, false, true, true, true, false))
                return "Severity: Warnings+";
            if (mask == FilterSpec.LevelMaskFrom(false, false, true, true, true, true, false))
                return "Severity: Info+";
            return "Severity: Custom";
        }
    }

    public bool HasNonDefaultSeverity => SeverityMask != FilterSpec.AllLevels;

    public bool HasActiveFilters =>
        !string.IsNullOrEmpty(FilterText) || HasNonDefaultSeverity ||
        HasTimeRangeFilter || HasFocusedSource;

    public string TimeRangeSummary
    {
        get
        {
            if (_activeTimeRanges.Count == 0) return string.Empty;
            if (_activeTimeRanges.Count == 1)
            {
                var r = _activeTimeRanges[0];
                return $"time: {ToLocal(r.StartUtcTicks):HH:mm:ss}–{ToLocal(r.EndUtcTicks):HH:mm:ss}";
            }
            return $"time: {_activeTimeRanges.Count} ranges";
        }
    }

    // Counts come from the slices' running tallies, not from a second store scan.
    private int[] _levelCounts = new int[LogFileSlice.LevelCount];
    public int CriticalLevelCount => _levelCounts[(int)LogLevel.Critical];
    public int ErrorLevelCount    => _levelCounts[(int)LogLevel.Error];
    public int WarningLevelCount  => _levelCounts[(int)LogLevel.Warning];
    public int InfoLevelCount     => _levelCounts[(int)LogLevel.Info];
    public int DebugLevelCount    => _levelCounts[(int)LogLevel.Debug];
    public int TraceLevelCount    => _levelCounts[(int)LogLevel.Trace];
    public int UnknownLevelCount  => _levelCounts[(int)LogLevel.Unknown];

    partial void OnFilterTextChanged(string value)
    {
        OnPropertyChanged(nameof(HasActiveFilters));
        ScheduleFilter();
    }

    partial void OnShowTraceChanged(bool value)    => OnSeverityChanged();
    partial void OnShowDebugChanged(bool value)    => OnSeverityChanged();
    partial void OnShowInfoChanged(bool value)     => OnSeverityChanged();
    partial void OnShowWarningsChanged(bool value) => OnSeverityChanged();
    partial void OnShowErrorsChanged(bool value)   => OnSeverityChanged();
    partial void OnShowCriticalChanged(bool value) => OnSeverityChanged();
    partial void OnShowUnknownChanged(bool value)  => OnSeverityChanged();

    partial void OnHasTimeRangeFilterChanged(bool value)
    {
        OnPropertyChanged(nameof(TimeRangeSummary));
        OnPropertyChanged(nameof(HasActiveFilters));
    }

    private void OnSeverityChanged()
    {
        OnPropertyChanged(nameof(SeverityMask));
        OnPropertyChanged(nameof(SeveritySummary));
        OnPropertyChanged(nameof(HasNonDefaultSeverity));
        OnPropertyChanged(nameof(HasActiveFilters));
        ScheduleFilter();
    }

    // ── Search ────────────────────────────────────────────────────────────
    [ObservableProperty] private string _searchText   = string.Empty;
    [ObservableProperty] private bool   _searchIsRegex;
    [ObservableProperty] private string _searchStatus = string.Empty;
    [ObservableProperty] private bool   _isSearchBarVisible;

    partial void OnSearchTextChanged(string value)  => _ = RunSearchAsync();
    partial void OnSearchIsRegexChanged(bool value) => _ = RunSearchAsync();

    /// <summary>
    /// One place owns the close semantics: whether the bar is closed from the menu, the
    /// toolbar or Escape, the query and its matches are cleared. The prior handler only did
    /// this on the command path, so an unchecked menu item left stale search state behind.
    /// </summary>
    partial void OnIsSearchBarVisibleChanged(bool value)
    {
        if (value) return;
        SearchText = string.Empty;
        _searchService.Clear();
    }

    // ── Selection ─────────────────────────────────────────────────────────
    [ObservableProperty] private LogEntry? _selectedEntry;
    [ObservableProperty] private bool _autoScroll = true;
    [ObservableProperty] private int  _selectedSegmentIndex = -1;
    [ObservableProperty] private string _neighborStatus = "Select a row to inspect its neighbors.";

    private readonly List<LogEntry> _selectedEntries = new();
    public IReadOnlyList<LogEntry> SelectedEntries => _selectedEntries;
    public int SelectedEntryCount => _selectedEntries.Count;
    public bool HasSelectedEntries => _selectedEntries.Count > 0;
    public bool IsSelectedEntryBookmarked =>
        SelectedEntry is { } entry && _bookmarkService.IsBookmarked(entry.Id);

    public string ExportButtonContent =>
        HasSelectedEntries ? "💾 Export selected ▾" : "💾 Export ▾";
    public string ExportTxtMenuHeader =>
        HasSelectedEntries ? "📄  Export selected as TXT" : "📄  Export as TXT";
    public string ExportCsvMenuHeader =>
        HasSelectedEntries ? "📊  Export selected as CSV" : "📊  Export as CSV";
    public string ExportHtmlMenuHeader =>
        HasSelectedEntries ? "🌐  Export selected as HTML" : "🌐  Export as HTML";

    /// <summary>Rows within ±30 s of the selected entry, across every source. Materialised
    /// lazily and capped, because a busy second can hold thousands of rows.</summary>
    public ObservableCollection<LogEntry> NeighborEntries { get; } = new();

    partial void OnSelectedEntryChanged(LogEntry? value)
    {
        SelectedSegmentIndex = SegmentIndexAt(value?.Timestamp);
        RefreshNeighbors();
        OnPropertyChanged(nameof(IsSelectedEntryBookmarked));

        // The timeline draws a marker at the selected row, and the selection changes far
        // more often than the filter does — waiting for the debounced pass would leave the
        // marker a step behind the list.
        TimelineChanged?.Invoke();
    }

    public void AddSelectedEntry(LogEntry entry)
    {
        if (_selectedEntries.Contains(entry)) return;
        _selectedEntries.Add(entry);
        RaiseSelectionChanged();
    }

    public void RemoveSelectedEntry(LogEntry entry)
    {
        if (_selectedEntries.Remove(entry)) RaiseSelectionChanged();
    }

    public void SetSelectedEntries(IEnumerable<LogEntry> entries)
    {
        _selectedEntries.Clear();
        _selectedEntries.AddRange(entries);
        RaiseSelectionChanged();
    }

    public void ClearSelectedEntries()
    {
        if (_selectedEntries.Count == 0) return;
        _selectedEntries.Clear();
        RaiseSelectionChanged();
    }

    private void RaiseSelectionChanged()
    {
        OnPropertyChanged(nameof(SelectedEntries));
        OnPropertyChanged(nameof(SelectedEntryCount));
        OnPropertyChanged(nameof(HasSelectedEntries));
        OnPropertyChanged(nameof(ExportButtonContent));
        OnPropertyChanged(nameof(ExportTxtMenuHeader));
        OnPropertyChanged(nameof(ExportCsvMenuHeader));
        OnPropertyChanged(nameof(ExportHtmlMenuHeader));
    }

    private void RefreshNeighbors()
    {
        NeighborEntries.Clear();

        if (SelectedEntry is null)
        {
            NeighborStatus = "Select a row to inspect its neighbors.";
            return;
        }

        if (SelectedEntry.Timestamp is not { } local)
        {
            NeighborStatus = "This entry has no timestamp.";
            return;
        }

        const int limit = 200;
        long center = ToUtcTicks(local);
        long from   = center - TimeSpan.FromSeconds(30).Ticks;
        long to     = center + TimeSpan.FromSeconds(30).Ticks;

        var store = _logService.Store;
        int start = store.LowerBound(from);
        int end   = store.UpperBound(to);

        for (int i = start; i < end && NeighborEntries.Count < limit; i++)
            NeighborEntries.Add(store.MaterializeAt(i));

        NeighborStatus = end - start > NeighborEntries.Count
            ? $"{NeighborEntries.Count:N0} of {end - start:N0} entries within ±30 s"
            : $"{NeighborEntries.Count:N0} entries within ±30 s";
    }

    private int SegmentIndexAt(DateTime? timestamp)
    {
        if (timestamp is not { } t || TimelineSegments.Count == 0) return -1;

        for (int i = 0; i < TimelineSegments.Count; i++)
        {
            var s = TimelineSegments[i];
            if (t >= s.StartTime && t <= s.EndTime) return i;
        }
        return -1;
    }

    long? Controls.ITimelineHost.SelectedEntryUtcTicks
        => SelectedEntry?.Timestamp is { } t ? ToUtcTicks(t) : null;

    // ── Counts ────────────────────────────────────────────────────────────
    [ObservableProperty] private int _totalEntryCount;
    [ObservableProperty] private int _filteredEntryCount;

    // ── Scrollbar density (computed by the filter pass) ───────────────────
    [ObservableProperty] private int[] _densityError   = [];
    [ObservableProperty] private int[] _densityWarning = [];

    // ── Timeline view window (ITimelineHost) ──────────────────────────────
    // Zoom is deliberately not a filter: it changes which slice of time the timeline
    // draws, never which entries are selected. The two travel together in one FilterSpec
    // but never influence each other.

    /// <summary>Narrowest window the user can zoom to — the finest grid step is one second.</summary>
    private const long MinViewSpanTicks = TimeSpan.TicksPerSecond;

    private long _viewStart;
    private long _viewEnd;

    /// <summary>Refreshed by <see cref="CacheDataBounds"/> — see there for when that runs.</summary>
    private long _dataStart;
    private long _dataEnd;

    /// <summary>False means "follow the data" — the window tracks the full span as files load.</summary>
    private bool HasExplicitView => _viewEnd > _viewStart;

    public long DataStartUtcTicks => _dataStart;
    public long DataEndUtcTicks   => _dataEnd;

    public long ViewStartUtcTicks => HasExplicitView ? _viewStart : _dataStart;
    public long ViewEndUtcTicks   => HasExplicitView ? _viewEnd   : _dataEnd;

    [ObservableProperty] private int[] _overviewCount = [];
    [ObservableProperty] private int[] _overviewError = [];
    [ObservableProperty] private int[] _overviewOutsideCount = [];
    [ObservableProperty] private int[] _overviewOutsideError = [];

    /// <summary>Pinned bucket width in ticks; 0 = chosen automatically by <see cref="TimeGrid"/>.</summary>
    [ObservableProperty] private long _bucketWidthTicks;

    partial void OnBucketWidthTicksChanged(long value)
    {
        TimelineChanged?.Invoke();
        ScheduleFilter();
    }

    public event Action? TimelineChanged;

    public void SetViewWindow(long startUtcTicks, long endUtcTicks)
    {
        if (_dataEnd <= _dataStart) return;                       // nothing timestamped yet

        long span = Math.Max(MinViewSpanTicks, endUtcTicks - startUtcTicks);
        span      = Math.Min(span, _dataEnd - _dataStart);        // never wider than the data

        long start = Math.Clamp(startUtcTicks, _dataStart, _dataEnd - span);

        _viewStart = start;
        _viewEnd   = start + span;

        TimelineChanged?.Invoke();
        ScheduleFilter();
    }

    public void FitView()
    {
        if (!HasExplicitView) return;
        _viewStart = 0;
        _viewEnd   = 0;
        TimelineChanged?.Invoke();
        ScheduleFilter();
    }

    public void SelectTimeRange(long startUtcTicks, long endUtcTicks, bool additive)
    {
        if (!additive) _activeTimeRanges.Clear();
        _activeTimeRanges.Add(new TimeRange(Math.Min(startUtcTicks, endUtcTicks),
                                            Math.Max(startUtcTicks, endUtcTicks)));
        UpdateBlockStarts();
        HasTimeRangeFilter = true;
        OnPropertyChanged(nameof(TimeRangeSummary));

        // Fired before the debounce so the overlay lands under the cursor immediately.
        TimelineChanged?.Invoke();
        ScheduleFilter();

        StatusText = _activeTimeRanges.Count == 1
            ? $"Timeline filter: {ToLocal(startUtcTicks):HH:mm:ss} – {ToLocal(endUtcTicks):HH:mm:ss}"
            : $"Timeline filter: {_activeTimeRanges.Count} range(s) active";
    }

    public void ClearTimeRanges() => ClearTimeRange();

    public IReadOnlyList<TimeRange> ActiveTimeRanges => _activeTimeRanges;

    private static DateTime ToLocal(long utcTicks)
        => new DateTime(utcTicks, DateTimeKind.Utc).ToLocalTime();

    // ── Collections ───────────────────────────────────────────────────────
    public ObservableCollection<FileSourceViewModel> Sources          { get; } = new();
    public ObservableCollection<RecentFileItem>      RecentFiles      { get; } = new();
    public ObservableCollection<TimelineSegment>     TimelineSegments { get; } = new();

    /// <summary>True while at least one log is open; the analysis panel distinguishes
    /// "no data" from "no findings" with it.</summary>
    public bool HasLogSources => Sources.Count > 0;

    /// <summary>True while neither a log nor a performance log is open; drives the start screen.
    /// A running load already has progress to show, so the start screen yields to it.</summary>
    public bool IsEmptyWorkspace => !IsLoading && Sources.Count == 0 && MetricSources.Count == 0;

    // C# gives no return-type covariance for interface properties, so the concrete
    // ObservableCollection cannot satisfy IReadOnlyList directly.
    IReadOnlyList<TimelineSegment> Controls.ITimelineHost.TimelineSegments => TimelineSegments;

    public ObservableCollection<Bookmark>            Bookmarks        { get; } = new();
    public ObservableCollection<HighlightRule>       HighlightRules   { get; } = new();

    /// <summary>Zustand der vier andockbaren Panels; das Fenster spiegelt ihn auf seine Slots.</summary>
    public PanelLayoutViewModel PanelLayout { get; } = new();
    public ObservableCollection<AnalysisResult>      AnalysisResults  { get; } = new();
    public ObservableCollection<AnalysisGroupViewModel> AnalysisGroups { get; } = new();
    public ObservableCollection<NotificationViewModel> Notifications  { get; } = new();
    private readonly List<AnalysisFindingViewModel> _analysisFindings = new();

    [ObservableProperty] private AnalysisSeverityFilter _analysisSeverityFilter = AnalysisSeverityFilter.All;
    public bool IsAnalysisSeverityAll => AnalysisSeverityFilter == AnalysisSeverityFilter.All;
    public bool IsAnalysisSeverityCritical => AnalysisSeverityFilter == AnalysisSeverityFilter.Critical;
    public bool IsAnalysisSeverityWarning => AnalysisSeverityFilter == AnalysisSeverityFilter.Warning;
    public bool HasAnalysisResults => AnalysisResults.Count > 0;
    public bool HasVisibleAnalysisFindings => AnalysisGroups.Count > 0;

    partial void OnAnalysisSeverityFilterChanged(AnalysisSeverityFilter value)
    {
        OnPropertyChanged(nameof(IsAnalysisSeverityAll));
        OnPropertyChanged(nameof(IsAnalysisSeverityCritical));
        OnPropertyChanged(nameof(IsAnalysisSeverityWarning));
        RebuildAnalysisGroups();
    }

    [RelayCommand]
    private void SetAnalysisSeverityFilter(string? filter)
    {
        AnalysisSeverityFilter = filter switch
        {
            "critical" => AnalysisSeverityFilter.Critical,
            "warning" => AnalysisSeverityFilter.Warning,
            _ => AnalysisSeverityFilter.All,
        };
    }

    /// <summary>True while the background analysis pass is running; the panel distinguishes
    /// "still working" from a completed run with zero findings.</summary>
    [ObservableProperty] private bool _isAnalyzing;

    public StatisticsViewModel Statistics { get; } = new();

    /// <summary>What the ListView binds to — virtualised over the store.</summary>
    public VirtualizedEntryList FilteredEntries { get; }

    // ── Events ────────────────────────────────────────────────────────────
    public event Action?           ScrollToBottomRequested;
    public event Action<LogEntry>? ScrollToEntryRequested;
    public event Action?           ClearListSelectionRequested;

    public MainViewModel(
        LogService logService,
        SessionService sessionService,
        SearchService searchService,
        HighlightService highlightService,
        ExportService exportService,
        BookmarkService bookmarkService,
        MetricStore metricStore,
        IEnumerable<IMetricReader> metricReaders,
        IParserRegistry parserRegistry)
    {
        _logService       = logService;
        _sessionService   = sessionService;
        _searchService    = searchService;
        _highlightService = highlightService;
        _exportService    = exportService;
        _bookmarkService  = bookmarkService;
        _metricStore   = metricStore;
        _metricReaders = metricReaders.ToList();
        _parserRegistry = parserRegistry;

        // The log side re-caches on every filter pass (ApplyFilterResult), but the metric
        // store changes independently of any filter run — a recording or a closed source has
        // to refresh the cached span itself, before the chart is told to redraw with it.
        _metricStore.Changed += () =>
        {
            CacheDataBounds();
            RebuildMetricLegend();
            RebuildMetricSources();
            TimelineChanged?.Invoke();
        };

        FilteredEntries = new VirtualizedEntryList(_logService.Store);

        // Both collections are public so tests can drive them without a WPF Application.
        // The computed workspace flags follow the collection, not only the LogService event.
        Sources.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasLogSources));
            OnPropertyChanged(nameof(IsEmptyWorkspace));
        };
        MetricSources.CollectionChanged += (_, _) => OnPropertyChanged(nameof(IsEmptyWorkspace));

        _filterTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(FilterDebounceMs) };
        _filterTimer.Tick += (_, _) => { _filterTimer.Stop(); _ = RunFilterAsync(); };

        _analysisTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(AnalysisDebounceMs) };
        _analysisTimer.Tick += (_, _) => { _analysisTimer.Stop(); RunAnalysisNow(); };

        // Die Chips werden nach Quelle gruppiert, damit die Leiste beantwortet, was bisher nur
        // der Tooltip beantwortete: aus welcher Datei eine Kurve stammt.
        //
        // Gruppiert wird hier und nicht ueber einen CollectionViewSource in den XAML-Ressourcen:
        // Ressourcen haben keinen logischen Elternteil und erben deshalb keinen DataContext,
        // ein {Binding MetricSeriesList} bliebe dort leer. Die Standardansicht der Sammlung ist
        // dieselbe, an die das ItemsControl bindet — die Gruppierung greift also ohne dass die
        // Bindung im XAML sich aendert.
        CollectionViewSource.GetDefaultView(MetricSeriesList)
            .GroupDescriptions.Add(new PropertyGroupDescription(nameof(MetricSeriesViewModel.SourceName)));

        _logService.SourceIndexed       += OnSourceIndexed;
        _logService.RecordsAppended     += OnRecordsAppended;
        _logService.SourcesChanged      += OnSourcesChanged;
        _logService.LoadProgressChanged += OnLoadProgress;
        _searchService.MatchesChanged   += OnSearchMatchesChanged;

        HighlightRules.CollectionChanged += (_, _) => _highlightService.SetRules(HighlightRules);

        _bookmarkService.BookmarksChanged += () =>
        {
            OnPropertyChanged(nameof(IsSelectedEntryBookmarked));

            // Application.Current is null in a test host, where nothing pumps a WPF message
            // loop. Dereferencing Dispatcher there throws, and this handler can run off a
            // thread-pool callback (see OnLoadProgress) — an unhandled exception there kills the
            // whole test process, not just this one test, aborting the entire suite.
            if (Application.Current is null) return;

            Application.Current.Dispatcher.Invoke(() =>
            {
                Bookmarks.Clear();
                foreach (var b in _bookmarkService.Bookmarks) Bookmarks.Add(b);
            });
        };
    }

    // ════ FILE LOADING ════════════════════════════════════════════════════

    public const int MaxRecentFiles = 5;

    /// <summary>Adds a successfully opened path to the recent list, newest first.</summary>
    public void RememberRecentFile(string path)
    {
        string? full = TryNormalizeExistingFile(path);
        if (full is null) return;

        RecentFileItem? existing = RecentFiles.FirstOrDefault(r =>
            string.Equals(r.FilePath, full, StringComparison.OrdinalIgnoreCase));
        if (existing is not null) RecentFiles.Remove(existing);

        RecentFiles.Insert(0, new RecentFileItem(full));
        while (RecentFiles.Count > MaxRecentFiles)
            RecentFiles.RemoveAt(RecentFiles.Count - 1);
    }

    /// <summary>Restores the session's recent list, dropping paths that no longer exist.</summary>
    public void RestoreRecentFiles(IEnumerable<string> paths)
    {
        RecentFiles.Clear();
        foreach (string path in paths)
        {
            string? full = TryNormalizeExistingFile(path);
            if (full is null) continue;
            if (RecentFiles.Any(r => string.Equals(r.FilePath, full, StringComparison.OrdinalIgnoreCase)))
                continue;
            RecentFiles.Add(new RecentFileItem(full));
            if (RecentFiles.Count >= MaxRecentFiles) break;
        }
    }

    private static string? TryNormalizeExistingFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try
        {
            string full = Path.GetFullPath(path);
            return File.Exists(full) ? full : null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException
                                       or PathTooLongException or IOException
                                       or UnauthorizedAccessException)
        {
            return null;
        }
    }

    [RelayCommand]
    private async Task OpenRecentFileAsync(RecentFileItem? item)
    {
        if (item is null) return;
        if (!File.Exists(item.FilePath))
        {
            RecentFiles.Remove(item);
            string message = $"Recent file no longer exists: {item.DisplayName}";
            StatusText = message;
            Notify(message, isError: true);
            return;
        }

        await LoadFileInternalAsync(item.FilePath, IsGlobalLiveMode);
    }

    private OpenFileDialog CreateLogFileDialog(string title) => new()
    {
        Multiselect = true,
        Title = title,
        Filter = LogFileDialogFilter.Build(_parserRegistry.Parsers),
        FilterIndex = 1
    };

    /// <summary>Appends to whatever is already open.</summary>
    [RelayCommand]
    private async Task AddFilesAsync()
    {
        var dlg = CreateLogFileDialog("Add Log Files");
        if (dlg.ShowDialog() != true) return;

        foreach (var f in dlg.FileNames)
            await LoadFileInternalAsync(f, IsGlobalLiveMode);
    }

    /// <summary>
    /// Replaces the session: closes every open source, then loads the selection.
    /// The file dialog comes first so the confirmation names a decision the user has
    /// already made concrete; cancelling either step leaves the session untouched.
    /// </summary>
    [RelayCommand]
    private async Task LoadFilesAsync()
    {
        var dlg = CreateLogFileDialog("Load Log Files");
        if (dlg.ShowDialog() != true) return;

        // Sources alone misses a session that holds only performance logs: it stays empty for
        // those, so the confirmation never fired even though CloseAllSources below empties the
        // metric store just the same. Counting both keeps the question — and its wording — true
        // for every combination of the two source kinds.
        int openCount = Sources.Count + _metricStore.Sources.Count;
        if (openCount > 0)
        {
            var answer = MessageBox.Show(
                $"Close the {openCount} file(s) currently open and load the new selection instead?",
                "Load Log Files",
                MessageBoxButton.OKCancel,
                MessageBoxImage.Question);
            if (answer != MessageBoxResult.OK) return;
        }

        // CloseAllSources empties Sources, which drives RecomputeGlobalLiveMode to false.
        // Capture the user's setting first so replacing the session preserves it.
        bool live = IsGlobalLiveMode;

        CloseAllSources();

        foreach (var f in dlg.FileNames)
            await LoadFileInternalAsync(f, live);
    }

    private void CloseAllSources()
    {
        CancelBackgroundScans();
        foreach (var vm in Sources.ToList())
            _logService.RemoveSource(vm.FilePath);

        foreach (var s in _metricStore.Sources.ToList())
            foreach (var r in _metricReaders.OfType<BlgMetricReader>()) r.DeleteTempFor(s.FilePath);
        _metricStore.Clear();

        Sources.Clear();
        TotalEntryCount = _logService.Store.TotalCount;
        RecomputeGlobalLiveMode();

        // The store's slices are disposed above, so the view must stop pointing at
        // them before the first await hands the UI thread back.
        ApplyFilterResult(FilterResult.Empty);
    }

    /// <summary>
    /// Takes the file if any reader claims it, and reports whether it did. Performance logs
    /// go to the metric store rather than the log store: a row of counters is numeric data,
    /// and forcing it through the log path is what produced the old unreadable text summary.
    /// </summary>
    public bool TryLoadAsMetricSource(string path)
    {
        // The log path already refuses a second open of the same file (LogService.LoadFileAsync);
        // without the same guard here, re-opening a .blg or .csv doubled the chip, the memory and
        // the temp file, and MetricStore.Remove — keyed on path — could only ever drop the first
        // of the two. Checked before CanRead so the claim happens even when the reader would
        // reject a re-read for its own reasons: it must never fall through to the log path either.
        var existing = _metricStore.Find(path);
        if (existing is not null)
        {
            StatusText = $"{existing.DisplayName} is already open.";
            return true;
        }

        var reader = _metricReaders.FirstOrDefault(r => r.CanRead(path));
        if (reader is null) return false;

        var source = reader.TryRead(path, out string? error);
        if (source is null)
        {
            StatusText = error ?? $"{Path.GetFileName(path)} could not be read.";
            return true;    // claimed and failed — it must not fall through to the log path
        }

        // The reader has no way to know how many metric sources are already open, so it cannot
        // pick a colour that will not repeat one already on screen — the same reason
        // LogService.SourceColorHexes lives in the service and not in a parser. Recolouring the
        // source here, rather than threading a colour parameter through IMetricReader.TryRead,
        // keeps the reader interface — and its tests, which construct sources with a fixed
        // colour literal — untouched.
        //
        // _metricStore.Sources.Count would look equivalent and is wrong: it drops back down
        // when a source closes, so closing the first of two open sources and then opening a
        // third hands that third source the slot — and colour — the second one already has.
        // _nextMetricColorIndex only ever grows, the same way LogService._nextColorIndex does
        // (LogService.cs:16,57,62) — colliding on a still-open colour is the bug; wrapping
        // around the six-colour palette once enough sources have cycled through is expected
        // and already how MetricPalette.ColorAt behaves.
        var colorIndex = Interlocked.Increment(ref _nextMetricColorIndex) - 1;
        source.ColorHex = MetricSourceColorHexes[colorIndex % MetricSourceColorHexes.Length];

        _metricStore.Add(source);
        StatusText = $"Loaded {source.Series.Count} counters from {source.DisplayName}";
        return true;
    }

    /// <summary>Same mechanic as LogService._nextColorIndex/SourceColorHexes: a monotonic
    /// counter, never reset when a source closes, so two perflogs on screen together never
    /// share a dot colour even after an earlier source has come and gone.</summary>
    private int _nextMetricColorIndex;

    private static readonly string[] MetricSourceColorHexes =
    [
        "#FF64B5F6", "#FF81C784", "#FFFFB74D", "#FFF08080",
        "#FFBA68C8", "#FF4DD0E1", "#FFFFF176", "#FFFF8A65",
    ];

    /// <summary>Ceiling on simultaneously drawn curves — above it the palette would repeat.</summary>
    /// <summary>
    /// Wie viele Kurven gleichzeitig gezeichnet werden. Bewusst aus der Palettenlänge abgeleitet
    /// statt als eigene Zahl: beide gehören zusammen, und getrennt laufen sie auseinander —
    /// entweder bleiben Farben ungenutzt, oder Kurven bekommen keine mehr ab.
    /// </summary>
    public static int MaxVisibleSeries => MetricPalette.Colors.Length;

    private readonly List<MetricSeriesView> _visibleSeries = new();

    IReadOnlyList<MetricSeriesView> Controls.ITimelineHost.VisibleSeries => _visibleSeries;

    public event Action? MetricsChanged;

    public ObservableCollection<MetricSeriesViewModel> MetricSeriesList { get; } = new();

    /// <summary>
    /// The sidebar's performance-log section — spec 2/3 says both ways into a metric source end
    /// "in the same source list on the left", which the first eight tasks of this branch never
    /// wired up. Rebuilt from scratch alongside <see cref="RebuildMetricLegend"/> rather than
    /// diffed like <see cref="OnSourcesChanged"/> does for log sources: MetricSourceViewModel
    /// carries no per-item state that a rebuild would lose (no selection, no live toggle), so the
    /// simpler clear-and-refill costs nothing a diff would have bought back.
    /// </summary>
    public ObservableCollection<MetricSourceViewModel> MetricSources { get; } = new();

    private void RebuildMetricSources()
    {
        MetricSources.Clear();
        foreach (var source in _metricStore.Sources)
            MetricSources.Add(new MetricSourceViewModel(source));
    }

    /// <summary>
    /// Closes one performance log. The store removal already raises Changed, which rebuilds
    /// <see cref="MetricSources"/> — this only has to do the one thing that event does not:
    /// tell the BlgMetricReader holding this path's temp CSV to delete it.
    /// </summary>
    [RelayCommand]
    private void CloseMetricSource(MetricSourceViewModel? vm)
    {
        if (vm is null) return;
        if (!_metricStore.Remove(vm.FilePath)) return;

        foreach (var r in _metricReaders.OfType<BlgMetricReader>()) r.DeleteTempFor(vm.FilePath);
    }

    /// <summary>
    /// Writes a recording back out as PDH-CSV, so it can be reopened here later or read with
    /// PerfMon elsewhere.
    /// </summary>
    [RelayCommand]
    private void SaveMetricSource(MetricSourceViewModel? vm)
    {
        if (vm is null) return;

        var source = _metricStore.Find(vm.FilePath);
        if (source is null) return;

        var dlg = new SaveFileDialog
        {
            Title      = "Save metrics",
            Filter     = "Performance Log (*.csv)|*.csv|All Files (*.*)|*.*",
            FileName   = $"{vm.DisplayName}.csv",
            DefaultExt = ".csv",
        };
        if (dlg.ShowDialog() != true) return;

        try
        {
            PdhCsvWriter.Write(source, dlg.FileName);
            StatusText = $"Saved {source.Series.Count} counters to {Path.GetFileName(dlg.FileName)}";
        }
        catch (Exception ex) { StatusText = $"Could not save: {ex.Message}"; }
    }

    /// <summary>
    /// Called when the whole window is closing. CloseSource and CloseAllSources both delete a
    /// BlgMetricReader's temp CSV as their source closes, but plain window shutdown goes through
    /// neither — every .blg opened in the session would otherwise leave its (potentially
    /// hundreds-of-MB) relog output behind in %TEMP% forever.
    /// </summary>
    public void CleanupMetricTempFiles()
    {
        foreach (var r in _metricReaders.OfType<BlgMetricReader>()) r.DeleteAllTemp();
    }

    /// <summary>Redraws while live data arrives are throttled to four a second - a curve gains nothing
    /// from more, and the chart would otherwise re-render on every single sample.</summary>
    private DateTime _lastSampleRedrawUtc = DateTime.MinValue;
    private static readonly TimeSpan SampleRedrawInterval = TimeSpan.FromMilliseconds(250);

    /// <summary>
    /// Called by the plugin host after every live metric sample. Public so a test can drive it -
    /// the sampler itself has no timer, and nothing here may depend on a running dispatcher.
    /// </summary>
    public void OnSampled()
    {
        bool wasFollowing = !HasExplicitView || _viewEnd >= _dataEnd;

        CacheDataBounds();

        // Same rule as the log tail: a view sitting at the right edge keeps following, one the
        // user scrolled away from stays put.
        if (wasFollowing && HasExplicitView)
        {
            long span = _viewEnd - _viewStart;
            _viewEnd   = _dataEnd;
            _viewStart = _dataEnd - span;
        }

        if (DateTime.UtcNow - _lastSampleRedrawUtc < SampleRedrawInterval) return;
        _lastSampleRedrawUtc = DateTime.UtcNow;

        RebuildMetricLegend();
        TimelineChanged?.Invoke();
    }

    /// <summary>Shown in the legend when the ceiling refuses another curve; empty otherwise.</summary>
    [ObservableProperty] private string _metricLimitHint = string.Empty;

    /// <summary>
    /// Stable palette index per series, keyed on the <see cref="MetricSeries"/> instance. Every
    /// series gets one when it first appears - selected or not - so the chip's indicator colour
    /// belongs to the counter and clicking it only switches the curve on or off. Previously the
    /// colour was assigned from the selection, which meant the first non-preselected series
    /// always claimed palette slot 3 (red) and every individually toggled counter looked red.
    /// </summary>
    private readonly Dictionary<MetricSeries, int> _colorSlots = new();

    /// <summary>
    /// Rebuilds the legend from the store and hands the chart the curves that are on. Called
    /// whenever the set of sources changes; the selection of existing entries survives,
    /// because a reload of one file must not switch off what the user chose on another.
    /// </summary>
    private void RebuildMetricLegend()
    {
        // Keyed on the MetricSeries instance itself, not on names: a file path plus a display
        // name still collides when one PDH file carries the same counter name twice (two
        // instances of one counter), and two series sharing a key would end up sharing a
        // colour slot below, silently letting a curve past the ceiling with it.
        // The series objects themselves stay the same across a rebuild for as long as their
        // source is open, so reference identity is both unique and stable - closing and
        // reopening a source is the one case where selection and colour reset, which is right.
        var previousSelection = new Dictionary<MetricSeries, bool>();
        foreach (var vm in MetricSeriesList)
            previousSelection[vm.Series] = vm.IsSelected;

        // Drop colours of series whose source was closed; free indices are handed out again.
        var presentSeries = _metricStore.Sources.SelectMany(s => s.Series).ToHashSet();
        foreach (var key in _colorSlots.Keys.Where(k => !presentSeries.Contains(k)).ToList())
            _colorSlots.Remove(key);

        MetricSeriesList.Clear();

        foreach (var source in _metricStore.Sources)
        {
            var preselected = MetricPreselection.Choose(source.Series);

            for (int i = 0; i < source.Series.Count; i++)
            {
                var series = source.Series[i];

                if (!_colorSlots.TryGetValue(series, out int colorIndex))
                {
                    colorIndex = LowestFreeColorIndex();
                    _colorSlots[series] = colorIndex;
                }

                var vm = new MetricSeriesViewModel(series, source.DisplayName, source.FilePath,
                                                   MetricPalette.SeriesColorAt(colorIndex));

                vm.IsSelected = previousSelection.TryGetValue(series, out bool was)
                              ? was
                              : preselected.Contains(i);

                vm.RefreshCurrentValue();
                vm.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(MetricSeriesViewModel.IsSelected)) ApplySeriesSelection();
                };
                MetricSeriesList.Add(vm);
            }
        }

        ApplySeriesSelection();
    }

    /// <summary>
    /// Collects the selected curves, refusing any past the ceiling. Refusing rather than
    /// recolouring: two curves in the same colour are worse than a curve that is not drawn.
    /// Each series' colour is fixed by <see cref="_colorSlots"/> for its whole lifetime, so
    /// switching a curve on or off never changes any indicator colour. The ceiling counts
    /// selected curves only - a chip whose series index lies beyond the first twelve is still
    /// drawable as long as fewer than twelve curves are switched on.
    /// </summary>
    private void ApplySeriesSelection()
    {
        _visibleSeries.Clear();

        // Restore stable colours on every chip first: a series refused above was painted
        // RejectedColorHex while selected and must return to its own colour when switched off.
        foreach (var vm in MetricSeriesList)
            vm.ColorHex = vm.SeriesColorHex;

        int refused = 0;

        foreach (var vm in MetricSeriesList.Where(v => v.IsSelected))
        {
            if (_visibleSeries.Count >= MaxVisibleSeries)
            {
                vm.ColorHex = RejectedColorHex;
                refused++;
                continue;
            }

            _visibleSeries.Add(new MetricSeriesView(vm.Series, vm.SeriesColorHex, vm.SourceName));
        }

        MetricLimitHint = refused == 0
            ? string.Empty
            : $"{refused} more selected than the {MaxVisibleSeries} that can be drawn at once";

        MetricsChanged?.Invoke();
        TimelineChanged?.Invoke();
    }

    /// <summary>
    /// ColorHex is a literal hex string consumed by HexToBrush, not a DynamicResource binding,
    /// so it cannot reference TextMutedBrush directly and follow theme switches. This mirrors
    /// the same fallback TimelineChart.Brush("TextMutedBrush", ...) uses when the resource is
    /// unavailable - close enough to "muted" in both themes, and consistent with the one other
    /// place in this codebase that already had to hardcode that colour for the same reason.
    /// </summary>
    private const string RejectedColorHex = "#8B949E";

    private int LowestFreeColorIndex()
    {
        var used = _colorSlots.Values.ToHashSet();
        int index = 0;
        while (used.Contains(index)) index++;
        return index;
    }

    public async Task LoadFileInternalAsync(string path, bool liveMode, bool rememberRecent = true)
    {
        if (!File.Exists(path)) return;
        if (TryLoadAsMetricSource(path)) return;
        PendingSource           = new PendingSourceViewModel(path);
        IsLoading               = true;
        LoadProgressValue       = 0.0;
        IsProgressIndeterminate = false;
        StatusText = $"Loading {Path.GetFileName(path)}…";
        try
        {
            int entryCount = await _logService.LoadFileAsync(path, liveMode);

            TotalEntryCount = _logService.Store.TotalCount;
            await RunFilterAsync();
            UpdateSourceBadges();
            ScheduleAnalysis();
            RecomputeGlobalLiveMode();
            if (rememberRecent) RememberRecentFile(path);

            LoadProgressValue       = 1.0;
            IsProgressIndeterminate = false;
            string loaded = $"Loaded {entryCount:N0} entries from {Path.GetFileName(path)}";
            StatusText = loaded;
            Notify(loaded);
        }
        catch (Exception ex)
        {
            string message = $"Could not load {Path.GetFileName(path)}: {ex.Message}";
            StatusText = message;
            Notify(message, isError: true);
        }
        finally
        {
            IsLoading = false;
            PendingSource = null;
        }
    }

    private void OnLoadProgress(LoadProgress p)
    {
        // This fires from LogService's Progress<T>, which — with no SynchronizationContext
        // captured, as in a test host — runs on a thread-pool thread. Application.Current is
        // null there, and an unhandled exception on that thread pool thread terminates the
        // whole process, not just this callback: an entire test run aborts, not one test.
        if (Application.Current is null) return;

        Application.Current.Dispatcher.Invoke(() =>
        {
            IsProgressIndeterminate = p.TotalBytes == 0;
            LoadProgressValue       = p.ProgressRatio;
            PendingSourceViewModel? pending = PendingSource;
            if (pending is not null
                && string.Equals(pending.DisplayName, p.FileName, StringComparison.OrdinalIgnoreCase))
            {
                pending.IsIndeterminate = p.TotalBytes == 0;
                pending.ProgressValue = p.IsComplete ? 1.0 : p.ProgressRatio;
            }
            StatusText = p.TotalBytes > 0
                ? $"Loading {p.FileName}: {p.EntriesParsed:N0} entries ({p.ProgressRatio:P0})"
                : $"Loading {p.FileName}: {p.EntriesParsed:N0} entries…";
        });
    }

    private void OnSourceIndexed(LogFileSlice slice)
    {
        // The UI refresh happens in LoadFileInternalAsync once the load completes.
    }

    private void OnRecordsAppended(int sliceIndex, int fromRow, int count)
    {
        Application.Current.Dispatcher.InvokeAsync(async () =>
        {
            TotalEntryCount = _logService.Store.TotalCount;
            RefreshLevelCounts();
            await RunFilterAsync();
            UpdateSourceBadges();
            if (AutoScroll) ScrollToBottomRequested?.Invoke();
        });
    }

    // ════ FILTER ══════════════════════════════════════════════════════════

    /// <summary>Debounces filter changes so a burst of keystrokes triggers one pass.</summary>
    private void ScheduleFilter()
    {
        _filterTimer.Stop();
        _filterTimer.Start();
    }

    /// <summary>
    /// Assembles the filter for the current UI state. Public purely so a test can check that
    /// mapping — the same reason <see cref="ClearFocusIfHidden"/> is; nothing outside this
    /// class calls it, and there is no InternalsVisibleTo in this repository to hide behind.
    /// </summary>
    public FilterSpec BuildSpec()
    {
        var spec = new FilterSpec
        {
            LevelMask        = FilterSpec.LevelMaskFrom(
                                   ShowTrace, ShowDebug, ShowInfo, ShowWarnings,
                                   ShowErrors, ShowCritical, ShowUnknown),
            VisibleSliceMask = BuildVisibleSliceMask(),
            BucketWidthTicks = BucketWidthTicks,
            FocusedSliceIndex = FocusedSource is null
                              ? -1
                              : _logService.GetSliceIndex(FocusedSource.FilePath),
        };
        spec.SetFilterText(FilterText);
        spec.TimeRanges.AddRange(_activeTimeRanges);

        // Left at zero the engine falls back to the full store span, which is exactly what
        // "no explicit view" means — so a fitted timeline follows the data as files load.
        if (HasExplicitView)
        {
            spec.ViewStartUtcTicks = _viewStart;
            spec.ViewEndUtcTicks   = _viewEnd;
        }

        // Buckets are snapped in the viewer's local frame, so a 15-minute bar starts on
        // :00/:15/:30/:45 of the wall clock rather than on a fraction of the data span.
        spec.AlignmentOffsetTicks = TimeZoneInfo.Local
            .GetUtcOffset(new DateTime(Math.Clamp(ViewStartUtcTicks, DateTime.MinValue.Ticks, DateTime.MaxValue.Ticks),
                                       DateTimeKind.Utc))
            .Ticks;

        return spec;
    }

    private ulong BuildVisibleSliceMask()
    {
        ulong mask = 0;
        foreach (var vm in Sources)
        {
            if (!vm.IsVisible) continue;
            int index = _logService.GetSliceIndex(vm.FilePath);
            if (index >= 0 && index < 64) mask |= 1UL << index;
        }
        // No sources registered yet (initial load): show everything.
        return Sources.Count == 0 ? ulong.MaxValue : mask;
    }

    /// <summary>Runs the filter off the UI thread, cancelling any pass still in flight.
    /// Public so a non-dispatcher host or test can flush the debounced state directly.</summary>
    public async Task RunFilterAsync()
    {
        _filterCts?.Cancel();
        var cts = new CancellationTokenSource();
        _filterCts = cts;

        var spec  = BuildSpec();
        var store = _logService.Store;

        FilterResult result;
        try
        {
            result = await Task.Run(() => FilterEngine.Apply(store, spec, cts.Token), cts.Token);
        }
        catch (OperationCanceledException) { return; }
        catch (Exception) when (cts.IsCancellationRequested)
        {
            // Closing the last source disposes its slice while the background scan is still
            // observing rows; cancellation marks that race as expected.
            return;
        }

        if (cts.IsCancellationRequested) return;

        ApplyFilterResult(result);
    }

    private void RefreshLevelCounts()
    {
        _levelCounts = _logService.Store.GetLevelCounts();
        OnPropertyChanged(nameof(CriticalLevelCount));
        OnPropertyChanged(nameof(ErrorLevelCount));
        OnPropertyChanged(nameof(WarningLevelCount));
        OnPropertyChanged(nameof(InfoLevelCount));
        OnPropertyChanged(nameof(DebugLevelCount));
        OnPropertyChanged(nameof(TraceLevelCount));
        OnPropertyChanged(nameof(UnknownLevelCount));
    }

    private void ApplyFilterResult(FilterResult result)
    {
        // Asked before _lastResult is replaced. A pass that changed nothing about which rows
        // match — switching the focused source is the everyday case — must not re-materialise
        // them, or the ListView loses its selection to rows it no longer recognises.
        bool sameRows = MatchesSameRows(_lastResult, result);
        _lastResult = result;

        if (sameRows) FilteredEntries.SetEquivalentResult(result);
        else
        {
            FilteredEntries.SetResult(result);
            ClearSelectedEntries();
        }

        FilteredEntryCount = result.Count;
        TotalEntryCount    = _logService.Store.TotalCount;
        HasTimeRangeFilter = _activeTimeRanges.Count > 0;
        RefreshLevelCounts();

        DensityError   = result.DensityError;
        DensityWarning = result.DensityWarning;
        OverviewCount  = result.OverviewCount;
        OverviewError  = result.OverviewError;
        OverviewOutsideCount = result.OverviewOutsideCount;
        OverviewOutsideError = result.OverviewOutsideError;

        CacheDataBounds();
        UpdateTimelineSegments(result);
        TimelineChanged?.Invoke();

        if (!string.IsNullOrEmpty(SearchText)) _ = RunSearchAsync();

        StatusText = $"{FilteredEntryCount:N0} of {TotalEntryCount:N0} entries shown";
    }

    /// <summary>
    /// Whether two passes selected exactly the same rows. Decided on the indices themselves
    /// rather than on "what changed", so every no-op pass benefits and none is missed;
    /// SequenceEqual over spans is vectorised and disappears next to the filter run itself.
    /// </summary>
    private static bool MatchesSameRows(FilterResult a, FilterResult b)
        => a.Count == b.Count
        && a.Indices.AsSpan(0, a.Count).SequenceEqual(b.Indices.AsSpan(0, b.Count));

    /// <summary>
    /// Recomputes <see cref="_dataStart"/>/<see cref="_dataEnd"/> by scanning the log store's
    /// slices and the metric store. Called from <see cref="ApplyFilterResult"/> (log bounds
    /// only change with a filter pass) and from the <c>MetricStore.Changed</c> handler (metric
    /// bounds only change when the store does) — not from the <see cref="DataStartUtcTicks"/>/
    /// <see cref="DataEndUtcTicks"/> getters. <c>LogStore.Slices</c> allocates a fresh list per
    /// call, and the chart reads those two properties several times per render; putting the
    /// scan behind the getters turned every render into several list allocations. A getter
    /// also has no business quietly clamping <see cref="_viewStart"/>/<see cref="_viewEnd"/> as
    /// a side effect — that belongs to the two call sites that actually change the bounds.
    /// </summary>
    private void CacheDataBounds()
    {
        long min = _logService.Store.MinTimestampUtcTicks;
        long max = _logService.Store.MaxTimestampUtcTicks;

        // Sentinels when nothing carries a timestamp — collapse them to an empty span.
        if (min > max) { min = 0; max = 0; }

        // The union with the metric store, or a recording made with no log file open would
        // leave the timeline empty and unzoomable.
        if (_metricStore.HasData)
        {
            long mMin = _metricStore.MinUtcTicks;
            long mMax = _metricStore.MaxUtcTicks;
            min = min == 0 ? mMin : Math.Min(min, mMin);
            max = Math.Max(max, mMax);
        }

        _dataStart = min;
        _dataEnd   = max;

        // A window from an earlier, wider session must not outlive the data it framed.
        if (HasExplicitView)
        {
            _viewStart = Math.Clamp(_viewStart, min, max);
            _viewEnd   = Math.Clamp(_viewEnd,   min, max);
            if (_viewEnd - _viewStart < MinViewSpanTicks) { _viewStart = 0; _viewEnd = 0; }
        }
    }

    private void UpdateTimelineSegments(FilterResult result)
    {
        TimelineSegments.Clear();
        foreach (var s in TimelineSegmentBuilder.BuildSegments(result.Buckets))
            TimelineSegments.Add(s);
    }

    [RelayCommand]
    private void ClearFilter() => FilterText = string.Empty;

    [RelayCommand]
    private void SetSeverityPreset(string? preset)
    {
        bool all      = preset is null or "all";
        bool errors   = preset is "errors";
        bool warnings = preset is "warnings";
        bool info     = preset is "info";

        ShowTrace    = all;
        ShowDebug    = all;
        ShowInfo     = all || info;
        ShowWarnings = all || warnings || info;
        ShowErrors   = all || errors || warnings || info;
        ShowCritical = all || errors || warnings || info;
        ShowUnknown  = all;
    }

    [RelayCommand]
    private void ClearSeverity() => SetSeverityPreset("all");

    [RelayCommand]
    private void ClearAllFilters()
    {
        FilterText = string.Empty;
        SetSeverityPreset("all");
        FocusedSource = null;
        _activeTimeRanges.Clear();
        HasTimeRangeFilter = false;
        UpdateBlockStarts();
        OnPropertyChanged(nameof(TimeRangeSummary));
        TimelineChanged?.Invoke();
        ScheduleFilter();
    }

    [RelayCommand]
    private void ClearTimeRange()
    {
        _activeTimeRanges.Clear();
        HasTimeRangeFilter = false;
        UpdateBlockStarts();
        OnPropertyChanged(nameof(TimeRangeSummary));
        TimelineChanged?.Invoke();
        ScheduleFilter();
    }

    /// <summary>Local-time convenience wrappers over <see cref="SelectTimeRange"/>.</summary>
    public void ApplyTimelineSelection(DateTime start, DateTime end)
        => SelectTimeRange(ToUtcTicks(start), ToUtcTicks(end), additive: false);

    public void ApplyTimelineSelectionAdd(DateTime start, DateTime end)
        => SelectTimeRange(ToUtcTicks(start), ToUtcTicks(end), additive: true);

    private static long ToUtcTicks(DateTime local)
        => DateTime.SpecifyKind(local, DateTimeKind.Local).ToUniversalTime().Ticks;

    /// <summary>Rows currently carrying the block-start flag, so they can be cleared cheaply.</summary>
    private readonly List<long> _blockStartRows = new();

    private void UpdateBlockStarts()
    {
        var store = _logService.Store;

        foreach (var rowRef in _blockStartRows)
            store.GetSlice(RowRef.Slice(rowRef))?.SetBlockStart(RowRef.Row(rowRef), false);
        _blockStartRows.Clear();

        if (_activeTimeRanges.Count < 2) return;

        foreach (var range in _activeTimeRanges.OrderBy(r => r.StartUtcTicks))
        {
            int at = store.LowerBound(range.StartUtcTicks);
            if (at >= store.TotalCount) continue;
            if (store.RecordAt(at).TimestampUtcTicks > range.EndUtcTicks) continue;

            long rowRef = store.Order[at];
            store.GetSlice(RowRef.Slice(rowRef))?.SetBlockStart(RowRef.Row(rowRef), true);
            _blockStartRows.Add(rowRef);
        }
    }

    // ════ SEARCH ══════════════════════════════════════════════════════════

    /// <summary>Cancels scans that read slices before one of those slices is disposed.</summary>
    private void CancelBackgroundScans()
    {
        _filterCts?.Cancel();
        _searchCts?.Cancel();
        _analysisCts?.Cancel();
    }

    private async Task RunSearchAsync()
    {
        _searchCts?.Cancel();
        var cts = new CancellationTokenSource();
        _searchCts = cts;

        var indices = new int[_lastResult.Count];
        Array.Copy(_lastResult.Indices, indices, _lastResult.Count);

        try
        {
            await _searchService.SearchAsync(_logService.Store, indices, SearchText, SearchIsRegex, cts.Token);
        }
        catch (OperationCanceledException) { }
        catch (Exception) when (cts.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (ReferenceEquals(_searchCts, cts))
                SearchStatus = $"Search failed: {ex.Message}";
        }
    }

    private void OnSearchMatchesChanged()
    {
        // Search state is also reachable from tests and from a closing search bar; the
        // handler must tolerate a host without a WPF Application, like OnSourcesChanged.
        if (Application.Current is null) return;

        Application.Current.Dispatcher.Invoke(() =>
        {
            var c = _searchService.MatchCount;
            if (c == 0)
            {
                SearchStatus = string.IsNullOrEmpty(SearchText) ? string.Empty : "No matches";
                return;
            }
            var total = _searchService.MatchesTruncated
                ? $"{c:N0}+"
                : $"{c:N0}";
            SearchStatus = $"{_searchService.CurrentIndex + 1:N0} / {total}";
        });
    }

    [RelayCommand] private void SearchNext()     { _searchService.Next();     JumpToCurrent(); OnSearchMatchesChanged(); }
    [RelayCommand] private void SearchPrevious() { _searchService.Previous(); JumpToCurrent(); OnSearchMatchesChanged(); }

    private void JumpToCurrent()
    {
        var m = _searchService.Current;
        if (m != null) JumpToOrderIndex(m.Value.OrderIndex);
    }

    [RelayCommand]
    private void ToggleSearchBar() => IsSearchBarVisible = !IsSearchBarVisible;

    // ════ HIGHLIGHT RULES ════════════════════════════════════════════════

    // Preset palette shown in the Background/Foreground color-picker dropdowns in
    // HighlightRulesPanel.xaml, expressed as WPF ARGB hex strings since HighlightRule
    // (Core) uses hex, not System.Windows.Media.Color.
    public IReadOnlyList<string> HighlightColorPresets { get; } =
    [
        "#50FF5252", "#50FFC107", "#5064B5F6", "#5081C784", "#50BA68C8",
        "#50FF8A65", "#504DD0E1", "#50F06292", "#FFFFFFFF", "#FF000000",
    ];

    // Exposed so the log list's row template can evaluate highlight rules at render time
    // via HighlightResultConverter (WPF/Converters/Converters.cs).
    public HighlightService HighlightService => _highlightService;

    [RelayCommand]
    private void AddHighlightRule()
    {
        HighlightRules.Add(new HighlightRule
        {
            Name = "New Rule",
            Pattern = "error",
            BackgroundColorHex = "#3CFF5252",
            ForegroundColorHex = "#FFFFFFFF",
        });
        FilteredEntries.Refresh();
    }

    [RelayCommand]
    private void RemoveHighlightRule(HighlightRule? rule)
    {
        if (rule == null) return;
        HighlightRules.Remove(rule);
        FilteredEntries.Refresh();
    }

    // Guards against re-entrancy: CheckBox.Checked/Unchecked and ComboBox.SelectionChanged fire not
    // only on user interaction but also when their binding applies its *initial* value while a new
    // item's container is being generated (e.g. a freshly-added rule's IsEnabled=true fires Checked
    // immediately). Without this guard that would call this method, which mutates HighlightRules,
    // which regenerates the container, which fires Checked again — an infinite re-entrant loop that
    // hangs the UI thread. The guard makes any re-entrant call inside the same edit a no-op.
    private bool _isApplyingHighlightRuleEdit;

    // Called from HighlightRulesPanel's code-behind whenever an existing rule's Pattern, MatchMode,
    // colors, Bold, or IsEnabled changes (ComboBox SelectionChanged, CheckBox Checked/Unchecked, or
    // TextBox LostFocus — never on every keystroke, to avoid refreshing the whole list while typing).
    [RelayCommand]
    private void ApplyHighlightRuleEdit(HighlightRule? rule)
    {
        if (_isApplyingHighlightRuleEdit) return;
        _isApplyingHighlightRuleEdit = true;
        try
        {
            if (rule != null)
            {
                // HighlightRule is a plain POCO (Core has no CommunityToolkit.Mvvm dependency), so
                // mutating a property on an item already inside HighlightRules does not raise
                // PropertyChanged and sibling bindings (the color swatches, the preview text) would
                // not visually update. Remove+re-insert forces the ItemsControl to regenerate that
                // item's container. This also re-triggers HighlightRules.CollectionChanged, which
                // already calls _highlightService.SetRules(HighlightRules) — see the constructor.
                var index = HighlightRules.IndexOf(rule);
                if (index >= 0)
                {
                    HighlightRules.RemoveAt(index);
                    HighlightRules.Insert(index, rule);
                }
            }
            FilteredEntries.Refresh();
        }
        finally
        {
            _isApplyingHighlightRuleEdit = false;
        }
    }

    // Manual "🔄 Refresh" button in the HighlightRulesPanel header — a safety net on top of the
    // automatic per-edit refresh above.
    [RelayCommand]
    private void RefreshHighlighting()
    {
        _highlightService.SetRules(HighlightRules);
        FilteredEntries.Refresh();
    }

    // ════ SOURCES ════════════════════════════════════════════════════════

    [RelayCommand]
    private void CloseSource(FileSourceViewModel? vm)
    {
        if (vm == null) return;
        CancelBackgroundScans();
        _logService.RemoveSource(vm.FilePath);

        // Kurven, die ein Analyzer aus dieser Logdatei gebaut hat, gehen mit ihr — MetricStore
        // ist auf denselben Pfad geschluesselt.
        _metricStore.Remove(vm.FilePath);

        Sources.Remove(vm);
        TotalEntryCount = _logService.Store.TotalCount;

        // Same reason as in CloseAllSources: the slice is disposed above, so the view
        // must let go of it before the filter runs in the background.
        ApplyFilterResult(FilterResult.Empty);

        _ = RunFilterAsync();
        ScheduleAnalysis();
        RecomputeGlobalLiveMode();
    }

    private void OnSourcesChanged()
    {
        // Same reasoning as OnLoadProgress: this is reachable from LogService without a running
        // WPF Application (a test loading a file through LogService directly), and a thrown
        // NullReferenceException off Application.Current would not just fail one test — on a
        // thread-pool thread it takes the whole process down with it.
        if (Application.Current is null) return;

        Application.Current.Dispatcher.Invoke(() =>
        {
            var newSources = _logService.GetSources();
            foreach (var s in newSources)
            {
                if (Sources.Any(v => v.FilePath == s.FilePath)) continue;

                var newVm = new FileSourceViewModel(s);
                newVm.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName != nameof(FileSourceViewModel.IsVisible)) return;

                    // A hidden source that still holds the focus would dim every row in
                    // favour of one that displays nothing.
                    ClearFocusIfHidden(newVm);

                    ScheduleFilter();
                };
                Sources.Add(newVm);
            }
            foreach (var v in Sources.ToList())
            {
                if (newSources.Any(s => s.FilePath == v.FilePath)) continue;

                if (ReferenceEquals(FocusedSource, v)) FocusedSource = null;
                Sources.Remove(v);
            }
            RecomputeGlobalLiveMode();
        });
    }

    /// <summary>Counts come straight off the slice — they are tallied while indexing.</summary>
    private void UpdateSourceBadges()
    {
        foreach (var vm in Sources)
        {
            int index = _logService.GetSliceIndex(vm.FilePath);
            var slice = index >= 0 ? _logService.Store.GetSlice(index) : null;
            vm.ErrorCount   = slice?.ErrorCount   ?? 0;
            vm.WarningCount = slice?.WarningCount ?? 0;
            vm.EntryCount   = slice?.Count        ?? 0;
            vm.RefreshFileSize();
        }
    }

    [RelayCommand]
    private void ToggleLiveMode(FileSourceViewModel? vm)
    {
        if (vm == null) return;
        vm.IsLiveMode = !vm.IsLiveMode;
        _logService.ToggleLiveMode(vm.FilePath, vm.IsLiveMode);
        RecomputeGlobalLiveMode();
    }

    /// <summary>
    /// Übernimmt die Kurven eines Analyselaufs in den MetricStore. Läuft auf dem UI-Thread.
    /// <para>
    /// Die Analyse läuft bei jedem Laden und Schliessen erneut und baut die Quelle jedes Mal
    /// neu. Ohne das <c>Remove</c> sammelten sich Duplikate; und ohne die übernommene Farbe
    /// wechselte die Akkukurve bei jedem Nachladen ihre Farbe, weil
    /// <see cref="_nextMetricColorIndex"/> nur wächst.
    /// </para>
    /// </summary>
    private void PublishCurves(IReadOnlyList<MetricSource> curves)
    {
        foreach (var curve in curves)
        {
            var existing = _metricStore.Find(curve.FilePath);
            if (existing is not null)
            {
                curve.ColorHex = existing.ColorHex;
                _metricStore.Remove(curve.FilePath);
            }
            else
            {
                var colorIndex = Interlocked.Increment(ref _nextMetricColorIndex) - 1;
                curve.ColorHex = MetricSourceColorHexes[colorIndex % MetricSourceColorHexes.Length];
            }

            _metricStore.Add(curve);
        }
    }

    /// <summary>
    /// Entprellt Analyseauslöser, nach dem Muster von <see cref="ScheduleFilter"/>. Wer drei
    /// Dateien schnell hintereinander lädt, bekommt einen Lauf statt drei.
    /// </summary>
    private void ScheduleAnalysis()
    {
        // The debounce window is part of the wait: claiming "no issues" before the pass
        // has even started is the false all-clear this state exists to prevent.
        IsAnalyzing = _logService.Store.TotalCount > 0;
        _analysisTimer.Stop();
        _analysisTimer.Start();
    }

    private void RunAnalysisNow()
    {
        // Ein noch laufender Durchgang ist überholt, sobald ein neuer ansteht.
        _analysisCts?.Cancel();
        var cts = new CancellationTokenSource();
        _analysisCts = cts;

        var sources = _logService.GetSources();

        // Kein Dispatcher.Invoke nötig: gerufen wird nur aus dem Tick des DispatcherTimer,
        // also bereits auf dem UI-Thread — derselbe Grund, aus dem RunFilterAsync ohne auskommt.
        if (_logService.Store.TotalCount == 0)
        {
            IsAnalyzing = false;
            ApplyAnalysisResults([]);
            Statistics.Clear();
            return;
        }

        IsAnalyzing = true;
        var ctx = new LogScanContext(_logService.Store);

        Task.Run(() =>
        {
            try
            {
                var run = _logService.RunAnalysis(ctx, sources, cts.Token);
                if (cts.IsCancellationRequested) return;

                Application.Current.Dispatcher.Invoke(() =>
                {
                    IsAnalyzing = false;
                    ApplyAnalysisResults(run.Results);
                    Statistics.Refresh(run.Statistics);
                    PublishCurves(run.Curves);
                });
            }
            catch (OperationCanceledException)
            {
                // Abgelöst durch einen neueren Lauf — nichts zu melden.
            }
            catch (Exception) when (cts.IsCancellationRequested)
            {
                // A source was closed and disposed its slice during the background scan.
            }
        }, cts.Token);
    }

    /// <summary>Applies one completed analysis run to the findings grouped by source.</summary>
    public void ApplyAnalysisResults(IEnumerable<AnalysisResult> results)
    {
        AnalysisResults.Clear();
        _analysisFindings.Clear();
        foreach (AnalysisResult result in results)
        {
            AnalysisResults.Add(result);
            _analysisFindings.Add(CreateAnalysisFinding(result));
        }
        OnPropertyChanged(nameof(HasAnalysisResults));
        RebuildAnalysisGroups();
    }

    private AnalysisFindingViewModel CreateAnalysisFinding(AnalysisResult result)
    {
        string sourceName = "General";
        DateTime? timestamp = null;
        if (result.RelatedEntryIds.Count > 0)
        {
            var sources = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (long id in result.RelatedEntryIds)
            {
                try
                {
                    LogEntry entry = _logService.Store.Materialize(id);
                    if (!string.IsNullOrEmpty(entry.SourceFileName)) sources.Add(entry.SourceFileName);
                    timestamp ??= entry.Timestamp;
                }
                catch (Exception ex) when (ex is InvalidOperationException
                                               or ArgumentOutOfRangeException
                                               or IndexOutOfRangeException)
                {
                    break;
                }
            }
            sourceName = sources.Count switch
            {
                0 => "Unknown source",
                1 => sources.First(),
                _ => "Multiple sources",
            };
        }
        return new AnalysisFindingViewModel(result, sourceName, timestamp);
    }

    private void RebuildAnalysisGroups()
    {
        AnalysisGroups.Clear();
        var groups = _analysisFindings
            .Where(MatchesAnalysisSeverity)
            .GroupBy(f => f.SourceName, StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase);
        foreach (var group in groups)
            AnalysisGroups.Add(new AnalysisGroupViewModel(group.Key, group));
        OnPropertyChanged(nameof(HasVisibleAnalysisFindings));
    }

    private bool MatchesAnalysisSeverity(AnalysisFindingViewModel finding)
        => AnalysisSeverityFilter switch
        {
            AnalysisSeverityFilter.Critical => finding.Severity.IsAtLeastError(),
            AnalysisSeverityFilter.Warning => finding.Severity == LogLevel.Warning,
            _ => true,
        };

    [RelayCommand]
    private void CopyFinding(AnalysisFindingViewModel? finding)
    {
        if (finding is null) return;
        AnalysisResult result = finding.Result;
        string when = finding.Timestamp is { } timestamp
            ? $", {timestamp:yyyy-MM-dd HH:mm:ss.fff}"
            : string.Empty;
        string text = $"[{result.Severity}] {result.Title} ({finding.SourceName}{when})" +
                      Environment.NewLine + result.Description;
        if (!string.IsNullOrWhiteSpace(result.SuggestedFix))
            text += Environment.NewLine + "Suggested fix: " + result.SuggestedFix;
        SetClipboard(text, "Finding copied");
    }

    // ════ ROW ACTIONS ═════════════════════════════════════════════════════

    [RelayCommand]
    private void CopyMessage(LogEntry? entry)
    {
        if (entry is null) return;
        SetClipboard(entry.Message, "Message copied");
    }

    [RelayCommand]
    private void CopyRawLine(LogEntry? entry)
    {
        if (entry is null) return;
        SetClipboard(entry.RawLine, "Raw line copied");
    }

    [RelayCommand]
    private void CopyAsJson(LogEntry? entry)
    {
        if (entry is null) return;

        string json = JsonSerializer.Serialize(new
        {
            timestamp  = entry.Timestamp?.ToString("O"),
            level      = entry.Level.ToString(),
            message    = entry.Message,
            category   = entry.Category,
            source     = entry.Source,
            sourceFile = entry.SourceFile,
            lineNumber = entry.LineNumber,
        }, new JsonSerializerOptions { WriteIndented = true });

        SetClipboard(json, "Entry copied as JSON");
    }

    [RelayCommand]
    private void CopySelectedRaw()
    {
        IReadOnlyList<LogEntry> entries = CurrentSelection();
        if (entries.Count == 0) return;
        SetClipboard(string.Join(Environment.NewLine, entries.Select(e => e.RawLine)),
            $"{entries.Count:N0} raw line(s) copied");
    }

    [RelayCommand]
    private void CopySelectedMessages()
    {
        IReadOnlyList<LogEntry> entries = CurrentSelection();
        if (entries.Count == 0) return;
        SetClipboard(string.Join(Environment.NewLine, entries.Select(e => e.Message)),
            $"{entries.Count:N0} message(s) copied");
    }

    private IReadOnlyList<LogEntry> CurrentSelection()
        => _selectedEntries.Count > 0
            ? _selectedEntries
            : SelectedEntry is { } single ? [single] : [];

    private void SetClipboard(string text, string successMessage)
    {
        try
        {
            Clipboard.SetText(text);
            Notify(successMessage);
        }
        catch (Exception ex)
        {
            Notify($"Clipboard unavailable: {ex.Message}", isError: true);
        }
    }

    [RelayCommand]
    private void ToggleBookmark(LogEntry? entry)
    {
        if (entry is null) return;

        // The service is the source of truth; the ObservableCollection is a UI mirror that
        // is refreshed from its event and may lag (or be absent in a headless host).
        var existing = _bookmarkService.Bookmarks.FirstOrDefault(b => b.EntryId == entry.Id);
        if (existing is not null) _bookmarkService.Remove(existing.Id);
        else                      _bookmarkService.Add(entry, $"Line {entry.LineNumber}");
        OnPropertyChanged(nameof(IsSelectedEntryBookmarked));
    }

    [RelayCommand]
    private void ToggleBookmarkSelection()
    {
        IReadOnlyList<LogEntry> entries = CurrentSelection();
        if (entries.Count == 0) return;

        bool allBookmarked = entries.All(e => _bookmarkService.IsBookmarked(e.Id));
        foreach (LogEntry entry in entries)
        {
            Bookmark? existing = _bookmarkService.Bookmarks.FirstOrDefault(b => b.EntryId == entry.Id);
            if (allBookmarked)
            {
                if (existing is not null) _bookmarkService.Remove(existing.Id);
            }
            else if (existing is null)
            {
                _bookmarkService.Add(entry, $"Line {entry.LineNumber}");
            }
        }
        OnPropertyChanged(nameof(IsSelectedEntryBookmarked));
    }

    [RelayCommand]
    private void ClearSelection()
    {
        if (_selectedEntries.Count == 0) return;
        _selectedEntries.Clear();
        RaiseSelectionChanged();
        ClearListSelectionRequested?.Invoke();
    }

    [RelayCommand]
    private void PreviousError() => MoveToAdjacentError(-1);

    [RelayCommand]
    private void NextError() => MoveToAdjacentError(1);

    private void MoveToAdjacentError(int direction)
    {
        int count = _lastResult.Count;
        if (count == 0) return;

        int[] indices = _lastResult.Indices;
        int start;
        if (SelectedEntry is { } current)
        {
            int currentOrder = _logService.Store.FindOrderIndex(current.Id);
            int found = currentOrder >= 0 ? Array.BinarySearch(indices, 0, count, currentOrder) : -1;
            if (found >= 0) start = found + direction;
            else
            {
                int insertion = ~found;
                start = direction > 0 ? insertion : insertion - 1;
            }
        }
        else
        {
            start = direction > 0 ? 0 : count - 1;
        }

        for (int i = start; i >= 0 && i < count; i += direction)
        {
            int orderIndex = indices[i];
            ref readonly LogRecord record = ref _logService.Store.RecordAt(orderIndex);
            if (((LogLevel)record.Level).IsAtLeastError())
            {
                JumpToOrderIndex(orderIndex);
                return;
            }
        }
    }

    [RelayCommand]
    private void FocusSourceForEntry(LogEntry? entry)
    {
        var source = FindSourceForEntry(entry);
        if (source is null) return;

        source.IsVisible = true;
        FocusedSource = source;
    }

    [RelayCommand]
    private void HideSourceForEntry(LogEntry? entry)
    {
        var source = FindSourceForEntry(entry);
        if (source is not null) source.IsVisible = false;
    }

    private FileSourceViewModel? FindSourceForEntry(LogEntry? entry)
        => entry is null
            ? null
            : Sources.FirstOrDefault(s =>
                string.Equals(s.FilePath, entry.SourceFile, StringComparison.OrdinalIgnoreCase));

    [RelayCommand]
    private void FilterByCategory(LogEntry? entry)
    {
        if (string.IsNullOrWhiteSpace(entry?.Category)) return;
        FilterText = entry.Category;
    }

    [RelayCommand]
    private void ExcludeCategory(LogEntry? entry)
    {
        if (string.IsNullOrWhiteSpace(entry?.Category)) return;
        FilterText = "!" + entry.Category;
    }

    [RelayCommand]
    private void FocusTimeAroundEntry(LogEntry? entry)
    {
        if (entry?.Timestamp is not { } timestamp) return;
        ApplyTimelineSelection(timestamp.AddSeconds(-30), timestamp.AddSeconds(30));
    }

    [RelayCommand]
    private void ShowDetails(LogEntry? entry)
    {
        if (entry is null) return;
        SelectedEntry = entry;
        PanelLayout.Detail.IsOpen = true;
    }

    [RelayCommand]
    private void JumpToEntry(LogEntry? entry)
    {
        if (entry is not null) JumpToEntryById(entry.Id);
    }

    // ════ BOOKMARKS ══════════════════════════════════════════════════════

    [RelayCommand]
    private void AddBookmark(LogEntry? entry)
    {
        if (entry == null || _bookmarkService.IsBookmarked(entry.Id)) return;
        _bookmarkService.Add(entry, $"Line {entry.LineNumber}");
    }

    [RelayCommand]
    private void RemoveBookmark(Bookmark? bm)
    {
        if (bm == null) return;
        _bookmarkService.Remove(bm.Id);
    }

    [RelayCommand]
    private void JumpToBookmark(Bookmark? bm)
    {
        if (bm != null) JumpToEntryById(bm.EntryId);
    }

    [RelayCommand]
    private void JumpToAnalysisEntry(AnalysisResult? result)
    {
        if (result != null && result.RelatedEntryIds.Count > 0)
            JumpToEntryById(result.RelatedEntryIds[0]);
    }

    /// <summary>The id is a packed RowRef, so this is a lookup rather than a scan.</summary>
    private void JumpToEntryById(long rowRef)
    {
        int orderIndex = _logService.Store.FindOrderIndex(rowRef);
        if (orderIndex >= 0) JumpToOrderIndex(orderIndex);
    }

    private void JumpToOrderIndex(int orderIndex)
    {
        int row = FilteredEntries.RowOfOrderIndex(orderIndex);
        if (row < 0) return;                      // hidden by the current filter

        var entry = FilteredEntries[row];
        SelectedEntry = entry;
        ScrollToEntryRequested?.Invoke(entry);
    }

    // ════ EXPORT ════════════════════════════════════════════════════════

    [RelayCommand]
    private async Task ExportAsync(string formatStr)
    {
        var format = formatStr switch { "csv" => ExportFormat.Csv, "html" => ExportFormat.Html, _ => ExportFormat.Txt };
        var ext    = format switch { ExportFormat.Csv => "csv", ExportFormat.Html => "html", _ => "txt" };
        var filter = format switch { ExportFormat.Csv => "CSV|*.csv", ExportFormat.Html => "HTML|*.html", _ => "Text|*.txt" };

        var dlg = new SaveFileDialog
        {
            Filter = filter + "|All files|*.*",
            FileName = $"export_{DateTime.Now:yyyyMMdd_HHmmss}.{ext}"
        };
        if (dlg.ShowDialog() != true) return;

        await ExportToFileAsync(dlg.FileName, format, selectionOnly: true);
    }

    /// <summary>
    /// Exports the current scope to a path. With an active row selection the selection is
    /// exported, otherwise every filtered row. Public so a host or test can bypass the dialog.
    /// </summary>
    public async Task ExportToFileAsync(string filePath, ExportFormat format, bool selectionOnly = true)
    {
        bool useSelection = selectionOnly && _selectedEntries.Count > 0;
        int count;
        IEnumerable<LogEntry> entries;

        if (useSelection)
        {
            count = _selectedEntries.Count;
            entries = _selectedEntries
                .Select((entry, index) => (entry, index, order: _logService.Store.FindOrderIndex(entry.Id)))
                .OrderBy(x => x.order < 0 ? int.MaxValue : x.order)
                .ThenBy(x => x.index)
                .Select(x => x.entry);
        }
        else
        {
            count = _lastResult.Count;
            var indices = new int[count];
            Array.Copy(_lastResult.Indices, indices, count);
            // Lazy sequence: never materialises the whole selection at once.
            entries = _logService.Store.MaterializeRange(indices);
        }

        ExportMetadata metadata = BuildExportMetadata(useSelection, count);
        IsLoading  = true;
        StatusText = $"Exporting {count:N0} entries…";
        try
        {
            await _exportService.ExportAsync(entries, filePath, format, metadata);
            string done = $"Exported {count:N0} entries to {Path.GetFileName(filePath)}";
            StatusText = done;
            Notify(done);
        }
        catch (Exception ex)
        {
            string message = $"Export failed: {ex.Message}";
            StatusText = message;
            Notify(message, isError: true);
        }
        finally { IsLoading = false; }
    }

    public ExportMetadata BuildExportMetadata(bool isSelection, int exportedCount)
        => new()
        {
            FilterText = string.IsNullOrWhiteSpace(FilterText) ? null : FilterText,
            Severity = SeverityMask == FilterSpec.AllLevels ? "All" : SeveritySummary,
            TimeRange = _activeTimeRanges.Count == 0 ? "All" : TimeRangeSummary,
            FocusedSource = FocusedSource?.DisplayName,
            Sources = Sources.Where(s => s.IsVisible).Select(s => s.DisplayName).ToList(),
            ExportedCount = exportedCount,
            ShownCount = FilteredEntryCount,
            TotalCount = TotalEntryCount,
            IsSelection = isSelection,
        };

    // ════ SESSION ════════════════════════════════════════════════════════

    public void SaveSession()
    {
        _sessionService.Save(new AppSession
        {
            Sources = Sources.Select(s => new SessionSource
                { FilePath = s.FilePath, IsLiveMode = s.IsLiveMode }).ToList(),
            Bookmarks      = Bookmarks.ToList(),
            HighlightRules = HighlightRules.ToList(),
            RecentFiles    = RecentFiles.Select(r => r.FilePath).ToList(),
            UiState = new SessionUiState
            {
                AutoScroll       = AutoScroll,
                IsLightTheme     = IsLightTheme,
                FilterText       = FilterText,
                LevelMask        = FilterSpec.LevelMaskFrom(
                                       ShowTrace, ShowDebug, ShowInfo, ShowWarnings,
                                       ShowErrors, ShowCritical, ShowUnknown),
                ActiveRightPanel = ShowStatisticsPanel ? "Statistics"
                                   : ShowHighlightPanel   ? "Highlight"
                                   : "Analysis",
                Panels           = PanelLayout.ToSession(),
            }
        });
    }

    /// <summary>
    /// Opens files named on the command line, so the application can be registered as the
    /// handler for a log file type. Paths may be relative to wherever it was started from,
    /// which is not the executable's directory once a shell hands the file over.
    /// </summary>
    public async Task OpenCommandLineFilesAsync(IReadOnlyList<string> paths)
    {
        var missing = new List<string>();
        int opened  = 0;

        foreach (string raw in paths)
        {
            string full;
            try { full = Path.GetFullPath(raw); }
            catch (ArgumentException)     { missing.Add(raw); continue; }
            catch (NotSupportedException) { missing.Add(raw); continue; }

            if (!File.Exists(full)) { missing.Add(raw); continue; }

            await LoadFileInternalAsync(full, liveMode: false);
            opened++;
        }

        if (missing.Count > 0)
        {
            string message = $"{opened} file(s) opened — not found: {string.Join(", ", missing.Select(Path.GetFileName))}";
            StatusText = message;
            Notify(message, isError: true);
        }
    }

    /// <param name="reopenSources">
    /// False when files were named on the command line: the window then shows exactly those,
    /// the way opening a file from the shell is expected to behave. Everything else the
    /// session holds — theme, filter, highlight rules, bookmarks — is restored either way.
    /// </param>
    public async Task RestoreSession(bool reopenSources = true)
    {
        try
        {
            var s = _sessionService.Load();
            AutoScroll   = s.UiState.AutoScroll;
            FilterText   = s.UiState.FilterText;
            uint levels  = s.UiState.LevelMask;
            ShowTrace    = (levels & (1u << (int)LogLevel.Trace))    != 0;
            ShowDebug    = (levels & (1u << (int)LogLevel.Debug))    != 0;
            ShowInfo     = (levels & (1u << (int)LogLevel.Info))     != 0;
            ShowWarnings = (levels & (1u << (int)LogLevel.Warning))  != 0;
            ShowErrors   = (levels & (1u << (int)LogLevel.Error))    != 0;
            ShowCritical = (levels & (1u << (int)LogLevel.Critical)) != 0;
            ShowUnknown  = (levels & (1u << (int)LogLevel.Unknown))  != 0;
            IsLightTheme = s.UiState.IsLightTheme;
            PanelLayout.ApplySession(s.UiState.Panels);

            ShowStatisticsPanel = s.UiState.ActiveRightPanel == "Statistics";
            ShowHighlightPanel  = s.UiState.ActiveRightPanel == "Highlight";
            ShowAnalysisPanel   = !ShowStatisticsPanel && !ShowHighlightPanel;

            if (s.Bookmarks.Count > 0) _bookmarkService.LoadFrom(s.Bookmarks);
            foreach (var r in s.HighlightRules) HighlightRules.Add(r);
            _highlightService.SetRules(HighlightRules);
            RestoreRecentFiles(s.RecentFiles ?? []);

            if (!reopenSources) return;

            foreach (var src in s.Sources)
                if (File.Exists(src.FilePath))
                    await LoadFileInternalAsync(src.FilePath, src.IsLiveMode, rememberRecent: false);

            StatusText = s.Sources.Count > 0
                ? $"Session restored — {s.Sources.Count} file(s) reopened"
                : "Ready — open log files to begin";
        }
        catch (Exception ex)
        {
            string message = $"Session restore failed: {ex.Message}";
            StatusText = message;
            Notify(message, isError: true);
        }
    }
}
