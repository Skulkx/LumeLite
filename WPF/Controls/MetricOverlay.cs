using System.Windows;
using System.Windows.Media;
using LumeLite.Core.Metrics;

namespace LumeLite.WPF.Controls;

/// <summary>One curve as the chart sees it: the data, its colour, and where it came from.</summary>
public sealed record MetricSeriesView(MetricSeries Series, string ColorHex, string SourceName);

/// <summary>
/// Y range for one series.
/// <para>
/// Percent, bytes and seconds share no axis, so every series is normalised to its own
/// scale. One axis per series would be the alternative — at six curves that is four axis
/// strips eating the drawing area. The real value with its unit lives in the legend and the
/// crosshair instead.
/// </para>
/// </summary>
public static class MetricScale
{
    public static (float Min, float Max) RangeFor(MetricSeries series, int start, int end)
    {
        float min = 0, max = float.NegativeInfinity;

        for (int i = start; i < end && i < series.Count; i++)
        {
            float v = series.ValueAt(i);
            if (v < min) min = v;
            if (v > max) max = v;
        }

        return Finish(min, max, series.Unit);
    }

    /// <summary>
    /// Same range, taken from the pixel columns MetricDownsampler.Reduce already built instead
    /// of a second pass over the raw samples. At six visible curves with ~30k samples each in
    /// view, re-scanning the raw values here (as the single-series overload above would) is
    /// ~360k extra bounds-checked, modulo-indexed reads per frame — paid again on every mouse
    /// move while zooming or panning. Reduce has already folded each pixel down to its true
    /// min/max, so the union of those across all real columns is exactly the same answer: a gap
    /// column carries no sample and is excluded via HasValue, same as MetricDownsampler already
    /// excludes it from every column's own min/max.
    /// </summary>
    public static (float Min, float Max) RangeFor(MetricUnit unit, IReadOnlyList<MetricColumn> columns)
    {
        float min = 0, max = float.NegativeInfinity;

        foreach (var c in columns)
        {
            if (!c.HasValue) continue;
            if (c.Min < min) min = c.Min;
            if (c.Max > max) max = c.Max;
        }

        return Finish(min, max, unit);
    }

    private static (float Min, float Max) Finish(float min, float max, MetricUnit unit)
    {
        if (float.IsNegativeInfinity(max)) max = 0;

        // Percent is pinned to 0..100 so two CPU curves stay comparable — unless the series
        // itself goes higher, which summed GPU engine utilisation does.
        if (unit == MetricUnit.Percent && max <= 100f) max = 100f;

        if (max - min < float.Epsilon) max = min + 1f;

        return (min, max);
    }
}

/// <summary>
/// Draws the curves over the bars.
/// <para>
/// Its own class rather than another method on <see cref="TimelineChart"/>, which is already
/// close to 600 lines. It receives the context, the axis, the area and the series — no
/// access to bars, selection or host — so it can be reasoned about on its own.
/// </para>
/// </summary>
public static class MetricOverlay
{
    /// <summary>Opacity of the min/max band. The line on the average stays fully opaque.</summary>
    private const double BandOpacity = 0.25;

    public static void Draw(DrawingContext dc, TimeAxis axis, Rect plot,
                            IReadOnlyList<MetricSeriesView> series)
    {
        if (series.Count == 0 || plot.Height < 2 || plot.Width < 2) return;

        foreach (var view in series)
        {
            var columns = MetricDownsampler.Reduce(view.Series,
                                                   axis.StartUtcTicks, axis.EndUtcTicks,
                                                   plot.Left, plot.Width);
            if (columns.Count == 0) continue;

            // Scaled from the columns Reduce already built (≤ plot width) rather than a second
            // walk over the raw visible samples (which can be tens of thousands per series) —
            // see MetricScale.RangeFor's column overload for why the two give the same answer.
            var (min, max) = MetricScale.RangeFor(view.Series.Unit, columns);

            var color = ParseColor(view.ColorHex);
            DrawBand(dc, plot, columns, min, max, color);
            DrawLine(dc, plot, columns, min, max, color);
        }
    }

    private static double YOf(Rect plot, float value, float min, float max)
        => plot.Bottom - (value - min) / (max - min) * plot.Height;

    /// <summary>
    /// The min/max band. It is the reason the curve is worth drawing at all at this zoom:
    /// the average alone would swallow the one-second spike inside a pixel column.
    /// </summary>
    private static void DrawBand(DrawingContext dc, Rect plot, List<MetricColumn> columns,
                                 float min, float max, Color color)
    {
        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            int i = 0;
            while (i < columns.Count)
            {
                // A gap ends the current shape; the next block starts a new one.
                if (!columns[i].HasValue) { i++; continue; }

                int runStart = i;
                while (i < columns.Count && columns[i].HasValue) i++;
                int runEnd = i;
                if (runEnd - runStart < 2) continue;

                ctx.BeginFigure(new Point(columns[runStart].X, YOf(plot, columns[runStart].Max, min, max)),
                                true, true);
                for (int k = runStart + 1; k < runEnd; k++)
                    ctx.LineTo(new Point(columns[k].X, YOf(plot, columns[k].Max, min, max)), true, false);
                for (int k = runEnd - 1; k >= runStart; k--)
                    ctx.LineTo(new Point(columns[k].X, YOf(plot, columns[k].Min, min, max)), true, false);
            }
        }
        geometry.Freeze();

        var brush = new SolidColorBrush(color) { Opacity = BandOpacity };
        brush.Freeze();
        dc.DrawGeometry(brush, null, geometry);
    }

    private static void DrawLine(DrawingContext dc, Rect plot, List<MetricColumn> columns,
                                 float min, float max, Color color)
    {
        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            bool open = false;
            foreach (var c in columns)
            {
                if (!c.HasValue) { open = false; continue; }

                var p = new Point(c.X, YOf(plot, c.Avg, min, max));
                if (!open) { ctx.BeginFigure(p, false, false); open = true; }
                else       { ctx.LineTo(p, true, false); }
            }
        }
        geometry.Freeze();

        var pen = new Pen(new SolidColorBrush(color), 1.5);
        pen.Freeze();
        dc.DrawGeometry(null, pen, geometry);
    }

    private static Color ParseColor(string hex)
    {
        try { return (Color)ColorConverter.ConvertFromString(hex); }
        catch (FormatException) { return Colors.DeepSkyBlue; }
    }
}
