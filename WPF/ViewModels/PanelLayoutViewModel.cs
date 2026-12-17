using System.ComponentModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LumeLite.Core.Models;

namespace LumeLite.WPF.ViewModels;

public enum PanelId { Sources, Analysis, Detail, Timeline }

/// <summary>
/// Was ein Panel gerade ist. „Eingeklappt" und „geschlossen" sind verschiedene Dinge: ein
/// eingeklapptes Panel ist noch da und hat seinen Reiter an der Kante, ein geschlossenes ist
/// nur noch im Menü zu finden.
/// </summary>
public enum PanelState { Docked, AutoHidden, Closed }

public partial class PanelStateViewModel : ObservableObject
{
    public PanelStateViewModel(PanelId id, string title, double defaultSize)
    {
        Id          = id;
        Title       = title;
        DefaultSize = defaultSize;
        _size       = defaultSize;
    }

    public PanelId Id          { get; }

    /// <summary>Beschriftung im Menü und auf dem Kantenreiter.</summary>
    public string  Title       { get; }

    public double  DefaultSize { get; }

    [ObservableProperty] private PanelState _state = PanelState.Docked;

    /// <summary>
    /// Zuletzt gezogene Breite bzw. Höhe des Slots. Ohne sie fiele jedes Wiederherstellen auf
    /// die XAML-Vorgabe zurück und setzte eine mühsam eingestellte Breite kommentarlos zurück.
    /// </summary>
    [ObservableProperty] private double _size;

    partial void OnStateChanged(PanelState value) => OnPropertyChanged(nameof(IsOpen));

    /// <summary>
    /// Fürs Menühäkchen. Der Setter dockt an statt bloß den alten Zustand zurückzuholen:
    /// „wieder einblenden" soll etwas Sichtbares bewirken, nicht nur einen Reiter am Rand.
    /// </summary>
    public bool IsOpen
    {
        get => State != PanelState.Closed;
        set => State = value ? PanelState.Docked : PanelState.Closed;
    }

    [RelayCommand]
    private void TogglePin()
    {
        // Geschlossen gibt es keine Kopfzeile, an der ein Pin hinge — der Befehl darf das Panel
        // nicht aus dem Nichts wieder öffnen.
        if (State == PanelState.Closed) return;

        State = State == PanelState.Docked ? PanelState.AutoHidden : PanelState.Docked;
    }

    [RelayCommand]
    private void Close() => State = PanelState.Closed;
}

/// <summary>
/// Die vier Panels der Hauptansicht und ihr Zustand.
/// <para>
/// Bewusst eine eigene Klasse und nicht Teil von <c>MainViewModel</c>: die Zustandsmaschine ist
/// reine Logik ohne WPF-Bezug und damit ohne Fenster testbar — und <c>MainViewModel</c> ist mit
/// über 1600 Zeilen schon groß genug.
/// </para>
/// </summary>
public partial class PanelLayoutViewModel : ObservableObject
{
    public PanelLayoutViewModel()
    {
        // Die Vorgabegrößen sind dieselben, die MainWindow.xaml für die Slots setzt.
        Sources  = new PanelStateViewModel(PanelId.Sources,  "Log Sources", 200);
        Analysis = new PanelStateViewModel(PanelId.Analysis, "Analysis",    290);
        Detail   = new PanelStateViewModel(PanelId.Detail,   "Detail",      120);
        Timeline = new PanelStateViewModel(PanelId.Timeline, "Timeline",    150);

        All = [Sources, Analysis, Detail, Timeline];
        foreach (var p in All) p.PropertyChanged += OnPanelChanged;
    }

    public PanelStateViewModel Sources  { get; }
    public PanelStateViewModel Analysis { get; }
    public PanelStateViewModel Detail   { get; }
    public PanelStateViewModel Timeline { get; }

    public IReadOnlyList<PanelStateViewModel> All { get; }

    /// <summary>
    /// Das gerade ausgefahrene Panel, oder null. Bewusst kein vierter <see cref="PanelState"/>:
    /// das Ausfahren endet von selbst — bei Klick daneben, bei Escape, oder wenn ein anderer
    /// Reiter drankommt — und soll deshalb nichts überdauern.
    /// </summary>
    [ObservableProperty] private PanelStateViewModel? _flyoutPanel;

    /// <summary>
    /// Fährt ein eingeklapptes Panel aus oder wieder ein. Nur eines gleichzeitig: ein zweiter
    /// Reiter löst das erste ab, statt zwei Panels übereinanderzulegen.
    /// </summary>
    public void ToggleFlyout(PanelStateViewModel panel)
    {
        if (ReferenceEquals(FlyoutPanel, panel)) { FlyoutPanel = null; return; }
        if (panel.State != PanelState.AutoHidden) return;

        FlyoutPanel = panel;
    }

    public void CloseFlyout() => FlyoutPanel = null;

    private void OnPanelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(PanelStateViewModel.State)) return;

        // Ein angeheftetes Panel hat seinen Platz zurück, ein geschlossenes gar keinen mehr.
        // Beides verträgt sich nicht damit, gleichzeitig ausgefahren zu sein.
        if (sender is PanelStateViewModel p && ReferenceEquals(FlyoutPanel, p)
            && p.State != PanelState.AutoHidden)
            FlyoutPanel = null;
    }

    /// <summary>
    /// Maß und Mindestmaß eines Panel-Slots. Beides zusammen, weil ein Mindestmaß den Slot
    /// offen hält, egal was das Maß sagt — genau daran scheiterte das frühere Aus- und
    /// Einblenden, das nur die <c>Visibility</c> des Steuerelements setzte.
    /// </summary>
    public static (GridLength Length, double Min) SlotSize(
        PanelState state, double size, double minWhenDocked)
        => state == PanelState.Docked
            ? (new GridLength(size, GridUnitType.Pixel), minWhenDocked)
            : (new GridLength(0), 0);

    public List<SessionPanelState> ToSession()
        => All.Select(p => new SessionPanelState
        {
            Id = p.Id.ToString(), State = p.State.ToString(), Size = p.Size,
        }).ToList();

    /// <summary>
    /// Übernimmt, was sich zuordnen lässt, und übergeht den Rest. Eine Sitzungsdatei aus einer
    /// anderen Version darf die Wiederherstellung nicht zum Scheitern bringen; ein fehlender
    /// Eintrag ist kein Fehler, sondern ein Panel in seiner Vorgabe.
    /// </summary>
    public void ApplySession(IReadOnlyList<SessionPanelState> saved)
    {
        foreach (var entry in saved)
        {
            if (!Enum.TryParse<PanelId>(entry.Id, out var id))          continue;
            if (!Enum.TryParse<PanelState>(entry.State, out var state)) continue;

            var panel = All.FirstOrDefault(p => p.Id == id);
            if (panel == null) continue;

            panel.State = state;

            // Null steht für einen Slot, an dem nie gezogen wurde — die Vorgabe ist dann besser
            // als ein auf null geschrumpftes Panel.
            if (entry.Size > 0) panel.Size = entry.Size;
        }
    }
}
