using LumeLite.Core.Models;
using LumeLite.Core.Services;
using LumeLite.Core.Storage;

namespace LumeLite.TUI;

/// <summary>Ein Eintrag der Quellenliste, wie ihn die TUI anzeigt.</summary>
public sealed record TuiSourceItem(
    string FilePath,
    string DisplayName,
    string ColorHex,
    string ParserName,
    int SliceIndex,
    int EntryCount,
    bool IsVisible,
    bool IsLive);

/// <summary>Ein Eintrag der Liste „Zuletzt geöffnet“ im Leeren Zustand; <see cref="DisplayName"/> ist der Dateiname.</summary>
public sealed record TuiRecentFile(string FilePath)
{
    public string DisplayName => Path.GetFileName(FilePath);
}

/// <summary>
/// Platzhalterkarte für eine Datei, die gerade indexiert wird. Sie existiert, bevor die echte
/// Quelle im <see cref="LogService"/> liegt, damit das Quellenpanel sofort Fortschritt zeigt.
/// Die Werte sind unveränderlich; jede Fortschrittsmeldung ersetzt den Eintrag als Ganzes.
/// </summary>
public sealed record TuiPendingSource(string FilePath, long BytesRead, long TotalBytes, int EntriesParsed)
{
    public string DisplayName => Path.GetFileName(FilePath);

    /// <summary>Gelesener Anteil in 0..1; 0, solange die Gesamtgröße unbekannt ist.</summary>
    public double ProgressRatio => TotalBytes <= 0
        ? 0
        : Math.Clamp((double)BytesRead / TotalBytes, 0, 1);

    /// <summary>True, solange die Gesamtgröße unbekannt ist — die Karte zeigt dann „Lädt …“ statt einer Prozentzahl.</summary>
    public bool IsIndeterminate => TotalBytes <= 0;
}

/// <summary>
/// Fensterloser Arbeitsbereich der TUI. Er hält den Filterzustand, die aktuelle Auswahl,
/// Suche und Live-Zustand und spricht ausschließlich mit Core-Diensten. Terminal.Gui-Typen
/// kommen hier nicht vor, damit sich das Verhalten ohne Konsole testen lässt.
/// </summary>
public sealed class TuiWorkspace : IDisposable
{
    private static readonly LogLevel[] StatLevels =
    [
        LogLevel.Critical, LogLevel.Error, LogLevel.Warning, LogLevel.Info,
        LogLevel.Debug, LogLevel.Trace, LogLevel.Unknown,
    ];

    /// <summary>Maximale Anzahl Einträge in „Zuletzt geöffnet“.</summary>
    public const int MaxRecentFiles = 5;

