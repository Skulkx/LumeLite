using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using LumeLite.Core.Models;
using LumeLite.Core.Storage;

namespace LumeLite.WPF.Controls;

/// <summary>
/// The timeline's drawing surface: overview strip, density bars, time axis and selection
/// overlays, all rendered directly.
/// <para>
/// This used to be an <c>ItemsControl</c> over a <c>UniformGrid</c>, one Grid with four
/// nested elements per bucket. That was tolerable at the old fixed 200 buckets; with a
/// zoomable view asking for up to a few thousand it is not. Everything is drawn instead —
/// the same approach <see cref="ScrollbarOverlayControl"/> already takes — and the bars
/// are batched into three geometries so the cost per frame is three draw calls, not one
/// per bucket.
/// </para>
/// </summary>
public class TimelineChart : Control
{
    private const double OverviewHeight = 14;
    private const double OverviewGap    = 3;
    private const double AxisHeight     = 15;

    /// <summary>Below this bar width the per-bucket error/warning numbers stop being legible.</summary>
    private const double CalloutMinBarWidth = 24;

    private const double MinDragPixels = 4;
    private const double ZoomPerNotch  = 1.25;

    private ITimelineHost? _host;

    private bool   _isSelecting;
    private bool   _isPanning;
    private bool   _isDraggingWindow;
    private double _dragStartX;
    private double _dragCurrentX;
    private double _lastPanX;

    private Point? _hover;

    public TimelineChart()
    {
        Focusable  = false;
        ClipToBounds = true;
        DataContextChanged += (_, e) => AttachHost(e.NewValue as ITimelineHost);
    }

    private void AttachHost(ITimelineHost? host)
    {
        if (ReferenceEquals(_host, host)) return;

        if (_host != null) _host.TimelineChanged -= OnTimelineChanged;
        if (_host != null) _host.MetricsChanged  -= OnTimelineChanged;
        _host = host;
        if (_host != null) _host.TimelineChanged += OnTimelineChanged;
        if (_host != null) _host.MetricsChanged  += OnTimelineChanged;

        InvalidateVisual();
    }

    private void OnTimelineChanged() => Dispatcher.BeginInvoke(InvalidateVisual);

    // ── geometry of the three bands ───────────────────────────────────────

    private Rect OverviewArea => new(0, 0, ActualWidth, OverviewHeight);

    private Rect PlotArea
    {
        get
        {
            double top    = OverviewHeight + OverviewGap;
            double height = Math.Max(1, ActualHeight - top - AxisHeight);
            return new Rect(0, top, ActualWidth, height);
        }
    }

    private Rect AxisArea => new(0, ActualHeight - AxisHeight, ActualWidth, AxisHeight);

    private TimeAxis PlotAxis
    {
        get
        {
            var p = PlotArea;
            return new TimeAxis(_host?.ViewStartUtcTicks ?? 0, _host?.ViewEndUtcTicks ?? 0, p.Left, p.Width);
        }
    }

    private TimeAxis OverviewAxis
    {
        get
        {
            var o = OverviewArea;
            return new TimeAxis(_host?.DataStartUtcTicks ?? 0, _host?.DataEndUtcTicks ?? 0, o.Left, o.Width);
        }
    }

    private bool HasData => _host is { } h && h.DataEndUtcTicks > h.DataStartUtcTicks;

