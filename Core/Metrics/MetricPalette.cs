namespace LumeLite.Core.Metrics;

/// <summary>
/// Curve colours. Zwölf, weil das die Obergrenze gleichzeitig gezeichneter Serien ist — darüber
/// müssten Farben sich wiederholen, und zwei Kurven in derselben Farbe sind schlimmer als eine
/// Kurve, die nicht gezeichnet wird. Zwölf, weil drei beobachtete Komponenten mit je zwei bis
/// vier Zählern genau dort landen.
/// <para>
/// Die ersten sechs stehen unverändert an ihrer Position: eine bereits gezeichnete Kurve soll
/// beim Erweitern der Palette nicht die Farbe wechseln.
/// </para>
/// Kept in Core so the legend chip and the line agree without the view model having to hand a
/// colour to both.
/// </summary>
public static class MetricPalette
{
    public static readonly string[] Colors =
    [
        "#4FC3F7",   // light blue
        "#FFB74D",   // amber
        "#81C784",   // green
        "#E57373",   // red
        "#BA68C8",   // purple
        "#4DD0E1",   // cyan
        "#F06292",   // pink
        "#A1887F",   // brown
        "#90A4AE",   // blue grey
        "#DCE775",   // lime
        "#4DB6AC",   // teal
        "#FFD54F",   // yellow
    ];

    public static string ColorAt(int index) => Colors[((index % Colors.Length) + Colors.Length) % Colors.Length];

    /// <summary>
    /// Colour for a series' stable palette index. The first twelve keep the base colours;
    /// beyond them every index gets its own generated hue instead of wrapping onto a colour
    /// another chip already holds. Two chips sharing a colour made the selection look like a
    /// duplicate-curve refusal and turned perfectly drawable curves grey.
    /// </summary>
    public static string SeriesColorAt(int index)
    {
        index = Math.Max(0, index);
        if (index < Colors.Length) return Colors[index];

        // Golden angle spreads consecutive hues as far apart as possible.
        double hue = ((index - Colors.Length) * 137.508 + 15.0) % 360.0;
        const double saturation = 0.58;
        const double lightness  = 0.63;

        double c = (1 - Math.Abs(2 * lightness - 1)) * saturation;
        double h = hue / 60.0;
        double x = c * (1 - Math.Abs(h % 2 - 1));
        double m = lightness - c / 2;

        (double r, double g, double b) = h switch
        {
            < 1 => (c, x, 0d),
            < 2 => (x, c, 0d),
            < 3 => (0d, c, x),
            < 4 => (0d, x, c),
            < 5 => (x, 0d, c),
            _   => (c, 0d, x),
        };

        int red   = (int)Math.Round((r + m) * 255);
        int green = (int)Math.Round((g + m) * 255);
        int blue  = (int)Math.Round((b + m) * 255);
        return $"#{red:X2}{green:X2}{blue:X2}";
    }
}
