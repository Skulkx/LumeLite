using System.Collections.Concurrent;
using System.Text;
using LumeLite.Core.Models;

namespace LumeLite.Core.Storage;

/// <summary>
/// Evaluates a <see cref="FilterSpec"/> over a <see cref="LogStore"/>.
/// Replaces the old ICollectionView.Filter delegate, which ran one virtual call per
/// entry synchronously on the UI thread, and folds the timeline and scrollbar
/// density into the same pass instead of giving each its own full scan.
/// </summary>
public static class FilterEngine
{
    private const int MinItemsPerPartition = 32 * 1024;

    /// <summary>
    /// Ceiling on timeline buckets. A pinned width of one second over a month-wide view
    /// would otherwise ask for millions of buckets — more than the control can draw and
    /// enough for the per-partition arrays to dominate the scan.
    /// </summary>
    private const int MaxTimelineBuckets = 4096;

    public static FilterResult Apply(LogStore store, FilterSpec spec, CancellationToken ct = default)
    {
        int total = store.TotalCount;
        if (total == 0) return FilterResult.Empty;

        // 1. Time ranges become index ranges via binary search, so the scan never tests a
        //    timestamp. Everything still gets visited though: the ranges outside the selection
        //    supply the dimmed bars that let the timeline keep its periphery.
        var segments = ResolveSegments(store, spec, total);

        // 2. Category ids matching the text are resolved once per slice, turning the
        //    per-entry category test into an int comparison.
        var categoryHits = ResolveCategoryIds(store, spec);

        byte[]? pattern = spec.Text is null ? null : Encoding.UTF8.GetBytes(spec.Text);
        bool patternIsAscii = pattern != null && AsciiPattern.IsAscii(pattern);
        var asciiPattern = patternIsAscii ? new AsciiPattern(pattern!) : default;

        var timeline = ComputeTimelineGeometry(store, spec);
        var overview = ComputeOverviewGeometry(store, spec);

        var partitions = BuildPartitions(segments, total);
        var results    = new PartitionResult[partitions.Count];

        var options = new ParallelOptions
        {
            CancellationToken      = ct,
            MaxDegreeOfParallelism = partitions.Count == 1 ? 1 : Environment.ProcessorCount,
        };

        Parallel.For(0, partitions.Count, options, p =>
        {
            results[p] = ScanPartition(store, spec, partitions[p], categoryHits,
                                       pattern, patternIsAscii, asciiPattern,
                                       timeline, overview, ct);
        });

        return Combine(results, spec, timeline, overview, total);
    }

    // ── candidate index ranges ────────────────────────────────────────────

    /// <summary>
    /// Ein Kandidatenbereich als Index-Intervall. <paramref name="InSelection"/> unterscheidet
    /// die Zeilen, die der Benutzer gefiltert hat, von denen, die nur noch die Peripherie der
    /// Timeline zeichnen — beide werden gescannt, aber nur die ersten zählen als Treffer.
    /// </summary>
    private readonly record struct Segment(int Start, int End, bool InSelection);

    private static List<Segment> ResolveSegments(LogStore store, FilterSpec spec, int total)
    {
        if (spec.TimeRanges.Count == 0)
            return [new Segment(0, total, true)];

        var selected = new List<Segment>();

        // Entries without a timestamp always pass the time filter — this preserves
        // the old FilterEntry, which only tested entries where Timestamp.HasValue.
        if (store.NoTimestampCount > 0) selected.Add(new Segment(0, store.NoTimestampCount, true));

        var ranges = spec.TimeRanges
            .Select(r => new Segment(store.LowerBound(r.StartUtcTicks),
                                     store.UpperBound(r.EndUtcTicks), true))
            .Where(s => s.End > s.Start)
            .OrderBy(s => s.Start)
            .ToList();

        // Overlapping selections must not yield duplicate rows
        foreach (var r in ranges)
        {
            if (selected.Count > 0 && r.Start <= selected[^1].End)
                selected[^1] = new Segment(selected[^1].Start,
                                           Math.Max(selected[^1].End, r.End), true);
            else
                selected.Add(r);
        }

        // Die Lücken dazwischen und das Endstück dahinter. Sie tragen die gedimmten Balken
        // außerhalb der Auswahl, also muss der Scan sie besuchen — er darf sie nur nicht in die
        // Zeilenliste lassen. Zusammen mit den selektierten Stücken decken sie [0, total)
        // genau einmal ab; darauf verlässt sich die Zählung.
        var all = new List<Segment>(selected.Count * 2 + 1);
        int at = 0;
        foreach (var s in selected)
        {
            if (s.Start > at) all.Add(new Segment(at, s.Start, false));
            all.Add(s);
            at = s.End;
        }
        if (at < total) all.Add(new Segment(at, total, false));

        return all;
    }

