using LumeLite.Core.Storage;

namespace LumeLite.Core.Models;

public class HighlightRule
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "New Rule";
    public bool IsEnabled { get; set; } = true;
    public string Pattern { get; set; } = string.Empty;
    public TriggerMatchMode MatchMode { get; set; } = TriggerMatchMode.Contains;
    /// <summary>Foreground color in WPF ARGB hex format: #AARRGGBB. Extract last 6 chars for CSS/HTML.</summary>
    public string ForegroundColorHex { get; set; } = "#FFFFFFFF";
    /// <summary>Background color in WPF ARGB hex format: #AARRGGBB. Extract last 6 chars for CSS/HTML.</summary>
    public string BackgroundColorHex { get; set; } = "#3CFFC107";
    public bool Bold { get; set; }
    /// <summary>
    /// Rule evaluation priority. Higher values take precedence when multiple rules match the same entry.
    /// Rules are evaluated in ascending order, so a rule with a higher number overwrites the result of
    /// a lower-numbered rule — effectively making the highest Priority value the winner.
    /// </summary>
    public int Priority { get; set; }
}

public class AppSession
{
    public List<SessionSource> Sources { get; set; } = new();
    public List<Bookmark> Bookmarks { get; set; } = new();
    public List<LogTrigger> Triggers { get; set; } = new();
    public List<HighlightRule> HighlightRules { get; set; } = new();
    /// <summary>Most recently opened log files, newest first. Cleared of missing paths on load.</summary>
    public List<string> RecentFiles { get; set; } = new();
    public SessionUiState UiState { get; set; } = new();
    public DateTime SavedAt { get; set; } = DateTime.Now;
}

public class SessionSource
{
    public string FilePath { get; set; } = string.Empty;
    public bool IsLiveMode { get; set; }
}

/// <summary>
/// Zustand und Größe eines Panels über Sitzungen hinweg.
/// <para>
/// Als Liste benannter Einträge statt fester Felder: ein unbekannter Name aus einer älteren
/// oder neueren Sitzungsdatei wird beim Laden übergangen, statt die Wiederherstellung zu
/// kippen. Enums stehen als Name in der Datei, nicht als Zahl — eine umsortierte Aufzählung
/// verschöbe sonst stillschweigend jeden gespeicherten Zustand.
/// </para>
/// </summary>
public class SessionPanelState
{
    public string Id    { get; set; } = string.Empty;
    public string State { get; set; } = string.Empty;
    public double Size  { get; set; }
}

public class SessionUiState
{
    public bool AutoScroll { get; set; } = true;
    // Default is dark theme, matching v1.44.
    public bool IsLightTheme { get; set; }
    public string FilterText { get; set; } = string.Empty;
    /// <summary>
    /// Bitmaske der sichtbaren Loglevel, ein Bit je <see cref="LogLevel"/>. Bei vier
    /// gekoppelten Checkboxen war „nach dem Neustart wieder alles an" verschmerzbar,
    /// bei sieben einzelnen Pills nicht mehr.
    /// </summary>
    public uint LevelMask { get; set; } = FilterSpec.AllLevels;
    public double WindowWidth { get; set; } = 1680;
    public double WindowHeight { get; set; } = 900;
    public double WindowLeft { get; set; } = double.NaN;
    public double WindowTop { get; set; } = double.NaN;
    /// <summary>Which right-hand tab was active: "Statistics", "Highlight", or "Analysis".</summary>
    public string ActiveRightPanel { get; set; } = "Analysis";
    public List<SessionPanelState> Panels { get; set; } = new();
}

public class TimelineSelection
{
    public DateTime? Start { get; set; }
    public DateTime? End { get; set; }
    public bool IsActive => Start.HasValue && End.HasValue;
    public void Clear() { Start = null; End = null; }
}

public class LoadProgress
{
    public string FileName { get; set; } = string.Empty;
    public long BytesRead { get; set; }
    public long TotalBytes { get; set; }
    public int EntriesParsed { get; set; }
    public double ProgressRatio => TotalBytes == 0 ? 0 : (double)BytesRead / TotalBytes;
    public bool IsComplete { get; set; }
}
