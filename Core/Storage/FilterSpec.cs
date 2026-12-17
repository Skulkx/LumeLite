using LumeLite.Core.Models;

namespace LumeLite.Core.Storage;

/// <summary>A time window in UTC ticks; both bounds inclusive.</summary>
public readonly record struct TimeRange(long StartUtcTicks, long EndUtcTicks);

public readonly record struct TimelineBucket(
    long StartUtcTicks, long EndUtcTicks, int Count, int ErrorCount, int WarningCount,
    int FocusCount = 0, int FocusError = 0, int FocusWarning = 0,
    int OutsideCount = 0, int OutsideError = 0, int OutsideWarning = 0);

/// <summary>
/// A fully resolved filter. Everything expensive — which levels, which sources,
/// which byte pattern — is reduced to masks and spans before the scan starts.
/// </summary>
public sealed class FilterSpec
{
    /// <summary>Bit per <see cref="LogLevel"/> ordinal; a set bit means "show".</summary>
    public uint LevelMask { get; set; } = AllLevels;

    /// <summary>Bit per slice index; a set bit means "visible". Slices beyond 64 are always visible.</summary>
    public ulong VisibleSliceMask { get; set; } = ulong.MaxValue;

    /// <summary>
    /// Slice drawn highlighted while every other one is dimmed; -1 means no focus. The
    /// focused slice is counted a second time into the focus buckets during the same scan,
    /// which is what saves the chart a second pass over the store.
    /// <para>
    /// Deliberately not folded into <see cref="VisibleSliceMask"/>: focusing must not
    /// remove a single row from the result.
    /// </para>
    /// </summary>
    public int FocusedSliceIndex { get; set; } = -1;

    /// <summary>Empty means no time restriction. Multiple ranges combine with OR.</summary>
    public List<TimeRange> TimeRanges { get; } = new();

    /// <summary>Substring to require (or, with <see cref="NegateText"/>, to exclude).</summary>
    public string? Text { get; set; }

    public bool NegateText { get; set; }

    /// <summary>Upper bound on timeline buckets when the width is chosen automatically.</summary>
    public int TimelineBucketCount { get; set; } = 200;

    /// <summary>
    /// Timeline view window in UTC ticks. Empty (both zero, or end ≤ start) means the whole
    /// loaded span. This is deliberately separate from <see cref="TimeRanges"/>: zooming
    /// changes what the timeline draws, filtering changes which entries exist.
    /// </summary>
    public long ViewStartUtcTicks { get; set; }
    public long ViewEndUtcTicks   { get; set; }

    public bool HasViewWindow => ViewEndUtcTicks > ViewStartUtcTicks;

    /// <summary>
    /// A bucket width pinned by the user, in ticks; 0 lets <see cref="TimeGrid"/> choose one
    /// that fits <see cref="TimelineBucketCount"/>.
    /// </summary>
    public long BucketWidthTicks { get; set; }

    /// <summary>
    /// The viewer's UTC offset, so buckets start on local wall-clock boundaries rather than
    /// UTC ones. See <see cref="TimeGrid.AlignDown"/>.
    /// </summary>
    public long AlignmentOffsetTicks { get; set; }

    /// <summary>
    /// Buckets for the overview strip, which always spans the whole store regardless of the
    /// view window — that is what makes it usable for navigating while zoomed in.
    /// </summary>
    public int OverviewBucketCount { get; set; } = 400;

    /// <summary>Resolution of the scrollbar density array, in pixel rows.</summary>
    public int DensitySlots { get; set; } = 2000;

    public const uint AllLevels = 0x7F;   // seven LogLevel values

    /// <summary>
    /// Ein Bit je <see cref="LogLevel"/>, jedes von seinem eigenen Schalter gesetzt.
    /// <para>
    /// Bis zum 10.08.2026 falteten vier Checkboxen sieben Level: Critical folgte Error,
    /// Trace folgte Debug, Unknown folgte Info. Mit sieben Pills in der Toolbar entfällt die
    /// Kopplung — bei Logcat sind Verbose und die Puffertrenner (Unknown) eigene Kategorien,
    /// die man einzeln ausblenden will.
    /// </para>
    /// Parameterreihenfolge folgt der Enum-Reihenfolge, damit die Zuordnung ablesbar bleibt.
    /// </summary>
    public static uint LevelMaskFrom(bool trace, bool debug, bool info, bool warning,
                                     bool error, bool critical, bool unknown)
    {
        uint mask = 0;
        if (trace)    mask |= 1u << (int)LogLevel.Trace;
        if (debug)    mask |= 1u << (int)LogLevel.Debug;
        if (info)     mask |= 1u << (int)LogLevel.Info;
        if (warning)  mask |= 1u << (int)LogLevel.Warning;
        if (error)    mask |= 1u << (int)LogLevel.Error;
        if (critical) mask |= 1u << (int)LogLevel.Critical;
        if (unknown)  mask |= 1u << (int)LogLevel.Unknown;
        return mask;
    }

    /// <summary>Parses the toolbar's text box, where a leading '!' inverts the match.</summary>
    public void SetFilterText(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) { Text = null; NegateText = false; return; }
        NegateText = raw.StartsWith('!');
        var body   = NegateText ? raw[1..] : raw;
        Text       = string.IsNullOrWhiteSpace(body) ? null : body;
    }
}

/// <summary>
/// One filter pass: the matching order-indices, plus the timeline buckets, the overview
/// strip and the scrollbar density that used to require their own full scans.
/// </summary>
public sealed class FilterResult
{
    public required int[] Indices { get; init; }
    public required int   Count   { get; init; }

    /// <summary>Buckets covering the view window, at the resolution the spec asked for.</summary>
    public required TimelineBucket[] Buckets { get; init; }

    /// <summary>
    /// Coarse counts over the whole store for the overview strip. Only heights and an
    /// error marker are needed there, so this stays two flat arrays rather than buckets.
    /// The counts honour the filter, so the strip shows where the matches are.
    /// </summary>
    public required int[] OverviewCount { get; init; }
    public required int[] OverviewError { get; init; }

    /// <summary>
    /// Dieselben groben Zählungen für alles, was die Zeitauswahl ausschließt. Getrennt geführt
    /// statt in <see cref="OverviewCount"/> gefaltet, weil der Streifen beide Anteile
    /// gleichzeitig zeigen muss: den gewählten voll deckend, den übrigen gedimmt darüber.
    /// </summary>
    public required int[] OverviewOutsideCount { get; init; }
    public required int[] OverviewOutsideError { get; init; }

    public required int[] DensityError   { get; init; }
    public required int[] DensityWarning { get; init; }

    public static FilterResult Empty { get; } = new()
    {
        Indices = [], Count = 0, Buckets = [],
        OverviewCount = [], OverviewError = [],
        OverviewOutsideCount = [], OverviewOutsideError = [],
        DensityError = [], DensityWarning = [],
    };
}