    private static List<Segment> BuildPartitions(List<Segment> segments, int candidates)
    {
        int workers = Math.Max(1, Math.Min(Environment.ProcessorCount, candidates / MinItemsPerPartition));
        if (workers == 1) return segments;

        int target = Math.Max(MinItemsPerPartition, candidates / workers);
        var parts  = new List<Segment>();

        foreach (var seg in segments)
        {
            int at = seg.Start;
            while (at < seg.End)
            {
                int end = Math.Min(seg.End, at + target);
                parts.Add(new Segment(at, end, seg.InSelection));
                at = end;
            }
        }
        return parts;
    }

    /// <summary>
    /// In welchen Bucket ein Zeitstempel fällt, oder -1 außerhalb des Rasters. Beide Enden
    /// brauchen eine Prüfung:
    ///   · unten — Integer-Division schneidet zur Null hin ab, ein Zeitstempel bis zu einer
    ///     Breite *vor* dem Raster landete sonst in Bucket 0. Unerreichbar, solange das Raster
    ///     immer am Store-Minimum begann; mit einem Sichtfenster ist es der Normalfall.
    ///   · oben — der Index bleibt long bis nach der Bereichsprüfung, weil ein weit entfernter
    ///     Zeitstempel über einer schmalen Breite int überschreiten und in einen gültigen
    ///     Bucket zurückklappen kann.
    /// </summary>
    private static int BucketIndexOf(long ticks, in BucketGeometry grid, int count)
    {
        if (grid.Width <= 0) return -1;

        long delta = ticks - grid.Start;
        if (delta < 0) return -1;

        long b = delta / grid.Width;
        return (ulong)b < (ulong)count ? (int)b : -1;
    }

    // ── the scan ──────────────────────────────────────────────────────────

    private sealed class PartitionResult
    {
        public int[] Indices = [];
        public int   Count;
        public int[] BucketCount   = [];
        public int[] BucketError   = [];
        public int[] BucketWarning = [];
        public int[] OverviewCount = [];
        public int[] OverviewError = [];
        public int[] DensityError   = [];
        public int[] DensityWarning = [];
        public int[] FocusCount   = [];
        public int[] FocusError   = [];
        public int[] FocusWarning = [];
        public int[] OutsideBucketCount   = [];
        public int[] OutsideBucketError   = [];
        public int[] OutsideBucketWarning = [];
        public int[] OutsideOverviewCount = [];
        public int[] OutsideOverviewError = [];
    }