    // ── rendering ─────────────────────────────────────────────────────────

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);

        // Without a background the control is not hit-testable, so wheel and drag would
        // fall through to whatever is behind it.
        dc.DrawRectangle(Brush("BgSurfaceBrush", Colors.Transparent), null,
                         new Rect(0, 0, ActualWidth, ActualHeight));

        if (_host == null || ActualWidth < 4 || ActualHeight < 20) return;

        var axis = PlotAxis;

        DrawOverviewStrip(dc);
        DrawSelections(dc, axis);
        DrawBars(dc, axis);
        DrawAxisLabels(dc, axis);
        DrawSelectedEntryMarker(dc, axis);
        DrawDragFeedback(dc);
        DrawHover(dc, axis);

        DrawOverlays(dc, axis, PlotArea);
    }

    /// <summary>
    /// Extension point for data drawn over the same time axis — the planned PerfMon and
    /// live-metric curves hook in here rather than reworking this class.
    /// </summary>
    protected virtual void DrawOverlays(DrawingContext dc, TimeAxis axis, Rect plotArea)
        => MetricOverlay.Draw(dc, axis, plotArea, _host!.VisibleSeries);

    /// <summary>
    /// Opacity of the bars outside the focused source in the chart. The list dims rows
    /// through neutral secondary text instead, so declared level colours keep their contrast
    /// floor; chart bars carry no text and can still recede by opacity.
    /// </summary>
    private const double FocusDimOpacity = 0.55;

    /// <summary>Bar opacity while curves are drawn over them.</summary>
    private const double CurveBarOpacity = 0.45;

    /// <summary>
    /// Deckkraft der Balken außerhalb der Zeitauswahl. Sie verschwinden nicht, sondern treten
    /// zurück: welche Zeilen die Liste zeigt, sagt die volle Deckkraft — wo daneben etwas los
    /// ist, sagen diese hier. Farbig, nicht grau, denn genau die Fehlerverteilung außerhalb
    /// ist das, was man in der Peripherie sehen will.
    /// </summary>
    private const double OutsideDimOpacity = 0.25;

    /// <summary>
    /// Dieselbe Rolle wie <see cref="OutsideDimOpacity"/>, aber für den einen Zustand, in dem
    /// 0,25 nicht mehr reicht: Kurven drücken den Rest-Anteil bereits auf 0,45 × 0,55 = 0,2475
    /// herunter, und 0,25 läge nur 0,0025 darüber — nicht mehr unterscheidbar. Hier weicht die
    /// Peripherie weiter zurück, damit 0,45 &gt; 0,2475 &gt; 0,15 in jedem Zustand getrennt bleibt.
    /// </summary>
    private const double OutsideDimOpacityWithCurvesAndFocus = 0.15;

    /// <summary>Which share of each bucket a bar set draws.</summary>
    private enum BarSetKind
    {
        /// <summary>The whole bucket — what is drawn while nothing is focused.</summary>
        Total,

        /// <summary>The focused source's share, sitting on the baseline.</summary>
        Focus,

        /// <summary>Everything except the focused source, stacked on top of its share.</summary>
        Remainder,

        /// <summary>Der Anteil, den die Zeitauswahl ausschließt, gedimmt auf den Rest gestapelt.</summary>
        Outside,
    }

    private void DrawBars(DrawingContext dc, TimeAxis axis)
    {
        var segments = _host!.TimelineSegments;
        if (segments.Count == 0) return;

        // Curves and bars share the surface. The bars step back so the curves stay readable
        // over them; this multiplies with the focus dimming rather than replacing it.
        bool hasCurves = _host.VisibleSeries.Count > 0;
        if (hasCurves) dc.PushOpacity(CurveBarOpacity);

        if (_host.HasFocusedSource)
        {
            // Stacked, not overlaid. Drawing the focused share opaque *over* the full bar
            // buried the other sources' error and warning bands, which sit on the baseline
            // too — the moment the focused share grew taller than them they disappeared.
            DrawBarSet(dc, axis, segments, BarSetKind.Focus);

            dc.PushOpacity(FocusDimOpacity);
            DrawBarSet(dc, axis, segments, BarSetKind.Remainder);
            dc.Pop();
        }
        else
        {
            DrawBarSet(dc, axis, segments, BarSetKind.Total);
        }

        if (hasCurves) dc.Pop();

        // Bewusst außerhalb des Kurven-Pushs: 0,45 × 0,25 wären 0,11 und damit eine Löschung
        // dessen, wofür diese Balken überhaupt da sind. Sie behalten ihre Deckkraft absolut,
        // nicht multipliziert mit CurveBarOpacity — normalerweise 0,25. Mit Kurven UND Fokus
        // zusammen drückt CurveBarOpacity den Remainder-Abschnitt aber schon auf
        // 0,45 × 0,55 = 0,2475 herunter; 0,25 läge dann nur noch 0,0025 darüber und wäre von
        // Remainder nicht mehr zu unterscheiden. Genau in dieser einen Kombination weicht Outside
        // auf OutsideDimOpacityWithCurvesAndFocus (0,15), damit 0,45 > 0,2475 > 0,15 sichtbar
        // getrennt bleibt.
        //
        // Ohne Auswahl sind alle Außen-Anteile null und der Durchgang zeichnet drei leere
        // Geometrien. Das ist billiger als es aussieht — und vor allem richtiger als eine
        // Abfrage auf ActiveTimeRanges: die Selektion ändert sich sofort, die Segmente erst
        // nach dem entprellten Filterlauf, und in den 150 ms dazwischen würde eine solche
        // Abfrage genau die Balken kürzen, die stehen bleiben sollen.
        double outsideOpacity = hasCurves && _host.HasFocusedSource
            ? OutsideDimOpacityWithCurvesAndFocus
            : OutsideDimOpacity;
        dc.PushOpacity(outsideOpacity);
        DrawBarSet(dc, axis, segments, BarSetKind.Outside);
        dc.Pop();

        DrawCallouts(dc, axis, segments);
    }

    /// <summary>
    /// One stack of bars. All four kinds scale against the same maximum, so a stack of
    /// <c>Focus</c> + <c>Remainder</c> + <c>Outside</c> comes out at the height the plain
    /// <c>Total</c> would have had for that bucket.
    /// </summary>
    private void DrawBarSet(DrawingContext dc, TimeAxis axis,
                            IReadOnlyList<TimelineSegment> segments, BarSetKind kind)
    {
        var plot = PlotArea;
        double barArea = plot.Height - 2;

        var normal  = new StreamGeometry();
        var warning = new StreamGeometry();
        var error   = new StreamGeometry();

        using (var nc = normal.Open())
        using (var wc = warning.Open())
        using (var ec = error.Open())
        {
            foreach (var s in segments)
            {
                int count = kind switch
                {
                    BarSetKind.Focus     => s.FocusCount,
                    BarSetKind.Remainder => s.Count - s.FocusCount,
                    BarSetKind.Outside   => s.OutsideCount,
                    _                    => s.Count,
                };
                if (count <= 0) continue;

                double x0 = axis.XOf(ToUtcTicks(s.StartTime));
                double x1 = axis.XOf(ToUtcTicks(s.EndTime));
                if (x1 < plot.Left - 1 || x0 > plot.Right + 1) continue;

                // Sub-pixel bars would vanish entirely; a minimum of one pixel keeps a
                // lone error in a zoomed-out view visible.
                double w = Math.Max(1, x1 - x0 - 1);

                double h = kind switch
                {
                    BarSetKind.Focus     => BarStackGeometry.SectionHeight(count, s.FocusHeightRatio, barArea),
                    BarSetKind.Remainder => BarStackGeometry.SectionHeight(count, s.HeightRatio - s.FocusHeightRatio, barArea),
                    BarSetKind.Outside   => BarStackGeometry.SectionHeight(count, s.OutsideHeightRatio, barArea),
                    _                    => BarStackGeometry.SectionHeight(count, s.HeightRatio, barArea),
                };

                int errors = kind switch
                {
                    BarSetKind.Focus     => s.FocusErrorCount,
                    BarSetKind.Remainder => s.ErrorCount - s.FocusErrorCount,
                    BarSetKind.Outside   => s.OutsideErrorCount,
                    _                    => s.ErrorCount,
                };
                int warnings = kind switch
                {
                    BarSetKind.Focus     => s.FocusWarningCount,
                    BarSetKind.Remainder => s.WarningCount - s.FocusWarningCount,
                    BarSetKind.Outside   => s.OutsideWarningCount,
                    _                    => s.WarningCount,
                };

                // Errors sit at the foot of their own stack section so a handful among
                // thousands still shows — for the upper sections that foot is the top edge of
                // the stack beneath it, not the plot's baseline. Both baselines come from
                // BarStackGeometry, so they land exactly where the section below stopped.
                double eh = errors   / (double)count * h;
                double wh = warnings / (double)count * h;
                double nh = h - eh - wh;

                double y = kind switch
                {
                    BarSetKind.Remainder => plot.Bottom - BarStackGeometry.SectionHeight(
                                                s.FocusCount, s.FocusHeightRatio, barArea),
                    BarSetKind.Outside   => plot.Bottom - BarStackGeometry.InsideHeight(
                                                s, barArea, _host!.HasFocusedSource),
                    _                    => plot.Bottom,
                };
                y = AddBar(ec, x0, y, w, eh);
                y = AddBar(wc, x0, y, w, wh);
                    AddBar(nc, x0, y, w, nh);
            }
        }

        normal.Freeze();
        warning.Freeze();
        error.Freeze();

        dc.DrawGeometry(Brush("TimelineBarBrush",   Color.FromRgb(0x00, 0x78, 0xD4)), null, normal);
        dc.DrawGeometry(Brush("WarningYellowBrush", Color.FromRgb(0x9D, 0x5D, 0x00)), null, warning);
        dc.DrawGeometry(Brush("ErrorRedBrush",      Color.FromRgb(0xC4, 0x2B, 0x1C)), null, error);
    }

    /// <summary>Adds a bar segment growing upwards from <paramref name="bottom"/>; returns its new top.</summary>
    private static double AddBar(StreamGeometryContext ctx, double x, double bottom, double w, double h)
    {
        if (h < 0.2) return bottom;

        double top = bottom - h;
        ctx.BeginFigure(new Point(x, bottom), isFilled: true, isClosed: true);
        ctx.LineTo(new Point(x, top),         isStroked: false, isSmoothJoin: false);
        ctx.LineTo(new Point(x + w, top),     isStroked: false, isSmoothJoin: false);
        ctx.LineTo(new Point(x + w, bottom),  isStroked: false, isSmoothJoin: false);
        return top;
    }

    /// <summary>
    /// The per-bucket error and warning counts, kept from the old design but only while a
    /// bar is wide enough to carry them — at fine resolutions they would overlap into mush.
    /// </summary>
    private void DrawCallouts(DrawingContext dc, TimeAxis axis, IReadOnlyList<TimelineSegment> segments)
    {
        if (segments.Count == 0) return;

        double barWidth = axis.PixelsPer(ToUtcTicks(segments[0].EndTime) - ToUtcTicks(segments[0].StartTime));
        if (barWidth < CalloutMinBarWidth) return;

        var plot     = PlotArea;
        var errorBr  = Brush("ErrorRedBrush",      Color.FromRgb(0xC4, 0x2B, 0x1C));
        var warnBr   = Brush("WarningYellowBrush", Color.FromRgb(0x9D, 0x5D, 0x00));

        foreach (var s in segments)
        {
            if (s.ErrorCount == 0 && s.WarningCount == 0) continue;

            double x = axis.XOf(ToUtcTicks(s.StartTime)) + 2;
            if (x < plot.Left - barWidth || x > plot.Right) continue;

            double y = plot.Top + 1;
            if (s.ErrorCount > 0)
            {
                var t = Text(s.ErrorCount.ToString("N0"), 11, errorBr);
                dc.DrawText(t, new Point(x, y));
                y += t.Height + 1;
            }
            if (s.WarningCount > 0)
                dc.DrawText(Text(s.WarningCount.ToString("N0"), 11, warnBr), new Point(x, y));
        }
    }

    /// <summary>
    /// Ein Abschnitt eines Streifenbalkens — der Fehleranteil an seinem eigenen Fuß, der Rest
    /// darüber —, von <paramref name="bottom"/> nach oben wachsend. Gibt die neue Oberkante
    /// zurück, damit der Abschnitt außerhalb der Auswahl direkt darauf aufsetzen kann.
    /// </summary>
    private static double AddOverviewSection(DrawingContext dc, int count, int errorCount,
                                             int max, double barArea, double x, double bottom,
                                             double w, Brush normal, Brush error)
    {
        if (count <= 0) return bottom;

        double h = Math.Max(1, count / (double)max * barArea);

        // Colour the error share, not the whole bar. Flagging a bucket red as soon as it held
        // a single error turned the entire strip red on any log with a few percent errors — it
        // read as "everything is broken" while saying nothing about where the errors cluster.
        double eh = errorCount == 0 ? 0 : Math.Max(1, errorCount / (double)count * h);

        // Zero-height rectangles still cost a DrawRectangle call each — a bucket without
        // errors has eh == 0, one made entirely of errors has h - eh == 0, and at up to 400
        // strip buckets redrawn on every mouse move that is up to 800 degenerate calls a frame.
        if (eh > 0)     dc.DrawRectangle(error,  null, new Rect(x, bottom - eh, w, eh));
        if (h - eh > 0) dc.DrawRectangle(normal, null, new Rect(x, bottom - h,  w, h - eh));
        return bottom - h;
    }

    /// <summary>
    /// Ein Pinsel auf <see cref="OutsideDimOpacity"/> heruntergezogen. Einmal je Frame gebaut
    /// statt als Opazitätsschicht gepusht: bei bis zu 400 Streifen-Buckets ist eine Schicht pro
    /// Frame teurer als die Alpha-Beimischung, und bei deckenden Füllungen sieht man keinen
    /// Unterschied.
    /// </summary>
    private static Brush Dimmed(Brush source)
    {
        var dim = source.Clone();
        dim.Opacity = source.Opacity * OutsideDimOpacity;
        dim.Freeze();
        return dim;
    }

    private void DrawOverviewStrip(DrawingContext dc)
    {
        var area   = OverviewArea;
        var subtle = Brush("BgSubtleBrush", Color.FromRgb(0x20, 0x24, 0x28));
        dc.DrawRectangle(subtle, null, area);

        var counts     = _host!.OverviewCount;
        var errors     = _host!.OverviewError;
        var outCounts  = _host!.OverviewOutsideCount;
        var outErrors  = _host!.OverviewOutsideError;

        if (counts.Length > 0 && HasData)
        {
            // Gegen die volle Höhe jedes Buckets skaliert, gewählt plus ausgeschlossen — genau
            // wie im Hauptchart, damit eine Auswahl den Streifen nicht umskaliert.
            int max = 0;
            for (int i = 0; i < counts.Length; i++)
            {
                int full = counts[i] + (i < outCounts.Length ? outCounts[i] : 0);
                if (full > max) max = full;
            }

            if (max > 0)
            {
                var normalBr = Brush("TimelineBarBrush", Color.FromRgb(0x00, 0x78, 0xD4));
                var errorBr  = Brush("ErrorRedBrush",    Color.FromRgb(0xC4, 0x2B, 0x1C));
                var dimNormalBr = Dimmed(normalBr);
                var dimErrorBr  = Dimmed(errorBr);

                double slot    = area.Width / counts.Length;
                double barArea = area.Height - 2;

                for (int i = 0; i < counts.Length; i++)
                {
                    int outside = i < outCounts.Length ? outCounts[i] : 0;
                    if (counts[i] == 0 && outside == 0) continue;

                    double x = area.Left + i * slot;
                    double w = Math.Max(1, slot);

                    double y = AddOverviewSection(dc, counts[i],
                                                  i < errors.Length ? errors[i] : 0,
                                                  max, barArea, x, area.Bottom, w,
                                                  normalBr, errorBr);

                    AddOverviewSection(dc, outside,
                                       i < outErrors.Length ? outErrors[i] : 0,
                                       max, barArea, x, y, w,
                                       dimNormalBr, dimErrorBr);
                }
            }
        }

        // The window rectangle — the whole point of the strip is knowing where you are.
        if (HasData)
        {
            var oAxis = OverviewAxis;
            double x0 = oAxis.XOf(_host.ViewStartUtcTicks);
            double x1 = oAxis.XOf(_host.ViewEndUtcTicks);

            var fill = new SolidColorBrush(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF));
            var pen  = new Pen(Brush("AccentBlueBrush", Color.FromRgb(0x00, 0x78, 0xD4)), 1);
            fill.Freeze();
            pen.Freeze();

            dc.DrawRectangle(fill, pen,
                new Rect(x0, area.Top + 0.5, Math.Max(2, x1 - x0), area.Height - 1));
        }

        dc.DrawLine(new Pen(Brush("BorderMutedBrush", Color.FromRgb(0x30, 0x36, 0x3D)), 1),
                    new Point(0, area.Bottom + 0.5), new Point(area.Width, area.Bottom + 0.5));
    }

    private void DrawSelections(DrawingContext dc, TimeAxis axis)
    {
        var ranges = _host!.ActiveTimeRanges;
        if (ranges.Count == 0) return;

        var plot = PlotArea;
        var fill = new SolidColorBrush(Color.FromArgb(0x30, 0x00, 0x78, 0xD4));
        var pen  = new Pen(new SolidColorBrush(Color.FromArgb(0xFF, 0x00, 0x78, 0xD4)), 1);
        fill.Freeze();
        pen.Freeze();

        // Derived from the ranges on every frame rather than cached as pixel rectangles,
        // which is what kept the old overlays from surviving a resize — let alone a zoom.
        foreach (var r in ranges)
        {
            double x0 = axis.XOf(r.StartUtcTicks);
            double x1 = axis.XOf(r.EndUtcTicks);
            if (x1 < plot.Left || x0 > plot.Right) continue;

            x0 = Math.Max(x0, plot.Left);
            x1 = Math.Min(x1, plot.Right);
            dc.DrawRectangle(fill, pen, new Rect(x0, plot.Top, Math.Max(1, x1 - x0), plot.Height));
        }
    }

    private void DrawDragFeedback(DrawingContext dc)
    {
        if (!_isSelecting) return;

        var plot = PlotArea;
        double x0 = Math.Min(_dragStartX, _dragCurrentX);
        double x1 = Math.Max(_dragStartX, _dragCurrentX);

        var fill = new SolidColorBrush(Color.FromArgb(0x30, 0x00, 0x78, 0xD4));
        fill.Freeze();
        dc.DrawRectangle(fill, new Pen(Brushes.DodgerBlue, 1),
                         new Rect(x0, plot.Top, Math.Max(1, x1 - x0), plot.Height));
    }

    /// <summary>Target grid steps when there are no log buckets to borrow a grid from — enough
    /// resolution on a typical plot width without labels crowding each other before the ~90px
    /// spacing check below even runs.</summary>
    private const int MetricOnlyTargetGridSteps = 12;

    private void DrawAxisLabels(DrawingContext dc, TimeAxis axis)
    {
        if (!HasData) return;

        var segments = _host!.TimelineSegments;

        // Segments come from the log filter pass and stay empty for a metrics-only session — a
        // .blg or PDH-CSV opened with no log file. HasData above is already independent of
        // segments (it reads DataStart/EndUtcTicks, the union of the log and metric stores), so
        // the axis itself is exactly what still knows there is a span to label.
        long bucketTicks = segments.Count > 0
            ? ToUtcTicks(segments[0].EndTime) - ToUtcTicks(segments[0].StartTime)
            : TimeGrid.ChooseWidth(axis.SpanTicks, MetricOnlyTargetGridSteps);
        if (bucketTicks <= 0) return;

        var muted = Brush("TextMutedBrush", Color.FromRgb(0x87, 0x8F, 0x99));
        var pen   = new Pen(Brush("BorderMutedBrush", Color.FromRgb(0x30, 0x36, 0x3D)), 1);
        pen.Freeze();

        string format = LabelFormat(bucketTicks, axis.SpanTicks);
        var plot = PlotArea;
        var axisArea = AxisArea;

        // One label per ~90 px: enough that a label never collides with its neighbour,
        // whatever the bucket width happens to be.
        double minSpacing = 90;
        int step = Math.Max(1, (int)Math.Ceiling(minSpacing / Math.Max(1, axis.PixelsPer(bucketTicks))));

        double lastRight = double.NegativeInfinity;

        foreach (long ticks in AxisLabelTicks(segments, bucketTicks, step, axis))
        {
            double x = axis.XOf(ticks);
            if (x < plot.Left - 1 || x > plot.Right) continue;

            var text = Text(new DateTime(ticks, DateTimeKind.Utc).ToLocalTime().ToString(format,
                                CultureInfo.CurrentCulture), 11, muted);

            double left = x + 2;
            if (left < lastRight + 6) continue;
            if (left + text.Width > axisArea.Right) break;

            dc.DrawLine(pen, new Point(x + 0.5, plot.Top), new Point(x + 0.5, plot.Bottom));
            dc.DrawText(text, new Point(left, axisArea.Top));
            lastRight = left + text.Width;
        }
    }

    /// <summary>
    /// Where to put axis labels. Segment starts when a filter pass produced buckets — they
    /// carry the exact grid the bars are drawn on, unchanged from before this method had two
    /// cases. Otherwise an evenly spaced grid derived straight from the visible span, aligned
    /// to the same wall-clock boundaries FilterSpec/TimeGrid use for bucket edges, so a
    /// metrics-only session is never left with a blank axis just because no filter pass ever
    /// produced a bucket to read a start time from.
    /// </summary>
    private IEnumerable<long> AxisLabelTicks(
        IReadOnlyList<TimelineSegment> segments, long bucketTicks, int step, TimeAxis axis)
    {
        if (segments.Count > 0)
        {
            for (int i = 0; i < segments.Count; i += step)
                yield return ToUtcTicks(segments[i].StartTime);
            yield break;
        }

        long offsetTicks = TimeZoneInfo.Local.GetUtcOffset(new DateTime(
            Math.Clamp(axis.StartUtcTicks, DateTime.MinValue.Ticks, DateTime.MaxValue.Ticks),
            DateTimeKind.Utc)).Ticks;

        long interval = bucketTicks * step;
        long first    = TimeGrid.AlignDown(axis.StartUtcTicks, interval, offsetTicks);

        for (long ticks = first; ticks <= axis.EndUtcTicks; ticks += interval)
            yield return ticks;
    }

    /// <summary>
    /// Picks the shortest label that still disambiguates: seconds are pointless on an
    /// hourly grid, and the date only matters once the window spans more than a day.
    /// </summary>
    private static string LabelFormat(long bucketTicks, long spanTicks)
    {
        if (spanTicks > TimeSpan.TicksPerDay * 2)  return "dd.MM. HH:mm";
        if (bucketTicks >= TimeSpan.TicksPerHour)  return "dd.MM. HH:mm";
        if (bucketTicks >= TimeSpan.TicksPerMinute) return "HH:mm";
        return "HH:mm:ss";
    }

    /// <summary>
    /// Marks where the selected row sits in time.
    /// <para>
    /// A solid line with a head, not a second dotted line: the hover line already uses that
    /// shape, and the two are on screen together whenever the mouse is over the chart. The
    /// head also keeps the marker findable where the bars behind it are dense.
    /// </para>
    /// </summary>
    private void DrawSelectedEntryMarker(DrawingContext dc, TimeAxis axis)
    {
        if (_host!.SelectedEntryUtcTicks is not { } ticks) return;

        var plot = PlotArea;
        double x = axis.XOf(ticks);
        if (x < plot.Left || x > plot.Right) return;

        // Snapped to the pixel grid, or a 1px line lands between two columns and renders
        // as two half-lit ones.
        x = Math.Round(x) + 0.5;

        var brush = Brush("AccentBlueBrush", Color.FromRgb(0x38, 0x8B, 0xFD));
        var pen   = new Pen(brush, 1);
        pen.Freeze();
        dc.DrawLine(pen, new Point(x, plot.Top), new Point(x, plot.Bottom));

        var head = new StreamGeometry();
        using (var c = head.Open())
        {
            c.BeginFigure(new Point(x - 4, plot.Top), true, true);
            c.LineTo(new Point(x + 4, plot.Top), true, false);
            c.LineTo(new Point(x,     plot.Top + 5), true, false);
        }
        head.Freeze();
        dc.DrawGeometry(brush, null, head);
    }

    private void DrawHover(DrawingContext dc, TimeAxis axis)
    {
        if (_hover is not { } p || !HasData || _isSelecting || _isPanning) return;

        var plot = PlotArea;
        if (p.Y < plot.Top || p.Y > plot.Bottom) return;

        var pen = new Pen(Brush("TextMutedBrush", Color.FromRgb(0x87, 0x8F, 0x99)), 1)
        {
            DashStyle = DashStyles.Dot,
        };
        pen.Freeze();
        dc.DrawLine(pen, new Point(p.X + 0.5, plot.Top), new Point(p.X + 0.5, plot.Bottom));

        var segment = SegmentAt(axis, p.X);
        if (segment == null) return;

        // Was der Zeiger zeigt, ist der ganze Balken — der gewählte Anteil und der gedimmte
        // darüber. Die Callout-Zahlen über dem Balken zeigen dagegen nur den Anteil innerhalb
        // der Auswahl; an einer Auswahlkante liefen Tooltip und Callout sonst unerklärt
        // auseinander. Die bezifferte Differenz sagt, wie viel davon nicht in der Zeilenliste
        // landet — deshalb erscheint sie schon, sobald überhaupt etwas außerhalb liegt, nicht
        // erst wenn der ganze Bucket draußen liegt.
        int count    = segment.Count        + segment.OutsideCount;
        int errors   = segment.ErrorCount   + segment.OutsideErrorCount;
        int warnings = segment.WarningCount + segment.OutsideWarningCount;

        string label = $"{segment.StartTime:dd.MM. HH:mm:ss} · {count:N0}";
        if (errors   > 0) label += $" · {errors:N0} err";
        if (warnings > 0) label += $" · {warnings:N0} warn";
        if (segment.OutsideCount > 0) label += $" · {segment.OutsideCount:N0} außerhalb";

        var text = Text(label, 11, Brush("TextPrimaryBrush", Colors.White));

        // Flip to the left of the cursor when the box would run off the right edge.
        double bx = p.X + 8;
        if (bx + text.Width + 8 > ActualWidth) bx = p.X - text.Width - 12;

        var box = new Rect(bx, plot.Top + 2, text.Width + 8, text.Height + 4);
        var bg  = new SolidColorBrush(Color.FromArgb(0xE0, 0x20, 0x24, 0x28));
        bg.Freeze();
        dc.DrawRectangle(bg, new Pen(Brush("BorderDefaultBrush", Color.FromRgb(0x30, 0x36, 0x3D)), 1), box);
        dc.DrawText(text, new Point(box.Left + 4, box.Top + 2));
    }

    private TimelineSegment? SegmentAt(TimeAxis axis, double x)
    {
        long ticks = axis.TicksAt(x);
        foreach (var s in _host!.TimelineSegments)
            if (ticks >= ToUtcTicks(s.StartTime) && ticks < ToUtcTicks(s.EndTime)) return s;
        return null;
    }

    // ── interaction ───────────────────────────────────────────────────────

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        if (!HasData) return;

        var axis = PlotAxis;
        long span = axis.SpanTicks;
        int notches = e.Delta / 120;
        if (notches == 0) return;

        if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0)
        {
            long shift = (long)(span * 0.15) * -notches;
            _host!.SetViewWindow(axis.StartUtcTicks + shift, axis.EndUtcTicks + shift);
        }
        else
        {
            // Zoom about the cursor: the timestamp under the pointer stays put, which is
            // what makes repeated scrolling feel like it is homing in on something.
            double anchor = Math.Clamp((e.GetPosition(this).X - axis.Left) / axis.Width, 0, 1);
            long   at     = axis.StartUtcTicks + (long)(anchor * span);

            double factor = Math.Pow(ZoomPerNotch, -notches);
            long newSpan  = (long)Math.Max(TimeSpan.TicksPerSecond, span * factor);

            _host!.SetViewWindow(at - (long)(anchor * newSpan), at + (long)((1 - anchor) * newSpan));
        }

        e.Handled = true;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (!HasData) return;

        double x = e.GetPosition(this).X;

        if (e.ClickCount == 2) { _host!.FitView(); e.Handled = true; return; }

        if (e.GetPosition(this).Y <= OverviewArea.Bottom)
        {
            _isDraggingWindow = true;
            CentreWindowOn(x);
        }
        else
        {
            _isSelecting  = true;
            _dragStartX   = x;
            _dragCurrentX = x;
        }

        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var p = e.GetPosition(this);
        _hover = p;

        if (_isDraggingWindow)      CentreWindowOn(p.X);
        else if (_isSelecting)      _dragCurrentX = p.X;
        else if (_isPanning)
        {
            var axis = PlotAxis;
            long shift = axis.TicksPer(_lastPanX - p.X);
            _lastPanX  = p.X;
            _host!.SetViewWindow(axis.StartUtcTicks + shift, axis.EndUtcTicks + shift);
        }

        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (_isDraggingWindow)
        {
            _isDraggingWindow = false;
            ReleaseMouseCapture();
            return;
        }

        if (!_isSelecting) return;

        _isSelecting = false;
        ReleaseMouseCapture();

        double x0 = Math.Min(_dragStartX, _dragCurrentX);
        double x1 = Math.Max(_dragStartX, _dragCurrentX);

        if (x1 - x0 >= MinDragPixels)
        {
            var axis = PlotAxis;
            bool additive = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
            _host!.SelectTimeRange(axis.TicksAt(x0), axis.TicksAt(x1), additive);
        }

        InvalidateVisual();
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.ChangedButton != MouseButton.Middle || !HasData) return;

        _isPanning = true;
        _lastPanX  = e.GetPosition(this).X;
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.ChangedButton != MouseButton.Middle || !_isPanning) return;

        _isPanning = false;
        ReleaseMouseCapture();
        e.Handled = true;
    }

    protected override void OnMouseRightButtonDown(MouseButtonEventArgs e)
    {
        _host?.ClearTimeRanges();
        e.Handled = true;
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        _hover = null;
        InvalidateVisual();
    }

    /// <summary>Moves the view window so it is centred on the overview position clicked.</summary>
    private void CentreWindowOn(double x)
    {
        var axis = PlotAxis;
        long half = axis.SpanTicks / 2;
        long at   = OverviewAxis.TicksAt(x);
        _host!.SetViewWindow(at - half, at + half);
    }

    // ── helpers ───────────────────────────────────────────────────────────

    private static long ToUtcTicks(DateTime local)
        => DateTime.SpecifyKind(local, DateTimeKind.Local).ToUniversalTime().Ticks;

    private Brush Brush(string resourceKey, Color fallback)
    {
        if (TryFindResource(resourceKey) is Brush b) return b;
        if (Application.Current?.Resources[resourceKey] is Brush appBrush) return appBrush;

        var solid = new SolidColorBrush(fallback);
        solid.Freeze();
        return solid;
    }

    private FormattedText Text(string value, double size, Brush brush) => new(
        value, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
        new Typeface(FontFamily, FontStyle, FontWeight, FontStretch),
        size, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);
}