    /// <summary>
    /// Eigene Sitzungsdatei der TUI. Sie liegt neben der WPF-<c>session.json</c>, wird aber
    /// nie in sie hineingeschrieben: beide Oberflächen führen ihre Recent Files getrennt.
    /// </summary>
    public static readonly string DefaultSessionFilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "LumeLite", "tui-session.json");

    private readonly LogService _logService;
    private readonly SearchService _searchService;
    private readonly SessionService _sessionService;
    private readonly AppSession _session;
    private readonly HashSet<string> _hiddenSources = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<TuiRecentFile> _recentFiles = [];
    private readonly object _gate = new();

    private List<TuiSourceItem> _sources = [];
    private FilterResult _result = FilterResult.Empty;
    private LogStatistics? _statistics;
    private uint _levelMask = FilterSpec.AllLevels;
    private string _filterText = string.Empty;
    private TimeRange? _activeTimeRange;
    private TimeRange? _pendingTimeRange;
    private int _timelineAnchor = -1;
    private int _timelineCursor = -1;
    private const int DefaultTimelineBucketCount = 120;
    private string _searchQuery = string.Empty;
    private string _statusMessage = "No files loaded.";
    private string? _loadingText;
    private int _activeLoads;
    private int _selectedPosition = -1;
    private TuiPendingSource? _pendingSource;
    private string? _focusedSourcePath;
    private string? _sampleDirectory;
    private int _scrollTop;
    private int _logViewportRows = 10;
    private int _statLevelSelection;
    private int _statsScrollTop;
    private int _statsViewportRows = 10;
    private bool _followTail = true;
    private int _pendingNewCount;
    private string? _selectedSourcePath;

    private CancellationTokenSource? _filterCts;
    private CancellationTokenSource? _searchCts;
    private CancellationTokenSource? _statsCts;
    private CancellationTokenSource? _analysisCts;
    private CancellationTokenSource? _liveCts;
    private int _filterVersion;
    private int _searchVersion;
    private int _statsVersion;
    private int _analysisVersion;
    private Task _filterTask = Task.CompletedTask;
    private Task _searchTask = Task.CompletedTask;
    private Task _statsTask = Task.CompletedTask;
    private Task _analysisTask = Task.CompletedTask;
    private List<TuiAnalysisFinding> _analysisFindings = [];
    private List<TuiAnalysisFinding> _visibleAnalysisFindings = [];
    private TuiAnalysisSeverityFilter _analysisSeverityFilter = TuiAnalysisSeverityFilter.All;
    private int _selectedAnalysisIndex = -1;
    private int _analysisScrollTop;
    private int _analysisViewportRows = 10;
    private bool _isAnalyzing;
    private bool _disposed;

    /// <summary>
    /// Die optionalen Parameter dürfen unbesetzt bleiben (der Container füllt dann die
    /// Vorgaben): <paramref name="sessionService"/> zeigt sonst auf die TUI-Sitzungsdatei,
    /// <paramref name="sampleDirectory"/> wird sonst neben der ausführbaren Datei bzw.
    /// aufsteigend bis zur Repo-Wurzel gesucht. Tests geben beides gezielt vor.
    /// </summary>
    public TuiWorkspace(LogService logService, SearchService searchService,
                        SessionService? sessionService = null, string? sampleDirectory = null)
    {
        _logService = logService;
        _searchService = searchService;
        _sessionService = sessionService ?? new SessionService(DefaultSessionFilePath);
        _sampleDirectory = sampleDirectory;
        _session = _sessionService.Load();
        RestoreRecentFiles(_session.RecentFiles);
        _logService.SourcesChanged += OnSourcesChanged;
        _logService.RecordsAppended += OnRecordsAppended;
        _logService.LoadProgressChanged += OnLoadProgressChanged;
    }

    public event Action? StateChanged;

    public IReadOnlyList<TuiSourceItem> Sources => _sources;
    public FilterResult Result => _result;
    public IReadOnlyList<TimelineBucket> TimelineBuckets => _result.Buckets;
    public LogStatistics? Statistics => _statistics;
    public int TotalCount => _logService.Store.TotalCount;
    public int FilteredCount => _result.Count;
    public uint LevelMask => _levelMask;
    public string FilterText => _filterText;
    public string SearchQuery => _searchQuery;
    public string StatusMessage => _statusMessage;
    public string? LoadingText => _loadingText;
    public bool IsLoading => _activeLoads > 0;
    public bool IsFiltering { get; private set; }
    public bool IsSearching { get; private set; }
    public bool IsStatsComputing { get; private set; }
    public bool IsAnalyzing => _isAnalyzing;
    public IReadOnlyList<TuiAnalysisFinding> AnalysisFindings => _analysisFindings;
    public IReadOnlyList<TuiAnalysisFinding> VisibleAnalysisFindings => _visibleAnalysisFindings;
    public TuiAnalysisSeverityFilter AnalysisSeverityFilter => _analysisSeverityFilter;
    public int SelectedAnalysisIndex => _selectedAnalysisIndex;
    public TuiAnalysisFinding? SelectedAnalysisFinding
        => _selectedAnalysisIndex >= 0 && _selectedAnalysisIndex < _visibleAnalysisFindings.Count
            ? _visibleAnalysisFindings[_selectedAnalysisIndex]
            : null;
    public int AnalysisScrollTop => _analysisScrollTop;
    public int AnalysisViewportRows => _analysisViewportRows;
    public bool FollowTail => _followTail;
    public int PendingNewCount => _pendingNewCount;
    public string? SelectedSourcePath => _selectedSourcePath;
    public int SelectedPosition => _selectedPosition;
    public int ScrollTop => _scrollTop;
    public int LogViewportRows => _logViewportRows;
    public long ActiveTimeRangeStart => _activeTimeRange?.StartUtcTicks ?? 0;
    public long ActiveTimeRangeEnd => _activeTimeRange?.EndUtcTicks ?? 0;
    public bool HasActiveTimeRange => _activeTimeRange.HasValue;
    public bool HasPendingTimeSelection => _timelineAnchor >= 0 && _timelineCursor >= 0;
    public int PendingTimeRangeStart => PendingStartBucket();
    public int PendingTimeRangeEnd => PendingEndBucket();
    public int TimelineAnchor => _timelineAnchor;
    public int TimelineCursor => _timelineCursor;
    public int StatLevelSelection => _statLevelSelection;
    public int StatsScrollTop => _statsScrollTop;
    public int StatsViewportRows => _statsViewportRows;
    public IReadOnlyList<LogLevel> SelectableLevels => StatLevels;

    /// <summary>„Zuletzt geöffnet“, neueste zuerst, höchstens <see cref="MaxRecentFiles"/> Einträge.</summary>
    public IReadOnlyList<TuiRecentFile> RecentFiles => _recentFiles;
    public string SessionFilePath => _sessionService.SessionFilePath;

    /// <summary>Verzeichnis der Beispiellogs, oder null, wenn keines gefunden wurde.</summary>
    public string? SampleLogDirectory => _sampleDirectory ??= FindSampleDirectory();

    /// <summary>Die gerade indexierte Datei als Platzhalterkarte; null, wenn nichts lädt.</summary>
    public TuiPendingSource? PendingSource => _pendingSource;

    public string? FocusedSourcePath => _focusedSourcePath;
    public bool HasSourceFocus => _focusedSourcePath is not null;
    public string FocusedSourceDisplayName => FocusedSourceItem?.DisplayName ?? string.Empty;

    private TuiSourceItem? FocusedSourceItem
        => _sources.FirstOrDefault(s => SamePath(s.FilePath, _focusedSourcePath));

    public int SearchMatchCount => _searchService.TotalMatchCount;
    public int SearchCurrentNumber => _searchService.CurrentIndex >= 0 ? _searchService.CurrentIndex + 1 : 0;
    public bool SearchMatchesTruncated => _searchService.MatchesTruncated;
    public int SearchCollectedMatches => _searchService.MatchCount;

    public bool IsLevelVisible(LogLevel level) => (_levelMask & (1u << (int)level)) != 0;

    /// <summary>Allows a plugin host or startup diagnostic to surface a status message.</summary>
    public void SetStatusMessage(string text)
    {
        _statusMessage = text;
        RaiseStateChanged();
    }

    public int SelectedOrderIndex
    {
        get
        {
            int[] indices = _result.Indices;
            int pos = _selectedPosition;
            return pos >= 0 && pos < indices.Length ? indices[pos] : -1;
        }
    }

    public LogEntry? SelectedEntry
    {
        get
        {
            int orderIndex = SelectedOrderIndex;
            return orderIndex >= 0 ? _logService.Store.MaterializeAt(orderIndex) : null;
        }
    }

    public LogEntry? EntryAtPosition(int position)
    {
        int[] indices = _result.Indices;
        if (position < 0 || position >= indices.Length) return null;
        return _logService.Store.MaterializeAt(indices[position]);
    }

    public string FormatBucketTime(int bucketIndex)
    {
        TimelineBucket[] buckets = _result.Buckets;
        if (bucketIndex < 0 || bucketIndex >= buckets.Length) return "—";
        return FormatUtcTicks(buckets[bucketIndex].StartUtcTicks);
    }

    public static string FormatUtcTicks(long utcTicks)
        => new DateTime(utcTicks, DateTimeKind.Utc).ToLocalTime().ToString("dd.MM. HH:mm:ss");

    // ── Laden und Quellen ────────────────────────────────────────────────────────────────

    public async Task LoadFilesAsync(IEnumerable<string> paths)
    {
        var files = paths.Where(p => !string.IsNullOrWhiteSpace(p)).Select(Path.GetFullPath).ToList();
        if (files.Count == 0) return;

        _activeLoads++;
        try
        {
            foreach (string path in files)
            {
                if (!File.Exists(path))
                {
                    _statusMessage = $"File not found: {path}";
                    RaiseStateChanged();
                    continue;
                }

                _loadingText = $"Loading {Path.GetFileName(path)} …";
                // Vor dem await, damit die Karte erscheint, bevor das Indexieren überhaupt beginnt.
                BeginPendingSource(path);
                try
                {
                    int loaded = await _logService.LoadFileAsync(path).ConfigureAwait(false);
                    _statusMessage = loaded > 0
                        ? $"{Path.GetFileName(path)}: {loaded:N0} entries loaded."
                        : $"{Path.GetFileName(path)}: already loaded.";
                    RememberRecentFile(path);
                }
                catch (Exception ex)
                {
                    _statusMessage = $"{Path.GetFileName(path)}: {ex.Message}";
                }
                ClearPendingSource(path);
                RaiseStateChanged();
            }
        }
        finally
        {
            _activeLoads--;
            if (_activeLoads == 0)
            {
                _loadingText = null;
                ClearPendingSource();
            }
            RefreshSources();
            if (_sources.Count == 0 && string.IsNullOrEmpty(_statusMessage))
                _statusMessage = "No files loaded.";
            RaiseStateChanged();
        }
    }

    /// <summary>Öffnet einen Eintrag aus „Zuletzt geöffnet“; ein gelöschter Pfad verschwindet aus der Liste.</summary>
    public async Task LoadRecentFileAsync(string path)
    {
        if (!File.Exists(path))
        {
            RemoveRecentFile(path);
            _statusMessage = $"File not found: {path}";
            RaiseStateChanged();
            return;
        }

        await LoadFilesAsync([path]).ConfigureAwait(false);
    }

    /// <summary>
    /// Lädt die Beispiellogs (<c>sample-*</c> mit Endung <c>.log</c> oder <c>.json</c>, sortiert).
    /// Fehlen sie, gibt es eine Statusmeldung statt einer Ausnahme.
    /// </summary>
    public async Task LoadSampleLogsAsync()
    {
        string[] files = SampleLogDirectory is string directory ? EnumerateSampleLogs(directory) : [];
        if (files.Length == 0)
        {
            _statusMessage = "No sample logs found.";
            RaiseStateChanged();
            return;
        }

        await LoadFilesAsync(files).ConfigureAwait(false);
    }

    /// <summary>Nimmt eine vorhandene Datei vorne in „Zuletzt geöffnet“ auf und verschiebt sie dorthin, falls schon enthalten.</summary>
    public void RememberRecentFile(string path)
    {
        if (TryNormalizeExistingFile(path) is not string full) return;

        // Wie bei den Quellen wird die Liste als Ganzes ersetzt statt verändert: Die Ansicht liest
        // sie ohne Sperre, der Tausch des Verweises ist dagegen atomar.
        IReadOnlyList<TuiRecentFile> current = _recentFiles;
        var updated = new List<TuiRecentFile>(current.Count + 1) { new TuiRecentFile(full) };
        foreach (TuiRecentFile recent in current)
            if (!SamePath(recent.FilePath, full)) updated.Add(recent);
        TrimRecentFiles(updated);
        _recentFiles = updated;
        RaiseStateChanged();
    }

    /// <summary>Übernimmt die Liste aus der Sitzungsdatei; fehlende und doppelte Pfade entfallen.</summary>
    public void RestoreRecentFiles(IEnumerable<string> paths)
    {
        var restored = new List<TuiRecentFile>();
        foreach (string path in paths)
        {
            if (restored.Count >= MaxRecentFiles) break;
            if (TryNormalizeExistingFile(path) is not string full) continue;
            if (restored.Any(r => SamePath(r.FilePath, full))) continue;
            restored.Add(new TuiRecentFile(full));
        }
        _recentFiles = restored;
        RaiseStateChanged();
    }

    /// <summary>Schreibt die Recent Files in die TUI-Sitzungsdatei. Fehler dort sind nicht kritisch.</summary>
    public void SaveSession()
    {
        _session.RecentFiles = _recentFiles.Select(r => r.FilePath).ToList();
        _sessionService.Save(_session);
    }

    private void RemoveRecentFile(string path)
    {
        IReadOnlyList<TuiRecentFile> remaining = _recentFiles.Where(r => !SamePath(r.FilePath, path)).ToArray();
        if (remaining.Count == _recentFiles.Count) return;

        _recentFiles = remaining;
        RaiseStateChanged();
    }

    private static void TrimRecentFiles(List<TuiRecentFile> files)
    {
        while (files.Count > MaxRecentFiles)
            files.RemoveAt(files.Count - 1);
    }

    /// <summary>Vollständiger Pfad einer vorhandenen Datei, sonst null (auch bei ungültigen Pfaden).</summary>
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

    /// <summary>Beispiellogs: <c>sample-*</c> mit Endung <c>.log</c> oder <c>.json</c>, sortiert nach Name.</summary>
    private static string[] EnumerateSampleLogs(string directory)
    {
        try
        {
            if (!Directory.Exists(directory)) return [];
            return Directory.EnumerateFiles(directory, "sample-*.*")
                .Where(f => Path.GetExtension(f).Equals(".log", StringComparison.OrdinalIgnoreCase)
                            || Path.GetExtension(f).Equals(".json", StringComparison.OrdinalIgnoreCase))
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>
    /// Sucht das Beispiellog-Verzeichnis: neben der ausführbaren Datei, sonst aufsteigend bis
    /// zur Repo-Wurzel. Ein Verzeichnis ohne passende Dateien zählt nicht, damit ein
    /// gleichnamiger Ordner weiter oben nicht greift.
    /// </summary>
    private static string? FindSampleDirectory()
    {
        for (DirectoryInfo? dir = new(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            string candidate = Path.Combine(dir.FullName, "samples");
            if (EnumerateSampleLogs(candidate).Length > 0) return candidate;
            if (File.Exists(Path.Combine(dir.FullName, "LumeLite.slnx"))) break;
        }
        return null;
    }

    // ── Ladeplatzhalter ──────────────────────────────────────────────────────────────────

    /// <summary>Zeigt die Karte für <paramref name="path"/> sofort, noch ohne Fortschritt.</summary>
    internal void BeginPendingSource(string path)
    {
        _pendingSource = new TuiPendingSource(path, 0, 0, 0);
        RaiseStateChanged();
    }

    /// <summary>Übernimmt eine Fortschrittsmeldung auf die aktuelle Karte, wenn sie zu deren Datei gehört.</summary>
    internal void ApplyPendingProgress(LoadProgress progress)
    {
        if (_pendingSource is not TuiPendingSource pending) return;
        // Eine parallel laufende andere Datei darf ihre Meldungen nicht auf diese Karte schreiben.
        if (!string.IsNullOrEmpty(progress.FileName) && !SamePath(pending.DisplayName, progress.FileName)) return;

        _pendingSource = pending with
        {
            BytesRead = progress.BytesRead,
            TotalBytes = progress.TotalBytes,
            EntriesParsed = progress.EntriesParsed,
        };
        RaiseStateChanged();
    }

    /// <summary>Entfernt die Karte; folgen keine Meldungen mehr, ist der Ladezustand beendet.</summary>
    internal void ClearPendingSource()
    {
        if (_pendingSource is null) return;
        _pendingSource = null;
        RaiseStateChanged();
    }

    private void ClearPendingSource(string path)
    {
        if (_pendingSource is null || !SamePath(_pendingSource.FilePath, path)) return;
        ClearPendingSource();
    }

    public void SetSelectedSource(string path)
    {
        if (_sources.Any(s => string.Equals(s.FilePath, path, StringComparison.OrdinalIgnoreCase)))
        {
            _selectedSourcePath = path;
            RaiseStateChanged();
        }
    }

    public void MoveSourceSelection(int delta)
    {
        if (_sources.Count == 0) return;
        int index = _sources.FindIndex(s => SamePath(s.FilePath, _selectedSourcePath));
        index = Math.Clamp(index + delta, 0, _sources.Count - 1);
        _selectedSourcePath = _sources[index].FilePath;
        RaiseStateChanged();
    }

    public void ToggleLive(string path)
    {
        TuiSourceItem? source = _sources.FirstOrDefault(s => SamePath(s.FilePath, path));
        if (source == null) return;
        bool enable = !source.IsLive;
        _logService.ToggleLiveMode(source.FilePath, enable);
        _statusMessage = enable
            ? $"{source.DisplayName}: live mode on."
            : $"{source.DisplayName}: live mode off.";
        RefreshSources();
        RaiseStateChanged();
    }

    public async Task ToggleSourceVisibilityAsync(string path)
    {
        TuiSourceItem? source = _sources.FirstOrDefault(s => SamePath(s.FilePath, path));
        if (source == null) return;
        if (!_hiddenSources.Remove(source.FilePath))
            _hiddenSources.Add(source.FilePath);
        _statusMessage = IsSourceVisible(source.FilePath)
            ? $"{source.DisplayName}: visible."
            : $"{source.DisplayName}: hidden.";
        // Eine ausgeblendete Quelle darf keinen Fokus halten: Sie würde alle übrigen Zeilen dimmen und selbst nichts zeigen.
        if (!IsSourceVisible(source.FilePath)) ClearSourceFocus(source.FilePath);
        RefreshSources();
        await ApplyFilterAsync().ConfigureAwait(false);
    }

    public async Task ShowOnlySourceAsync(string path)
    {
        TuiSourceItem? source = _sources.FirstOrDefault(s => SamePath(s.FilePath, path));
        if (source == null) return;

        bool allOthersHidden = !IsSourceVisible(source.FilePath)
            ? false
            : _sources.Where(s => !SamePath(s.FilePath, source.FilePath)).All(s => !IsSourceVisible(s.FilePath));
        if (allOthersHidden)
        {
            _hiddenSources.Clear();
            _statusMessage = "All sources visible.";
        }
        else
        {
            _hiddenSources.Clear();
            // Außer der gezeigten Quelle wird alles ausgeblendet — eine fokussierte verliert damit ihren Fokus.
            foreach (TuiSourceItem other in _sources)
            {
                if (SamePath(other.FilePath, source.FilePath)) continue;
                _hiddenSources.Add(other.FilePath);
                ClearSourceFocus(other.FilePath);
            }
            _statusMessage = $"Only {source.DisplayName} visible.";
        }

        RefreshSources();
        await ApplyFilterAsync().ConfigureAwait(false);
    }

    public void RemoveSource(string path)
    {
        TuiSourceItem? source = _sources.FirstOrDefault(s => SamePath(s.FilePath, path));
        if (source == null) return;

        // LogService disposes the slice synchronously. The previous filter result still points
        // at its rows, so invalidate it before the view can redraw and materialize a closed
        // slice. OnSourcesChanged starts a fresh pass immediately afterwards.
        lock (_gate)
        {
            _filterCts?.Cancel();
            _searchCts?.Cancel();
        }
        _filterVersion++;
        _searchVersion++;
        _result = FilterResult.Empty;
        _selectedPosition = -1;
        _scrollTop = 0;
        _timelineAnchor = -1;
        _timelineCursor = -1;
        _pendingTimeRange = null;
        _followTail = true;
        _pendingNewCount = 0;
        _searchService.Clear();
        IsFiltering = false;
        IsSearching = false;

        _hiddenSources.Remove(source.FilePath);
        ClearSourceFocus(source.FilePath);
        _logService.RemoveSource(source.FilePath);
        _statusMessage = $"{source.DisplayName} closed.";
        RefreshSources();
        RaiseStateChanged();
    }

    private bool IsSourceVisible(string path) => !_hiddenSources.Contains(path);

    // ── Quellenfokus ─────────────────────────────────────────────────────────────────────
    // Fokus ist keine Sichtbarkeit: Es wird keine Zeile entfernt, die übrigen Quellen werden
    // nur zurückgesetzt gezeichnet. Deshalb fasst der Fokus nie die Sichtbarkeitsmaske an.

    /// <summary>
    /// Setzt den Fokus auf eine sichtbare Quelle oder hebt ihn auf, wenn sie bereits fokussiert
    /// ist. Eine unbekannte oder ausgeblendete Quelle wird abgelehnt; bei einer ausgeblendeten
    /// gäbe es eine Statusmeldung, denn der Nutzer hat aktiv gehandelt.
    /// </summary>
    public async Task ToggleSourceFocusAsync(string path)
    {
        TuiSourceItem? source = _sources.FirstOrDefault(s => SamePath(s.FilePath, path));
        if (source == null) return;

        if (_focusedSourcePath is not null && SamePath(_focusedSourcePath, source.FilePath))
        {
            await ClearSourceFocusAsync().ConfigureAwait(false);
            return;
        }

        if (!source.IsVisible)
        {
            _statusMessage = $"{source.DisplayName} is hidden and cannot be focused.";
            RaiseStateChanged();
            return;
        }

        _focusedSourcePath = source.FilePath;
        _statusMessage = $"Focus: {source.DisplayName}.";
        await ApplyFilterAsync().ConfigureAwait(false);
    }

    /// <summary>Hebt den Quellenfokus auf (Esc, Chip, „Alle Filter löschen“).</summary>
    public async Task ClearSourceFocusAsync()
    {
        if (_focusedSourcePath is null) return;
        _focusedSourcePath = null;
        _statusMessage = "Source focus cleared.";
        await ApplyFilterAsync().ConfigureAwait(false);
    }

    /// <summary>Lässt der Fokus die Quelle <paramref name="path"/> fallen, ohne selbst zu filtern.</summary>
    private void ClearSourceFocus(string path)
    {
        if (_focusedSourcePath is not null && SamePath(_focusedSourcePath, path)) _focusedSourcePath = null;
    }

    // ── Filter ──────────────────────────────────────────────────────────────────────────

    public async Task SetFilterTextAsync(string text)
    {
        _filterText = text.Trim();
        _statusMessage = string.IsNullOrEmpty(_filterText) ? "Filter cleared." : $"Filter: {_filterText}";
        await ApplyFilterAsync().ConfigureAwait(false);
    }

    public async Task ToggleLevelAsync(LogLevel level)
    {
        _levelMask ^= 1u << (int)level;
        if (_levelMask == 0) _levelMask = 1u << (int)level; // never hide every level
        _statusMessage = IsLevelVisible(level)
            ? $"{level}: on."
            : $"{level}: off.";
        await ApplyFilterAsync().ConfigureAwait(false);
    }

    public async Task ClearAllFiltersAsync()
    {
        _filterText = string.Empty;
        _levelMask = FilterSpec.AllLevels;
        _hiddenSources.Clear();
        _focusedSourcePath = null;
        _activeTimeRange = null;
        _pendingTimeRange = null;
        _timelineAnchor = -1;
        _statusMessage = "All filters cleared.";
        RefreshSources();
        await ApplyFilterAsync().ConfigureAwait(false);
    }

    public Task ClearTimeFilterAsync()
    {
        _activeTimeRange = null;
        _pendingTimeRange = null;
        _timelineAnchor = -1;
        _statusMessage = "Time filter cleared.";
        return ApplyFilterAsync();
    }

    public Task ApplyFilterAsync()
    {
        if (_disposed) return Task.CompletedTask;

        // Snapshot before the background scan so later input cannot change this run's meaning.
        FilterSpec spec = BuildFilterSpec();
        int oldOrderIndex = SelectedOrderIndex;
        bool follow = _followTail;
        LogStore store = _logService.Store;

        CancellationTokenSource cts;
        lock (_gate)
        {
            _filterCts?.Cancel();
            _filterCts?.Dispose();
            cts = new CancellationTokenSource();
            _filterCts = cts;
        }
        int version = ++_filterVersion;
        IsFiltering = true;
        RaiseStateChanged();

        Task task = RunFilterAsync(store, spec, version, oldOrderIndex, follow, cts.Token);
        _filterTask = task;
        return task;
    }

    private async Task RunFilterAsync(LogStore store, FilterSpec spec, int version,
                                      int oldOrderIndex, bool follow, CancellationToken ct)
    {
        try
        {
            FilterResult result = await Task.Run(() => FilterEngine.Apply(store, spec, ct), ct).ConfigureAwait(false);
            if (version != _filterVersion || _disposed) return;

            ApplyFilterResult(result, oldOrderIndex, follow);
            if (!string.IsNullOrEmpty(_searchQuery))
                _searchTask = RunSearchAsync(_searchQuery, version, CancellationToken.None);
        }
        catch (OperationCanceledException)
        {
            // A newer filter run superseded this one.
        }
        catch (Exception ex)
        {
            if (version == _filterVersion) _statusMessage = $"Filter failed: {ex.Message}";
        }
        finally
        {
            if (version == _filterVersion && !_disposed)
            {
                IsFiltering = false;
                RaiseStateChanged();
            }
        }
    }

    private void ApplyFilterResult(FilterResult result, int oldOrderIndex, bool follow)
    {
        _result = result;
        TimelineBucket[] buckets = result.Buckets;
        if (buckets.Length == 0)
        {
            _timelineCursor = -1;
            _timelineAnchor = -1;
            _pendingTimeRange = null;
        }
        else
        {
            _timelineCursor = Math.Clamp(_timelineCursor < 0 ? buckets.Length - 1 : _timelineCursor, 0, buckets.Length - 1);
            _timelineAnchor = ClampBucket(_timelineAnchor, buckets.Length);
        }
        UpdatePendingTimeRange();

        if (result.Count == 0)
        {
            _selectedPosition = -1;
            _scrollTop = 0;
            return;
        }

        int position;
        if (follow)
        {
            position = result.Count - 1;
            _pendingNewCount = 0;
        }
        else if (oldOrderIndex >= 0)
        {
            int found = Array.BinarySearch(result.Indices, oldOrderIndex);
            position = found >= 0 ? found : Math.Clamp(~found, 0, result.Count - 1);
        }
        else
        {
            position = 0;
        }

        _selectedPosition = Math.Clamp(position, 0, result.Count - 1);
        EnsureSelectionVisible();
    }

    private FilterSpec BuildFilterSpec()
    {
        var spec = new FilterSpec
        {
            LevelMask = _levelMask,
            TimelineBucketCount = DefaultTimelineBucketCount,
            VisibleSliceMask = ulong.MaxValue,
            // Der Fokus liegt außerhalb der Sichtbarkeitsmaske: Er darf keine Zeile entfernen.
            FocusedSliceIndex = FocusedSourceItem?.SliceIndex ?? -1,
        };
        spec.SetFilterText(_filterText);

        foreach (TuiSourceItem source in _sources)
        {
            if (!_hiddenSources.Contains(source.FilePath)) continue;
            if (source.SliceIndex >= 0 && source.SliceIndex < 64)
                spec.VisibleSliceMask &= ~(1UL << source.SliceIndex);
        }

        if (_activeTimeRange is TimeRange range)
            spec.TimeRanges.Add(range);
        return spec;
    }

    // ── Auswahl und Scrollen im Protokoll ───────────────────────────────────────────────

    public void SetLogViewportRows(int rows)
    {
        _logViewportRows = Math.Max(1, rows);
        EnsureSelectionVisible();
    }

    public void MoveSelection(int delta)
    {
        if (_result.Count == 0) return;
        int target = _selectedPosition < 0
            ? (delta >= 0 ? 0 : _result.Count - 1)
            : Math.Clamp(_selectedPosition + delta, 0, _result.Count - 1);
        SetSelectedPosition(target, resumeFollow: false);
    }

    public void SelectPosition(int position)
    {
        if (_result.Count == 0) return;
        SetSelectedPosition(position, resumeFollow: false);
    }

    public void GoToStart()
    {
        if (_result.Count == 0) return;
        SetSelectedPosition(0, resumeFollow: false);
    }

    public void GoToEnd()
    {
        if (_result.Count == 0) return;
        SetSelectedPosition(_result.Count - 1, resumeFollow: true);
    }

    private void SetSelectedPosition(int position, bool resumeFollow)
    {
        _selectedPosition = Math.Clamp(position, 0, Math.Max(0, _result.Count - 1));
        _followTail = resumeFollow;
        if (resumeFollow) _pendingNewCount = 0;
        EnsureSelectionVisible();
        RaiseStateChanged();
    }

    private void EnsureSelectionVisible()
    {
        int rows = Math.Max(1, _logViewportRows);
        if (_selectedPosition < 0)
        {
            _scrollTop = 0;
            return;
        }
        if (_selectedPosition < _scrollTop) _scrollTop = _selectedPosition;
        if (_selectedPosition >= _scrollTop + rows) _scrollTop = _selectedPosition - rows + 1;
        int maxTop = Math.Max(0, _result.Count - rows);
        _scrollTop = Math.Clamp(_scrollTop, 0, maxTop);
    }

    // ── Suche ───────────────────────────────────────────────────────────────────────────

    public Task SetSearchAsync(string query)
    {
        if (_disposed) return Task.CompletedTask;
        _searchQuery = query.Trim();
        if (string.IsNullOrEmpty(_searchQuery))
        {
            _searchCts?.Cancel();
            _searchVersion++;
            _searchService.Clear();
            IsSearching = false;
            _statusMessage = "Search cleared.";
            RaiseStateChanged();
            return Task.CompletedTask;
        }

        _statusMessage = $"Search: {_searchQuery}";
        _searchTask = RunSearchAsync(_searchQuery, _filterVersion, CancellationToken.None);
        return _searchTask;
    }

    public Task RestartSearchAsync() => string.IsNullOrEmpty(_searchQuery)
        ? Task.CompletedTask
        : (_searchTask = RunSearchAsync(_searchQuery, _filterVersion, CancellationToken.None));

    private async Task RunSearchAsync(string pattern, int filterVersion, CancellationToken _)
    {
        CancellationTokenSource cts;
        lock (_gate)
        {
            _searchCts?.Cancel();
            _searchCts?.Dispose();
            cts = new CancellationTokenSource();
            _searchCts = cts;
        }
        int version = ++_searchVersion;
        int[] indices = _result.Indices;
        LogStore store = _logService.Store;
        IsSearching = true;
        RaiseStateChanged();

        try
        {
            await Task.Run(() => _searchService.Search(store, indices, pattern, false, cts.Token), cts.Token)
                .ConfigureAwait(false);
            if (version != _searchVersion || filterVersion != _filterVersion || _disposed) return;

            SearchMatch? first = _searchService.Current;
            if (first is SearchMatch match)
            {
                int position = Array.BinarySearch(indices, match.OrderIndex);
                if (position >= 0)
                {
                    _selectedPosition = position;
                    _followTail = false;
                    EnsureSelectionVisible();
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Superseded by a newer search or filter pass.
        }
        catch (Exception ex)
        {
            if (version == _searchVersion) _statusMessage = $"Search failed: {ex.Message}";
        }
        finally
        {
            if (version == _searchVersion && !_disposed)
            {
                IsSearching = false;
                RaiseStateChanged();
            }
        }
    }

    public void SearchNext() => MoveSearch(+1);

    public void SearchPrevious() => MoveSearch(-1);

    private void MoveSearch(int direction)
    {
        if (_searchService.MatchCount == 0) return;
        SearchMatch? match = direction > 0 ? _searchService.Next() : _searchService.Previous();
        if (match is not SearchMatch m) return;
        int position = Array.BinarySearch(_result.Indices, m.OrderIndex);
        if (position < 0) return;
        SetSelectedPosition(position, resumeFollow: false);
    }

    public void ClearSearch()
    {
        _searchCts?.Cancel();
        _searchVersion++;
        _searchService.Clear();
        _searchQuery = string.Empty;
        IsSearching = false;
        _statusMessage = "Search cleared.";
        RaiseStateChanged();
    }

    // ── Zeitachse ───────────────────────────────────────────────────────────────────────

    private int PendingStartBucket()
    {
        if (!HasPendingTimeSelection) return -1;
        return Math.Min(_timelineAnchor, _timelineCursor);
    }

    private int PendingEndBucket()
    {
        if (!HasPendingTimeSelection) return -1;
        return Math.Max(_timelineAnchor, _timelineCursor);
    }

    public void MoveTimelineCursor(int delta, bool extendSelection)
    {
        TimelineBucket[] buckets = _result.Buckets;
        if (buckets.Length == 0) return;

        if (_timelineCursor < 0) _timelineCursor = buckets.Length - 1;
        int old = _timelineCursor;
        int next = Math.Clamp(_timelineCursor + delta, 0, buckets.Length - 1);

        if (extendSelection)
        {
            if (_timelineAnchor < 0) _timelineAnchor = _timelineCursor;
            _timelineCursor = next;
            UpdatePendingTimeRange();
            RaiseStateChanged();
            return;
        }

        _timelineCursor = next;
        _timelineAnchor = -1;
        _pendingTimeRange = null;
        if (next != old) JumpToBucket(next);
        else RaiseStateChanged();
    }

    public void ClickTimelineBucket(int bucketIndex, bool extendSelection)
    {
        TimelineBucket[] buckets = _result.Buckets;
        if (buckets.Length == 0) return;
        bucketIndex = Math.Clamp(bucketIndex, 0, buckets.Length - 1);
        if (extendSelection)
        {
            if (_timelineAnchor < 0) _timelineAnchor = _timelineCursor >= 0 ? _timelineCursor : bucketIndex;
            _timelineCursor = bucketIndex;
            UpdatePendingTimeRange();
            RaiseStateChanged();
            return;
        }
        _timelineCursor = bucketIndex;
        _timelineAnchor = -1;
        _pendingTimeRange = null;
        JumpToBucket(bucketIndex);
    }

    private void UpdatePendingTimeRange()
    {
        TimelineBucket[] buckets = _result.Buckets;
        int start = PendingStartBucket();
        int end = PendingEndBucket();
        _pendingTimeRange = start >= 0 && end >= 0 && start < buckets.Length && end < buckets.Length
            ? new TimeRange(buckets[start].StartUtcTicks, buckets[end].EndUtcTicks)
            : null;
    }

    private void JumpToBucket(int bucketIndex)
    {
        TimelineBucket[] buckets = _result.Buckets;
        if (bucketIndex < 0 || bucketIndex >= buckets.Length || _result.Count == 0)
        {
            RaiseStateChanged();
            return;
        }

        int targetOrderIndex = _logService.Store.LowerBound(buckets[bucketIndex].StartUtcTicks);
        int position = Array.BinarySearch(_result.Indices, targetOrderIndex);
        position = position >= 0 ? position : Math.Clamp(~position, 0, _result.Count - 1);
        _selectedPosition = position;
        _followTail = false;
        EnsureSelectionVisible();
        RaiseStateChanged();
    }

    public async Task ApplyTimelineSelectionAsync()
    {
        UpdatePendingTimeRange();
        if (_pendingTimeRange is not TimeRange range)
        {
            _statusMessage = "No time range selected.";
            RaiseStateChanged();
            return;
        }

        _activeTimeRange = range;
        _pendingTimeRange = null;
        _timelineAnchor = -1;
        _statusMessage = $"Time filter: {FormatUtcTicks(range.StartUtcTicks)}–{FormatUtcTicks(range.EndUtcTicks)}";
        await ApplyFilterAsync().ConfigureAwait(false);
    }

    public async Task CancelTimelineSelectionOrClearFilterAsync()
    {
        if (HasPendingTimeSelection)
        {
            _timelineAnchor = -1;
            _pendingTimeRange = null;
            _statusMessage = "Time selection discarded.";
            RaiseStateChanged();
            return;
        }
        if (_activeTimeRange.HasValue)
        {
            await ClearTimeFilterAsync().ConfigureAwait(false);
        }
    }

    // ── Statistik ───────────────────────────────────────────────────────────────────────

    public void MoveStatLevelSelection(int delta)
    {
        _statLevelSelection = Math.Clamp(_statLevelSelection + delta, 0, StatLevels.Length - 1);
        RaiseStateChanged();
    }

    public Task ToggleSelectedLevelAsync() => ToggleLevelAsync(StatLevels[_statLevelSelection]);

    public void SelectStatLevel(int index)
    {
        _statLevelSelection = Math.Clamp(index, 0, StatLevels.Length - 1);
        RaiseStateChanged();
    }

    public void ScrollStats(int delta)
    {
        _statsScrollTop = Math.Max(0, _statsScrollTop + delta);
        RaiseStateChanged();
    }

    public void SetStatsScrollTop(int value)
    {
        int clamped = Math.Max(0, value);
        if (clamped == _statsScrollTop) return;
        _statsScrollTop = clamped;
        RaiseStateChanged();
    }

    public void SetStatsViewportRows(int rows)
    {
        _statsViewportRows = Math.Max(1, rows);
        if (_statsScrollTop > _statsViewportRows * 4) _statsScrollTop = 0;
    }

    public void RefreshStatistics()
    {
        if (_disposed) return;

        IReadOnlyList<LogSource> sources = _logService.GetSources();
        LogStore store = _logService.Store;
        CancellationTokenSource cts;
        lock (_gate)
        {
            _statsCts?.Cancel();
            _statsCts?.Dispose();
            cts = new CancellationTokenSource();
            _statsCts = cts;
        }
        int version = ++_statsVersion;
        IsStatsComputing = true;
        RaiseStateChanged();
        _statsTask = RunStatsAsync(store, sources, version, cts.Token);
    }

    private async Task RunStatsAsync(LogStore store, IReadOnlyList<LogSource> sources, int version, CancellationToken ct)
    {
        try
        {
            LogStatistics stats = await Task.Run(
                () => StatisticsService.Compute(new LogScanContext(store), sources), ct).ConfigureAwait(false);
            if (version != _statsVersion || _disposed) return;
            _statistics = stats;
        }
        catch (OperationCanceledException)
        {
            // New sources or new lines made this snapshot obsolete.
        }
        catch (Exception ex)
        {
            if (version == _statsVersion) _statusMessage = $"Statistics failed: {ex.Message}";
        }
        finally
        {
            if (version == _statsVersion && !_disposed)
            {
                IsStatsComputing = false;
                RaiseStateChanged();
            }
        }
    }

    // ── Analyse ────────────────────────────────────────────────────────────────────────

    public void MoveAnalysisSelection(int delta)
    {
        if (_visibleAnalysisFindings.Count == 0) return;
        int target = _selectedAnalysisIndex < 0
            ? (delta >= 0 ? 0 : _visibleAnalysisFindings.Count - 1)
            : Math.Clamp(_selectedAnalysisIndex + delta, 0, _visibleAnalysisFindings.Count - 1);
        SelectAnalysisIndex(target);
    }

    public void SelectAnalysisIndex(int index)
    {
        if (_visibleAnalysisFindings.Count == 0)
        {
            _selectedAnalysisIndex = -1;
            return;
        }
        _selectedAnalysisIndex = Math.Clamp(index, 0, _visibleAnalysisFindings.Count - 1);
        EnsureAnalysisSelectionVisible();
        RaiseStateChanged();
    }

    public void GoToAnalysisStart() => SelectAnalysisIndex(0);

    public void GoToAnalysisEnd() => SelectAnalysisIndex(_visibleAnalysisFindings.Count - 1);

    public void SetAnalysisViewportRows(int rows)
    {
        _analysisViewportRows = Math.Max(1, rows);
        EnsureAnalysisSelectionVisible();
    }

    public void CycleAnalysisSeverityFilter()
    {
        TuiAnalysisSeverityFilter next = _analysisSeverityFilter switch
        {
            TuiAnalysisSeverityFilter.All => TuiAnalysisSeverityFilter.Critical,
            TuiAnalysisSeverityFilter.Critical => TuiAnalysisSeverityFilter.Warning,
            _ => TuiAnalysisSeverityFilter.All,
        };
        SetAnalysisSeverityFilter(next);
    }

    public void SetAnalysisSeverityFilter(TuiAnalysisSeverityFilter filter)
    {
        if (filter == _analysisSeverityFilter) return;
        _analysisSeverityFilter = filter;
        RebuildVisibleAnalysisFindings();
        RaiseStateChanged();
    }

    private void EnsureAnalysisSelectionVisible()
    {
        int rows = Math.Max(1, _analysisViewportRows);
        if (_selectedAnalysisIndex < 0)
        {
            _analysisScrollTop = 0;
            return;
        }
        if (_selectedAnalysisIndex < _analysisScrollTop) _analysisScrollTop = _selectedAnalysisIndex;
        if (_selectedAnalysisIndex >= _analysisScrollTop + rows)
            _analysisScrollTop = _selectedAnalysisIndex - rows + 1;
        _analysisScrollTop = Math.Clamp(_analysisScrollTop, 0,
            Math.Max(0, _visibleAnalysisFindings.Count - rows));
    }

    private void RebuildVisibleAnalysisFindings()
    {
        _visibleAnalysisFindings = _analysisFindings.Where(MatchesAnalysisSeverity).ToList();
        if (_visibleAnalysisFindings.Count == 0)
        {
            _selectedAnalysisIndex = -1;
            _analysisScrollTop = 0;
            return;
        }
        _selectedAnalysisIndex = _selectedAnalysisIndex < 0
            ? 0
            : Math.Clamp(_selectedAnalysisIndex, 0, _visibleAnalysisFindings.Count - 1);
        EnsureAnalysisSelectionVisible();
    }

    private bool MatchesAnalysisSeverity(TuiAnalysisFinding finding) => _analysisSeverityFilter switch
    {
        TuiAnalysisSeverityFilter.Critical => finding.Result.Severity.IsAtLeastError(),
        TuiAnalysisSeverityFilter.Warning => finding.Result.Severity == LogLevel.Warning,
        _ => true,
    };

    public bool JumpToSelectedAnalysisEntry()
    {
        if (SelectedAnalysisFinding is not { } finding)
        {
            _statusMessage = "No analysis finding selected.";
            RaiseStateChanged();
            return false;
        }
        if (finding.Result.RelatedEntryIds.Count == 0)
        {
            _statusMessage = "This finding has no related log entries.";
            RaiseStateChanged();
            return false;
        }

        foreach (long id in finding.Result.RelatedEntryIds)
        {
            int orderIndex = _logService.Store.FindOrderIndex(id);
            if (orderIndex < 0) continue;
            int position = Array.BinarySearch(_result.Indices, orderIndex);
            if (position < 0) continue;

            SetSelectedPosition(position, resumeFollow: false);
            _statusMessage = $"Jumped to related entry: {finding.Result.Title}";
            RaiseStateChanged();
            return true;
        }

        _statusMessage = "Related entry is outside the current filter.";
        RaiseStateChanged();
        return false;
    }

    public void RefreshAnalysis()
    {
        if (_disposed) return;

        if (_logService.Store.TotalCount == 0)
        {
            lock (_gate)
            {
                _analysisCts?.Cancel();
                _analysisCts?.Dispose();
                _analysisCts = null;
            }
            _analysisVersion++;
            _analysisFindings = [];
            _visibleAnalysisFindings = [];
            _selectedAnalysisIndex = -1;
            _analysisScrollTop = 0;
            _isAnalyzing = false;
            _analysisTask = Task.CompletedTask;
            RaiseStateChanged();
            return;
        }

        IReadOnlyList<LogSource> sources = _logService.GetSources();
        LogStore store = _logService.Store;
        CancellationTokenSource cts;
        lock (_gate)
        {
            _analysisCts?.Cancel();
            _analysisCts?.Dispose();
            cts = new CancellationTokenSource();
            _analysisCts = cts;
        }
        int version = ++_analysisVersion;
        _isAnalyzing = true;
        RaiseStateChanged();
        _analysisTask = RunAnalysisAsync(store, sources, version, cts.Token);
    }

    private async Task RunAnalysisAsync(LogStore store, IReadOnlyList<LogSource> sources,
                                        int version, CancellationToken ct)
    {
        try
        {
            AnalysisRun run = await Task.Run(
                () => _logService.RunAnalysis(new LogScanContext(store), sources, ct), ct)
                .ConfigureAwait(false);
            if (version != _analysisVersion || _disposed) return;

            _analysisFindings = BuildAnalysisFindings(run.Results);
            RebuildVisibleAnalysisFindings();
        }
        catch (OperationCanceledException)
        {
            // New sources or new lines made this analysis run obsolete.
        }
        catch (Exception ex)
        {
            if (version == _analysisVersion) _statusMessage = $"Analysis failed: {ex.Message}";
        }
        finally
        {
            if (version == _analysisVersion && !_disposed)
            {
                _isAnalyzing = false;
                RaiseStateChanged();
            }
        }
    }

    private List<TuiAnalysisFinding> BuildAnalysisFindings(IReadOnlyList<AnalysisResult> results)
    {
        var findings = new List<TuiAnalysisFinding>(results.Count);
        foreach (AnalysisResult result in results)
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
            findings.Add(new TuiAnalysisFinding(result, sourceName, timestamp));
        }
        return findings;
    }

    // ── Ereignisse und Aufräumen ────────────────────────────────────────────────────────

    private void OnSourcesChanged()
    {
        if (_disposed) return;
        RefreshSources();
        _ = ApplyFilterAsync();
        RefreshStatistics();
        RefreshAnalysis();
    }

    private void OnLoadProgressChanged(LoadProgress progress)
    {
        if (_disposed) return;
        if (!IsLoading) return;
        if (progress.IsComplete)
        {
            _loadingText = $"{progress.FileName}: {progress.EntriesParsed:N0} entries.";
        }
        else if (progress.TotalBytes > 0)
        {
            int percent = (int)Math.Clamp(progress.BytesRead * 100 / progress.TotalBytes, 0, 100);
            _loadingText = $"Loading {progress.FileName} … {percent} %";
        }
        ApplyPendingProgress(progress);
        RaiseStateChanged();
    }

    private void OnRecordsAppended(int sliceIndex, int fromRow, int count)
    {
        if (_disposed) return;
        if (!_followTail) _pendingNewCount += count;
        RefreshSources();
        RaiseStateChanged();

        CancellationTokenSource cts;
        lock (_gate)
        {
            _liveCts?.Cancel();
            _liveCts?.Dispose();
            cts = new CancellationTokenSource();
            _liveCts = cts;
        }
        CancellationToken token = cts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(150, token).ConfigureAwait(false);
                await ApplyFilterAsync().ConfigureAwait(false);
                RefreshStatistics();
                RefreshAnalysis();
            }
            catch (OperationCanceledException)
            {
                // More lines arrived; debounce restarts.
            }
        }, token);
    }

    private void RefreshSources()
    {
        IReadOnlyList<LogSource> live = _logService.GetSources();
        var items = new List<TuiSourceItem>(live.Count);
        foreach (LogSource source in live
                     .OrderBy(s => _logService.GetSliceIndex(s.FilePath))
                     .ThenBy(s => s.DisplayName, StringComparer.OrdinalIgnoreCase))
        {
            items.Add(new TuiSourceItem(
                source.FilePath,
                source.DisplayName,
                source.ColorHex,
                source.ParserName,
                _logService.GetSliceIndex(source.FilePath),
                source.EntryCount,
                IsSourceVisible(source.FilePath),
                source.IsLiveMode));
        }
        _sources = items;

        var existing = new HashSet<string>(items.Select(i => i.FilePath), StringComparer.OrdinalIgnoreCase);
        _hiddenSources.RemoveWhere(p => !existing.Contains(p));
        if (_selectedSourcePath == null || !items.Any(s => SamePath(s.FilePath, _selectedSourcePath)))
            _selectedSourcePath = items.FirstOrDefault()?.FilePath;
        // Eine Quelle, die außerhalb der TUI geschlossen wurde, verliert ihren Fokus mit.
        if (_focusedSourcePath != null && !existing.Contains(_focusedSourcePath))
            _focusedSourcePath = null;
    }

    private void RaiseStateChanged() => StateChanged?.Invoke();

    /// <summary>Waits for the filter/search/statistics work started so far. Used by tests.</summary>
    public async Task WaitForIdleAsync()
    {
        while (true)
        {
            Task filter = _filterTask;
            Task search = _searchTask;
            Task stats = _statsTask;
            await Task.WhenAll(filter, search, stats, _analysisTask).ConfigureAwait(false);
            Task analysis = _analysisTask;
            if (ReferenceEquals(filter, _filterTask) && ReferenceEquals(search, _searchTask)
                && ReferenceEquals(stats, _statsTask) && ReferenceEquals(analysis, _analysisTask)
                && !IsFiltering && !IsSearching && !IsStatsComputing && !IsAnalyzing)
                return;
        }
    }

    private static bool SamePath(string a, string? b)
        => b != null && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static int ClampBucket(int index, int count)
        => index < 0 ? -1 : Math.Clamp(index, 0, Math.Max(0, count - 1));

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        SaveSession();
        _logService.SourcesChanged -= OnSourcesChanged;
        _logService.RecordsAppended -= OnRecordsAppended;
        _logService.LoadProgressChanged -= OnLoadProgressChanged;
        lock (_gate)
        {
            _filterCts?.Cancel();
            _searchCts?.Cancel();
            _statsCts?.Cancel();
            _analysisCts?.Cancel();
            _liveCts?.Cancel();
            _filterCts?.Dispose();
            _searchCts?.Dispose();
            _statsCts?.Dispose();
            _analysisCts?.Dispose();
            _liveCts?.Dispose();
        }
    }
}
