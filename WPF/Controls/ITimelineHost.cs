using LumeLite.Core.Metrics;
using LumeLite.Core.Models;
using LumeLite.Core.Storage;

namespace LumeLite.WPF.Controls;

/// <summary>
/// What the timeline needs from whatever view model it is placed in front of.
/// <para>
/// The control used to reach into its <c>DataContext</c> by reflection to avoid a
/// compile-time dependency on <c>MainViewModel</c>. That goal is right — the control
/// should not know the application's view model — but reflection paid for it with a
/// coupling no compiler checks, which a rename breaks silently. An interface keeps the
/// decoupling and gets the checking back.
/// </para>
/// <para>
/// Everything here is in UTC ticks, matching <see cref="TimeRange"/> and the store.
/// Conversion to local time happens only where text is drawn.
/// </para>
/// </summary>
public interface ITimelineHost
{
    /// <summary>Buckets covering the current view window, newest filter pass.</summary>
    IReadOnlyList<TimelineSegment> TimelineSegments { get; }

    /// <summary>Coarse counts over the whole data span, for the overview strip.</summary>
    int[] OverviewCount { get; }
    int[] OverviewError { get; }

    /// <summary>
    /// Dieselben Zählungen für alles, was die Zeitauswahl ausschließt — der gedimmte Anteil
    /// jedes Streifenbalkens. Getrennt statt aufsummiert, weil der Streifen beide Anteile
    /// gleichzeitig zeigt.
    /// </summary>
    int[] OverviewOutsideCount { get; }
    int[] OverviewOutsideError { get; }

    /// <summary>Time ranges the user has selected; drawn as overlays, combined with OR.</summary>
    IReadOnlyList<TimeRange> ActiveTimeRanges { get; }

    /// <summary>Full span of the loaded data. Equal bounds mean "nothing timestamped".</summary>
    long DataStartUtcTicks { get; }
    long DataEndUtcTicks   { get; }

    /// <summary>The visible window. Never wider than the data span, never zero-width.</summary>
    long ViewStartUtcTicks { get; }
    long ViewEndUtcTicks   { get; }

    /// <summary>Bucket width pinned by the user, in ticks; 0 lets the grid choose.</summary>
    long BucketWidthTicks { get; set; }

    /// <summary>
    /// True while one source is highlighted. The chart asks the host rather than inferring
    /// it from the buckets — a focused source with no rows in the current window would
    /// otherwise switch the dimming off again.
    /// </summary>
    bool HasFocusedSource { get; }

    /// <summary>
    /// Where the selected row sits on the axis, or null when nothing is selected or the
    /// selected row carries no timestamp. Read straight from the selection rather than from
    /// the buckets, so the marker keeps its exact position instead of snapping to a bucket.
    /// </summary>
    long? SelectedEntryUtcTicks { get; }

    /// <summary>
    /// Curves to draw, in legend order. One interface for both kinds of data rather than a
    /// second one, because the chart puts them on the very same <see cref="TimeAxis"/>.
    /// </summary>
    IReadOnlyList<MetricSeriesView> VisibleSeries { get; }

    /// <summary>Raised when the set of curves or their data changed.</summary>
    event Action? MetricsChanged;

    void SetViewWindow(long startUtcTicks, long endUtcTicks);

    /// <summary>Resets the window to the full data span.</summary>
    void FitView();

    /// <summary>Filters to a time range — replacing the selection, or adding to it.</summary>
    void SelectTimeRange(long startUtcTicks, long endUtcTicks, bool additive);

    void ClearTimeRanges();

    /// <summary>
    /// Raised whenever the view window, the selection or the buckets changed. Selection
    /// changes fire it immediately rather than waiting for the debounced filter pass, so
    /// the overlay appears under the cursor without a visible lag.
    /// </summary>
    event Action? TimelineChanged;
}