    private static PartitionResult ScanPartition(
        LogStore store, FilterSpec spec, Segment segment,
        Dictionary<int, HashSet<int>>? categoryHits,
        byte[]? pattern, bool patternIsAscii, AsciiPattern asciiPattern,
        BucketGeometry timeline, BucketGeometry overview,
        CancellationToken ct)
    {
        int buckets = timeline.Count;
        int oBuckets = overview.Count;
        int slots   = spec.DensitySlots;

        var result = new PartitionResult
        {
            Indices        = new int[segment.InSelection
                                  ? Math.Min(segment.End - segment.Start, 4096)
                                  : 0],
            BucketCount    = new int[buckets],
            BucketError    = new int[buckets],
            BucketWarning  = new int[buckets],
            OverviewCount  = new int[oBuckets],
            OverviewError  = new int[oBuckets],
            DensityError   = new int[slots],
            DensityWarning = new int[slots],
            FocusCount     = new int[buckets],
            FocusError     = new int[buckets],
            FocusWarning   = new int[buckets],
            OutsideBucketCount   = new int[buckets],
            OutsideBucketError   = new int[buckets],
            OutsideBucketWarning = new int[buckets],
            OutsideOverviewCount = new int[oBuckets],
            OutsideOverviewError = new int[oBuckets],
        };

        int total = store.TotalCount;

        for (int i = segment.Start; i < segment.End; i++)
        {
            if ((i & 0xFFFF) == 0) ct.ThrowIfCancellationRequested();

            ref readonly var rec = ref store.RecordAt(i);

            // cheapest tests first
            if ((spec.LevelMask & (1u << rec.Level)) == 0) continue;

            var slice = store.SliceAt(i);
            if (slice.SliceIndex < 64 && (spec.VisibleSliceMask & (1UL << slice.SliceIndex)) == 0) continue;

            if (pattern != null)
            {
                bool hit = MatchesText(store, slice, i, in rec, pattern, patternIsAscii, asciiPattern, categoryHits);
                if (hit == spec.NegateText) continue;
            }

            var level = (LogLevel)rec.Level;
            bool isError   = level.IsAtLeastError();
            bool isWarning = level == LogLevel.Warning;

            if (!segment.InSelection)
            {
                // Außerhalb der Auswahl existiert ein Eintrag nur, damit die Timeline ihre
                // Peripherie behält: er speist die gedimmten Balken und sonst nichts.
                // Zeilenliste, Scrollbar-Dichte und Fokus-Aufteilung beschreiben, worauf der
                // Benutzer gefiltert hat, und dürfen ihn deshalb nicht sehen.
                if (rec.HasTimestamp)
                {
                    int tb = BucketIndexOf(rec.TimestampUtcTicks, timeline, buckets);
                    if (tb >= 0)
                    {
                        result.OutsideBucketCount[tb]++;
                        if (isError)        result.OutsideBucketError[tb]++;
                        else if (isWarning) result.OutsideBucketWarning[tb]++;
                    }

                    int oo = BucketIndexOf(rec.TimestampUtcTicks, overview, oBuckets);
                    if (oo >= 0)
                    {
                        result.OutsideOverviewCount[oo]++;
                        if (isError) result.OutsideOverviewError[oo]++;
                    }
                }
                continue;
            }

            if (result.Count == result.Indices.Length)
                Array.Resize(ref result.Indices, Math.Max(8, result.Indices.Length * 2));
            result.Indices[result.Count++] = i;

            if (rec.HasTimestamp)
            {
                int b = BucketIndexOf(rec.TimestampUtcTicks, timeline, buckets);
                if (b >= 0)
                {
                    result.BucketCount[b]++;
                    if (isError)        result.BucketError[b]++;
                    else if (isWarning) result.BucketWarning[b]++;

                    // One comparison per match buys the chart its highlighted overlay
                    // without a second scan over the store.
                    if (slice.SliceIndex == spec.FocusedSliceIndex)
                    {
                        result.FocusCount[b]++;
                        if (isError)        result.FocusError[b]++;
                        else if (isWarning) result.FocusWarning[b]++;
                    }
                }

                int o = BucketIndexOf(rec.TimestampUtcTicks, overview, oBuckets);
                if (o >= 0)
                {
                    result.OverviewCount[o]++;
                    if (isError) result.OverviewError[o]++;
                }
            }

            if (isError || isWarning)
            {
                int slot = total <= 1 ? 0 : (int)((long)i * (slots - 1) / (total - 1));
                if ((uint)slot < (uint)slots)
                {
                    if (isError) result.DensityError[slot]++;
                    else         result.DensityWarning[slot]++;
                }
            }
        }

        return result;
    }

