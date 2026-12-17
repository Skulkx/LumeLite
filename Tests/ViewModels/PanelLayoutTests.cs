using System.Windows;
using LumeLite.Core.Models;
using LumeLite.WPF.ViewModels;
using Xunit;

namespace LumeLite.Tests.ViewModels;

/// <summary>
/// Die Zustandsmaschine hinter Pin, Schließen und den Kantenreitern. Sie liegt bewusst in
/// einer eigenen, fensterfreien Klasse — genau deshalb lässt sie sich hier prüfen, ohne ein
/// Fenster nachzustellen.
/// </summary>
public class PanelLayoutTests
{
    private static PanelLayoutViewModel Layout() => new();

    [Fact]
    public void PanelsStartDocked()
        => Assert.All(Layout().All, p => Assert.Equal(PanelState.Docked, p.State));

    [Fact]
    public void PinTogglesBetweenDockedAndAutoHidden()
    {
        var p = Layout().Sources;

        p.TogglePinCommand.Execute(null);
        Assert.Equal(PanelState.AutoHidden, p.State);

        p.TogglePinCommand.Execute(null);
        Assert.Equal(PanelState.Docked, p.State);
    }

    [Theory]
    [InlineData(PanelState.Docked)]
    [InlineData(PanelState.AutoHidden)]
    [InlineData(PanelState.Closed)]
    public void CloseLeadsToClosedFromEveryState(PanelState from)
    {
        var p = Layout().Detail;
        p.State = from;

        p.CloseCommand.Execute(null);

        Assert.Equal(PanelState.Closed, p.State);
    }

    /// <summary>
    /// Ein geschlossenes Panel hat keine sichtbare Kopfzeile, an der ein Pin hinge — der Befehl
    /// darf es deshalb nicht aus dem Nichts wieder öffnen.
    /// </summary>
    [Fact]
    public void PinDoesNothingWhileClosed()
    {
        var p = Layout().Timeline;
        p.State = PanelState.Closed;

        p.TogglePinCommand.Execute(null);

        Assert.Equal(PanelState.Closed, p.State);
    }

    /// <summary>
    /// Die tragende Festlegung: „wieder einblenden" soll etwas Sichtbares bewirken. Ein Panel,
    /// das nach dem Häkchen nur als Reiter am Rand erscheint, liest sich wie ein Fehlklick.
    /// </summary>
    [Fact]
    public void ReopeningAlwaysDocksEvenIfItWasAutoHiddenBefore()
    {
        var p = Layout().Analysis;
        p.State = PanelState.AutoHidden;

        p.IsOpen = false;
        Assert.Equal(PanelState.Closed, p.State);

        p.IsOpen = true;
        Assert.Equal(PanelState.Docked, p.State);
    }

    [Theory]
    [InlineData(PanelState.Docked, true)]
    [InlineData(PanelState.AutoHidden, true)]
    [InlineData(PanelState.Closed, false)]
    public void IsOpenIsFalseExactlyWhenClosed(PanelState state, bool expected)
    {
        var p = Layout().Sources;
        p.State = state;
        Assert.Equal(expected, p.IsOpen);
    }

    [Fact]
    public void IsOpenRaisesChangeNotificationWhenTheStateChanges()
    {
        var p = Layout().Sources;
        var seen = new List<string?>();
        p.PropertyChanged += (_, e) => seen.Add(e.PropertyName);

        p.State = PanelState.Closed;

        Assert.Contains(nameof(PanelStateViewModel.IsOpen), seen);
    }

    // ── Ausfahren ─────────────────────────────────────────────────────────

    [Fact]
    public void OnlyAnAutoHiddenPanelCanFlyOut()
    {
        var l = Layout();
        l.ToggleFlyout(l.Sources);              // steht auf Docked
        Assert.Null(l.FlyoutPanel);

        l.Sources.State = PanelState.AutoHidden;
        l.ToggleFlyout(l.Sources);
        Assert.Same(l.Sources, l.FlyoutPanel);
    }

    [Fact]
    public void TheSameTabTwiceFliesBackIn()
    {
        var l = Layout();
        l.Detail.State = PanelState.AutoHidden;

        l.ToggleFlyout(l.Detail);
        l.ToggleFlyout(l.Detail);

        Assert.Null(l.FlyoutPanel);
    }

    /// <summary>Zwei ausgefahrene Panels lägen übereinander; das zweite löst das erste ab.</summary>
    [Fact]
    public void ASecondTabReplacesTheFirst()
    {
        var l = Layout();
        l.Sources.State = PanelState.AutoHidden;
        l.Detail.State  = PanelState.AutoHidden;

        l.ToggleFlyout(l.Sources);
        l.ToggleFlyout(l.Detail);

        Assert.Same(l.Detail, l.FlyoutPanel);
    }

