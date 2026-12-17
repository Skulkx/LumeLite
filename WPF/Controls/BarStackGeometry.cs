using LumeLite.Core.Models;

namespace LumeLite.WPF.Controls;

/// <summary>
/// Wie sich ein Timeline-Balken aus Abschnitten zusammensetzt, in Pixeln.
/// <para>
/// Eigene Klasse statt privater Methoden im Chart, aus einem inhaltlichen Grund: ein Balken
/// besteht aus bis zu drei aufeinandergesetzten Abschnitten — dem fokussierten Anteil, dem
/// Rest der Auswahl und dem gedimmten Anteil außerhalb —, und jeder davon muss wissen, wo der
/// darunterliegende endet. Wird diese Höhe zweimal unabhängig hergeleitet, unterscheiden sich
/// die beiden Ergebnisse um die Ein-Pixel-Untergrenze, und das ist als Fuge im Balken zu sehen.
/// Hier gibt es dafür genau eine Formel.
/// </para>
/// </summary>
public static class BarStackGeometry
{
    /// <summary>
    /// Höhe eines einzelnen Abschnitts. Ein leerer Abschnitt bekommt nichts, jeder andere
    /// mindestens ein Pixel — sonst verschwände ein einzelner Fehler unter Zehntausenden
    /// Einträgen spurlos, und genau den sucht man.
    /// </summary>
    public static double SectionHeight(int count, double ratio, double barArea)
        => count <= 0 ? 0 : Math.Max(1, ratio * barArea);

    /// <summary>
    /// Höhe des voll deckenden, in der Auswahl liegenden Teils eines Balkens — also die
    /// Grundlinie, auf der der gedimmte Abschnitt außerhalb der Auswahl aufsetzt. Mit
    /// Quellenfokus ist der Teil selbst zweigeteilt und beide Hälften zählen mit.
    /// </summary>
    public static double InsideHeight(TimelineSegment s, double barArea, bool hasFocus)
        => hasFocus
            ? SectionHeight(s.FocusCount, s.FocusHeightRatio, barArea)
              + SectionHeight(s.Count - s.FocusCount, s.HeightRatio - s.FocusHeightRatio, barArea)
            : SectionHeight(s.Count, s.HeightRatio, barArea);
}
