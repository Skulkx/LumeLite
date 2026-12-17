using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace LumeLite.WPF.Controls;

/// <summary>
/// A minimap of where errors and warnings sit in the filtered list, drawn as a narrow
/// strip beside the scrollbar.
/// <para>
/// It used to be painted *over* the scrollbar across its full width, at full opacity, and
/// a slot was either marked or not. On any log with a few percent errors that put a solid
/// red bar over the whole track: the thumb was invisible, so the one thing a scrollbar is
/// for — showing where you are and how much there is — was lost, and the colour read as an
/// alarm rather than as a map. It now has its own column, and a tick's opacity follows how
/// many entries fell into that pixel row, so a lone error is faint and a burst is solid.
/// </para>
/// </summary>
public class ScrollbarDensityStrip : Control
{
    /// <summary>Faintest a non-empty slot may get — one error still has to be findable.</summary>
    private const double MinAlpha = 0.15;

    public static readonly DependencyProperty DensityErrorProperty =
        DependencyProperty.Register(nameof(DensityError), typeof(int[]),
            typeof(ScrollbarDensityStrip),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public int[]? DensityError
    {
        get => (int[]?)GetValue(DensityErrorProperty);
        set => SetValue(DensityErrorProperty, value);
    }

    public static readonly DependencyProperty DensityWarningProperty =
        DependencyProperty.Register(nameof(DensityWarning), typeof(int[]),
            typeof(ScrollbarDensityStrip),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public int[]? DensityWarning
    {
        get => (int[]?)GetValue(DensityWarningProperty);
        set => SetValue(DensityWarningProperty, value);
    }

    /// <summary>Mirrors the scrollbar's own value; only used to size the thumb. See <see cref="ThumbHeight"/>.</summary>
    public static readonly DependencyProperty ViewportSizeProperty =
        DependencyProperty.Register(nameof(ViewportSize), typeof(double),
            typeof(ScrollbarDensityStrip),
            new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public double ViewportSize
    {
        get => (double)GetValue(ViewportSizeProperty);
        set => SetValue(ViewportSizeProperty, value);
    }

    /// <inheritdoc cref="ViewportSizeProperty"/>
    public static readonly DependencyProperty MaximumProperty =
        DependencyProperty.Register(nameof(Maximum), typeof(double),
            typeof(ScrollbarDensityStrip),
            new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public double Maximum
    {
        get => (double)GetValue(MaximumProperty);
        set => SetValue(MaximumProperty, value);
    }

    /// <summary>
    /// Floor the scrollbar's thumb is given, which has to be repeated here — it is what makes
    /// the thumb travel a shorter distance than the strip is tall.
    /// </summary>
    public static readonly DependencyProperty MinThumbHeightProperty =
        DependencyProperty.Register(nameof(MinThumbHeight), typeof(double),
            typeof(ScrollbarDensityStrip),
            new FrameworkPropertyMetadata(28.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public double MinThumbHeight
    {
        get => (double)GetValue(MinThumbHeightProperty);
        set => SetValue(MinThumbHeightProperty, value);
    }

    /// <summary>
    /// How tall the scrollbar's thumb currently is, by the same rule the WPF <c>Track</c>
    /// uses. On a 40k-line log the proportional thumb would be well under a pixel, so the
    /// floor decides — and a floored thumb travels <c>height - thumb</c>, not <c>height</c>.
    /// </summary>
    private double ThumbHeight
    {
        get
        {
            double total = Maximum + ViewportSize;
            if (total <= 0 || ViewportSize <= 0) return 0;
            return Math.Clamp(ActualHeight * ViewportSize / total, MinThumbHeight, ActualHeight);
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        if (ActualHeight < 1 || ActualWidth < 1) return;

        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, ActualWidth, ActualHeight));

        // Two lanes rather than one shared column. Painting both into the same pixels meant
        // warnings — which are usually an order of magnitude more common — covered the strip
        // and errors could only be seen where they happened to overpaint. Side by side, the
        // error lane stays readable however noisy the warnings are.
        double lane = ActualWidth / 2;
        DrawTicks(dc, DensityWarning, ColorOf("WarningYellowBrush", Color.FromRgb(0x9D, 0x5D, 0x00)), 0, lane - 0.5);
        DrawTicks(dc, DensityError,   ColorOf("ErrorRedBrush",      Color.FromRgb(0xC4, 0x2B, 0x1C)), lane, lane);
    }

    /// <summary>
    /// Folds the density array onto the strip's actual pixel rows before drawing.
    /// <para>
    /// The array has 2000 slots but the strip is rarely more than ~700px tall, so drawing
    /// one rectangle per slot painted every pixel row three times over. Semi-transparent
    /// fills compound, which drove even sparse rows to full opacity — the strip came out a
    /// solid block no matter how the ramp was tuned. Aggregating first means one draw per
    /// pixel row, and an intensity that reflects everything that landed in it.
    /// </para>
    /// </summary>
    private void DrawTicks(DrawingContext dc, int[]? density, Color color, double x, double w)
    {
        if (density is null || density.Length == 0 || w <= 0) return;

        // The strip spans the whole track, but the thumb's centre only ever reaches from
        // half a thumb below the top to half a thumb above the bottom. Drawing the map over
        // the full height therefore pushed every tick away from the thumb that points at it,
        // by up to half a thumb — most visible at the ends of a long log.
        double thumb = ThumbHeight;
        double top   = thumb / 2;
        double h     = ActualHeight - thumb;
        if (h < 1) { top = 0; h = ActualHeight; }

        int rows = Math.Max(1, (int)h);
        var perRow = new int[rows];

        for (int slot = 0; slot < density.Length; slot++)
        {
            if (density[slot] == 0) continue;
            int row = (int)((long)slot * rows / density.Length);
            if ((uint)row < (uint)rows) perRow[row] += density[slot];
        }

        int max = 0;
        foreach (int c in perRow) if (c > max) max = c;
        if (max == 0) return;

        double rowHeight = h / rows;

        for (int row = 0; row < rows; row++)
        {
            int count = perRow[row];
            if (count == 0) continue;

            double intensity = MinAlpha + (1 - MinAlpha) * (count / (double)max);

            var brush = new SolidColorBrush(color) { Opacity = intensity };
            brush.Freeze();

            dc.DrawRectangle(brush, null, new Rect(x, top + row * rowHeight, w, rowHeight + 0.5));
        }
    }

    private Color ColorOf(string resourceKey, Color fallback)
        => Application.Current?.Resources[resourceKey] is SolidColorBrush b ? b.Color : fallback;
}