    /// <summary>
    /// Ein angeheftetes Panel hat seinen Platz zurück, ein geschlossenes gar keinen mehr —
    /// beides kann nicht gleichzeitig ausgefahren sein.
    /// </summary>
    [Theory]
    [InlineData(PanelState.Docked)]
    [InlineData(PanelState.Closed)]
    public void LeavingAutoHiddenEndsTheFlyout(PanelState to)
    {
        var l = Layout();
        l.Timeline.State = PanelState.AutoHidden;
        l.ToggleFlyout(l.Timeline);
        Assert.NotNull(l.FlyoutPanel);

        l.Timeline.State = to;

        Assert.Null(l.FlyoutPanel);
    }

    [Fact]
    public void CloseFlyoutClearsIt()
    {
        var l = Layout();
        l.Sources.State = PanelState.AutoHidden;
        l.ToggleFlyout(l.Sources);

        l.CloseFlyout();

        Assert.Null(l.FlyoutPanel);
    }

    // ── Gemerkte Größe ────────────────────────────────────────────────────

    [Fact]
    public void SizeSurvivesHidingAndShowing()
    {
        var p = Layout().Sources;
        p.Size = 275;

        p.TogglePinCommand.Execute(null);       // AutoHidden
        p.TogglePinCommand.Execute(null);       // wieder Docked

        Assert.Equal(275, p.Size);
    }

    // ── Slotmaß ───────────────────────────────────────────────────────────

    [Fact]
    public void ADockedSlotGetsItsSizeAndItsMinimum()
    {
        var (length, min) = PanelLayoutViewModel.SlotSize(PanelState.Docked, 220, 140);

        Assert.Equal(220, length.Value);
        Assert.Equal(GridUnitType.Pixel, length.GridUnitType);
        Assert.Equal(140, min);
    }

    /// <summary>
    /// Der gemeldete Fehler in einer Zusicherung: ein stehengebliebenes Mindestmaß hält den
    /// Slot offen, egal was das Maß sagt. Beide müssen auf null.
    /// </summary>
    [Theory]
    [InlineData(PanelState.AutoHidden)]
    [InlineData(PanelState.Closed)]
    public void AHiddenSlotLosesBothItsSizeAndItsMinimum(PanelState state)
    {
        var (length, min) = PanelLayoutViewModel.SlotSize(state, 220, 140);

        Assert.Equal(0, length.Value);
        Assert.Equal(0, min);
    }

    // ── Session ───────────────────────────────────────────────────────────

    [Fact]
    public void SessionRoundTripRestoresEveryStateAndSize()
    {
        var saved = Layout();
        saved.Sources.State  = PanelState.AutoHidden;
        saved.Sources.Size   = 260;
        saved.Analysis.State = PanelState.Closed;
        saved.Detail.Size    = 180;
        // Timeline bleibt unangetastet — auch der Vorgabefall muss durchkommen.

        var restored = Layout();
        restored.ApplySession(saved.ToSession());

        for (int i = 0; i < saved.All.Count; i++)
        {
            Assert.Equal(saved.All[i].State, restored.All[i].State);
            Assert.Equal(saved.All[i].Size,  restored.All[i].Size);
        }
    }

    /// <summary>
    /// Eine Sitzungsdatei aus einer anderen Version darf die Wiederherstellung nicht zum
    /// Scheitern bringen — weder durch einen Panel-Namen, den es nicht mehr gibt, noch durch
    /// einen Zustandsnamen, den diese Version nicht kennt.
    /// </summary>
    [Fact]
    public void UnknownNamesAreSkippedInsteadOfThrowing()
    {
        var l = Layout();

        l.ApplySession(
        [
            new SessionPanelState { Id = "Bookmarks", State = "Docked",  Size = 100 },
            new SessionPanelState { Id = "Sources",   State = "Floating", Size = 100 },
            new SessionPanelState { Id = "Detail",    State = "Closed",  Size = 175 },
        ]);

        Assert.Equal(PanelState.Docked, l.Sources.State);      // unbekannter Zustand: unverändert
        Assert.Equal(PanelState.Closed, l.Detail.State);       // gültiger Eintrag: übernommen
        Assert.Equal(175, l.Detail.Size);
    }

    [Fact]
    public void AMissingEntryLeavesThePanelAtItsDefault()
    {
        var l = Layout();

        l.ApplySession([new SessionPanelState { Id = "Detail", State = "Closed", Size = 175 }]);

        Assert.Equal(PanelState.Docked, l.Timeline.State);
        Assert.Equal(l.Timeline.DefaultSize, l.Timeline.Size);
    }

    /// <summary>Eine Größe von null stammt aus einem nie gezogenen Slot und darf die Vorgabe nicht überschreiben.</summary>
    [Fact]
    public void AZeroSizeDoesNotOverwriteTheDefault()
    {
        var l = Layout();

        l.ApplySession([new SessionPanelState { Id = "Sources", State = "Docked", Size = 0 }]);

        Assert.Equal(l.Sources.DefaultSize, l.Sources.Size);
    }
}