    private static bool MatchesText(LogStore store, LogFileSlice slice, int orderIndex,
                                    in LogRecord rec, byte[] pattern, bool patternIsAscii,
                                    in AsciiPattern asciiPattern,
                                    Dictionary<int, HashSet<int>>? categoryHits)
    {
        int row = RowRef.Row(store.Order[orderIndex]);

        // Message is a sub-region of the raw bytes, so one scan covers what used to be
        // three separate Contains calls over Message, RawLine and Category.
        if (((LogRecordFlags)rec.Flags & LogRecordFlags.MsgInOverflow) == 0)
        {
            if (patternIsAscii)
            {
                if (asciiPattern.IndexIn(slice.RawBytes(row)) >= 0) return true;
            }
            else if (slice.Materialize(row).RawLine
                          .Contains(Encoding.UTF8.GetString(pattern), StringComparison.OrdinalIgnoreCase))
                return true;
        }
        else
        {
            var e = slice.Materialize(row);
            var needle = Encoding.UTF8.GetString(pattern);
            if (e.RawLine.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
                e.Message.Contains(needle, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return categoryHits != null
            && categoryHits.TryGetValue(slice.SliceIndex, out var ids)
            && ids.Contains(rec.CategoryId);
    }

    // ── helpers ───────────────────────────────────────────────────────────

    private static Dictionary<int, HashSet<int>>? ResolveCategoryIds(LogStore store, FilterSpec spec)
    {
        if (spec.Text is null) return null;

        var map = new Dictionary<int, HashSet<int>>();
        foreach (var slice in store.Slices)
        {
            var hits = slice.Strings.FindIdsContaining(spec.Text, StringComparison.OrdinalIgnoreCase);
            if (hits.Count > 0) map[slice.SliceIndex] = new HashSet<int>(hits);
        }
        return map.Count > 0 ? map : null;
    }

    /// <summary>A bucket grid: where it starts, how wide each bucket is, how many there are.</summary>
    private readonly record struct BucketGeometry(long Start, long Width, int Count);

    /// <summary>
    /// The grid for the main chart: the view window if one is set, otherwise the whole
    /// store, snapped to a <see cref="TimeGrid"/> step.
    /// </summary>
    private static BucketGeometry ComputeTimelineGeometry(LogStore store, FilterSpec spec)
    {
        long min = store.MinTimestampUtcTicks;
        long max = store.MaxTimestampUtcTicks;
        if (min > max) return default;                       // nothing carries a timestamp

        long from = spec.HasViewWindow ? spec.ViewStartUtcTicks : min;
        long to   = spec.HasViewWindow ? spec.ViewEndUtcTicks   : max;

        long span = to - from;
        if (span <= 0) return default;

        int budget = Math.Clamp(spec.TimelineBucketCount, 1, MaxTimelineBuckets);

        // A pinned width is honoured only while it stays within the ceiling. Truncating the
        // grid instead would silently show part of the window, which is worse than quietly
        // falling back to a resolution that fits.
        long width = spec.BucketWidthTicks;
        if (width <= 0 || span / width > MaxTimelineBuckets)
            width = TimeGrid.ChooseWidth(span, budget);

        long start = TimeGrid.AlignDown(from, width, spec.AlignmentOffsetTicks);

        // Aligning moves the start backwards, so the grid has to cover that lead-in too;
        // the +1 keeps the partial bucket the window ends in.
        long count = (to - start) / width + 1;
        if (count > MaxTimelineBuckets) count = MaxTimelineBuckets;

        return new BucketGeometry(start, width, (int)count);
    }

    /// <summary>
    /// The grid for the overview strip: always the whole store, at a fixed bucket count and
    /// without wall-clock snapping — it is a coarse locator, not a readable axis.
    /// </summary>
    private static BucketGeometry ComputeOverviewGeometry(LogStore store, FilterSpec spec)
    {
        long min = store.MinTimestampUtcTicks;
        long max = store.MaxTimestampUtcTicks;
        if (min > max || spec.OverviewBucketCount <= 0) return default;

        long span = max - min;
        if (span <= 0) return default;

        return new BucketGeometry(min, Math.Max(1, span / spec.OverviewBucketCount + 1),
                                  spec.OverviewBucketCount);
    }

    private static FilterResult Combine(PartitionResult[] parts, FilterSpec spec,
                                        BucketGeometry timeline, BucketGeometry overview,
                                        int total)
    {
        int count = 0;
        foreach (var p in parts) count += p.Count;

        var indices = new int[count];
        int at = 0;
        foreach (var p in parts)
        {
            Array.Copy(p.Indices, 0, indices, at, p.Count);
            at += p.Count;
        }

        int buckets  = timeline.Count;
        int oBuckets = overview.Count;

        var bucketCount   = new int[buckets];
        var bucketError   = new int[buckets];
        var bucketWarning = new int[buckets];
        var overviewCount = new int[oBuckets];
        var overviewError = new int[oBuckets];
        var overviewOutsideCount = new int[oBuckets];
        var overviewOutsideError = new int[oBuckets];
        var densityError   = new int[spec.DensitySlots];
        var densityWarning = new int[spec.DensitySlots];
        var focusCount   = new int[buckets];
        var focusError   = new int[buckets];
        var focusWarning = new int[buckets];
        var outsideCount   = new int[buckets];
        var outsideError   = new int[buckets];
        var outsideWarning = new int[buckets];

        foreach (var p in parts)
        {
            for (int i = 0; i < buckets; i++)
            {
                bucketCount[i]   += p.BucketCount[i];
                bucketError[i]   += p.BucketError[i];
                bucketWarning[i] += p.BucketWarning[i];
                focusCount[i]   += p.FocusCount[i];
                focusError[i]   += p.FocusError[i];
                focusWarning[i] += p.FocusWarning[i];
                outsideCount[i]   += p.OutsideBucketCount[i];
                outsideError[i]   += p.OutsideBucketError[i];
                outsideWarning[i] += p.OutsideBucketWarning[i];
            }
            for (int i = 0; i < oBuckets; i++)
            {
                overviewCount[i] += p.OverviewCount[i];
                overviewError[i] += p.OverviewError[i];
                overviewOutsideCount[i] += p.OutsideOverviewCount[i];
                overviewOutsideError[i] += p.OutsideOverviewError[i];
            }
            for (int i = 0; i < spec.DensitySlots; i++)
            {
                densityError[i]   += p.DensityError[i];
                densityWarning[i] += p.DensityWarning[i];
            }
        }

        var timelineBuckets = new TimelineBucket[timeline.Width > 0 ? buckets : 0];
        for (int i = 0; i < timelineBuckets.Length; i++)
            timelineBuckets[i] = new TimelineBucket(
                timeline.Start + timeline.Width * i,
                timeline.Start + timeline.Width * (i + 1),
                bucketCount[i], bucketError[i], bucketWarning[i],
                focusCount[i], focusError[i], focusWarning[i],
                outsideCount[i], outsideError[i], outsideWarning[i]);

        return new FilterResult
        {
            Indices        = indices,
            Count          = count,
            Buckets        = timelineBuckets,
            OverviewCount  = overviewCount,
            OverviewError  = overviewError,
            OverviewOutsideCount = overviewOutsideCount,
            OverviewOutsideError = overviewOutsideError,
            DensityError   = densityError,
            DensityWarning = densityWarning,
        };
    }

    // AsciiPattern lebt seit Etappe 2 in einer eigenen Datei: der Byte-Vorfilter der Analyzer
    // braucht dieselbe vektorisierte Suche, und zwei Kopien davon wären der Anfang vom
    // Auseinanderlaufen.
}
