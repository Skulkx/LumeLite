using System.Text;
using LumeLite.Core.Models;
using LumeLite.Core.Storage;
using Xunit;

namespace LumeLite.Tests.Storage;

public class FilterEngineTests : IDisposable
{
    private readonly List<string> _temp = new();
    private readonly LogStore _store = new();

    private static readonly string[] Components = ["CcmExec", "PolicyAgent", "UpdatesDeployment", "ContentTransfer"];
    private static readonly LogLevel[] Levels =
        [LogLevel.Info, LogLevel.Warning, LogLevel.Error, LogLevel.Debug, LogLevel.Critical, LogLevel.Unknown, LogLevel.Trace];

    public FilterEngineTests()
    {
        BuildSlice(_store, 0, 3000);
        BuildSlice(_store, 1, 2000);
        _store.RebuildOrder();
    }

    /// <summary>
    /// Deterministic pseudo-random content so failures are reproducible. Takes the target
    /// store explicitly so tests that need a store of their own size (e.g. large enough to
    /// force partition splitting) don't have to grow the shared fixture for everyone else.
    /// </summary>
    private void BuildSlice(LogStore store, int seed, int count)
    {
        var rng = new Random(seed);
        var sb  = new StringBuilder();
        var meta = new List<(long Ticks, LogLevel Level, string Component, int Start, int Len)>();

        var baseTime = new DateTime(2026, 7, 30, 0, 0, 0, DateTimeKind.Utc);

        for (int i = 0; i < count; i++)
        {
            var level = Levels[rng.Next(Levels.Length)];
            var comp  = Components[rng.Next(Components.Length)];
            bool untimed = rng.Next(20) == 0;
            long ticks = untimed
                ? LogRecord.NoTimestamp
                : baseTime.AddSeconds(rng.Next(86_400)).Ticks;

            var text  = $"seed{seed} entry {i} {(rng.Next(3) == 0 ? "FAILURE detected" : "operation ok")} tail";
            int start = sb.Length;
            sb.Append(text).Append('\n');
            meta.Add((ticks, level, comp, start, text.Length));
        }

        var path = Path.Combine(Path.GetTempPath(), $"mlv2-{Guid.NewGuid():N}.log");
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
        _temp.Add(path);

        var mapped = MappedLogFile.Open(path);
        int index  = store.ReserveSliceIndex();
        var slice  = new LogFileSlice(index, path, mapped, "Test");

        foreach (var (ticks, level, comp, start, len) in meta)
        {
            slice.Add(new LogRecord
            {
                TimestampUtcTicks = ticks,
                RawOffset = start, RawLength = len,
                MsgStart = 0, MsgLength = (ushort)len,
                Level = (byte)level,
                CategoryId = slice.Intern(Encoding.UTF8.GetBytes(comp)),
            });
        }

        store.PublishSlice(index, slice);
    }

    public void Dispose()
    {
        _store.Dispose();
        foreach (var p in _temp) { try { File.Delete(p); } catch { /* best effort */ } }
    }

    /// <summary>
    /// The reference implementation: exactly the logic MainViewModel.FilterEntry used,
    /// written directly against materialised entries.
    /// </summary>
    private List<int> NaiveReference(FilterSpec spec) => NaiveReference(_store, spec);

    private static List<int> NaiveReference(LogStore store, FilterSpec spec)
    {
        var hits = new List<int>();
        for (int i = 0; i < store.TotalCount; i++)
        {
            var rec   = store.RecordAt(i);
            var slice = store.SliceAt(i);
            var e     = store.MaterializeAt(i);

            if ((spec.LevelMask & (1u << rec.Level)) == 0) continue;
            if (slice.SliceIndex < 64 && (spec.VisibleSliceMask & (1UL << slice.SliceIndex)) == 0) continue;

            if (spec.TimeRanges.Count > 0 && rec.HasTimestamp)
            {
                bool inAny = spec.TimeRanges.Any(r => rec.TimestampUtcTicks >= r.StartUtcTicks &&
                                                      rec.TimestampUtcTicks <= r.EndUtcTicks);
                if (!inAny) continue;
            }

            if (spec.Text != null)
            {
                bool hit = e.Message.Contains(spec.Text, StringComparison.OrdinalIgnoreCase)
                        || e.RawLine.Contains(spec.Text, StringComparison.OrdinalIgnoreCase)
                        || (e.Category?.Contains(spec.Text, StringComparison.OrdinalIgnoreCase) ?? false);
                if (spec.NegateText == hit) continue;
            }

            hits.Add(i);
        }
        return hits;
    }

    private static FilterSpec Spec(uint levels = FilterSpec.AllLevels, ulong sources = ulong.MaxValue,
                                   string? text = null, params TimeRange[] ranges)
    {
        var s = new FilterSpec { LevelMask = levels, VisibleSliceMask = sources };
        s.SetFilterText(text);
        s.TimeRanges.AddRange(ranges);
        return s;
    }

    private static long T(int hour, int minute = 0)
        => new DateTime(2026, 7, 30, hour, minute, 0, DateTimeKind.Utc).Ticks;

    public static IEnumerable<object[]> FilterCombinations()
    {
        uint[] levelMasks =
        [
            FilterSpec.AllLevels,
            FilterSpec.LevelMaskFrom(trace: false, debug: false, info: false, warning: false, error: true,  critical: true,  unknown: false),
            FilterSpec.LevelMaskFrom(trace: false, debug: false, info: false, warning: true,  error: false, critical: false, unknown: false),
            FilterSpec.LevelMaskFrom(trace: false, debug: false, info: false, warning: true,  error: true,  critical: true,  unknown: false),
            FilterSpec.LevelMaskFrom(trace: true,  debug: true,  info: true,  warning: false, error: false, critical: false, unknown: true),
            0,
        ];
        ulong[] sourceMasks = [ulong.MaxValue, 0b01, 0b10, 0];
        string?[] texts     = [null, "FAILURE", "failure", "CcmExec", "!FAILURE", "zzz-no-match", "seed1"];

        foreach (var lm in levelMasks)
            foreach (var sm in sourceMasks)
                foreach (var tx in texts)
                    yield return new object[] { lm, sm, tx ?? string.Empty };
    }

    /// <summary>
    /// The load-bearing test: for every filter combination the engine must select
    /// exactly the same entries as the straightforward implementation.
    /// </summary>
    [Theory]
    [MemberData(nameof(FilterCombinations))]
    public void MatchesNaiveLinqReference(uint levelMask, ulong sourceMask, string text)
    {
        var spec = Spec(levelMask, sourceMask, text.Length == 0 ? null : text);

        var expected = NaiveReference(spec);
        var actual   = FilterEngine.Apply(_store, spec);

        Assert.Equal(expected.Count, actual.Count);
        Assert.Equal(expected, actual.Indices.Take(actual.Count));
    }

    [Fact]
    public void MatchesReferenceWithOneTimeRange()
    {
        var spec = Spec(ranges: new TimeRange(T(6), T(12)));
        var expected = NaiveReference(spec);
        var actual   = FilterEngine.Apply(_store, spec);
        Assert.Equal(expected, actual.Indices.Take(actual.Count));
    }

    [Fact]
    public void MatchesReferenceWithTwoDisjointTimeRanges()
    {
        var spec = Spec(ranges: [new TimeRange(T(2), T(5)), new TimeRange(T(14), T(18))]);
        var expected = NaiveReference(spec);
        var actual   = FilterEngine.Apply(_store, spec);
        Assert.Equal(expected, actual.Indices.Take(actual.Count));
    }

    [Fact]
    public void OverlappingTimeRangesDoNotDuplicateEntries()
    {
        var spec = Spec(ranges: [new TimeRange(T(6), T(12)), new TimeRange(T(10), T(15))]);
        var actual = FilterEngine.Apply(_store, spec);

        var slice = actual.Indices.Take(actual.Count).ToArray();
        Assert.Equal(slice.Length, slice.Distinct().Count());
        Assert.Equal(NaiveReference(spec), slice);
    }

    [Fact]
    public void MatchesReferenceCombiningTimeRangeLevelAndText()
    {
        var spec   = Spec(FilterSpec.LevelMaskFrom(
                              trace: false, debug: false, info: false, warning: true,
                              error: true, critical: true, unknown: false), 0b01, "FAILURE",
                          new TimeRange(T(4), T(20)));
        var actual = FilterEngine.Apply(_store, spec);
        Assert.Equal(NaiveReference(spec), actual.Indices.Take(actual.Count));
    }

    /// <summary>Preserves the old behaviour: an entry with no timestamp is never excluded by a time range.</summary>
    [Fact]
    public void EntriesWithoutTimestampPassTimeRangeFilter()
    {
        var spec = Spec(ranges: new TimeRange(T(6), T(7)));
        var result = FilterEngine.Apply(_store, spec);

        int untimed = 0;
        for (int k = 0; k < result.Count; k++)
            if (!_store.RecordAt(result.Indices[k]).HasTimestamp) untimed++;

        Assert.Equal(_store.NoTimestampCount, untimed);
    }

    [Fact]
    public void LeadingBangNegatesTextFilter()
    {
        var plain    = FilterEngine.Apply(_store, Spec(text: "FAILURE"));
        var negated  = FilterEngine.Apply(_store, Spec(text: "!FAILURE"));
        Assert.Equal(_store.TotalCount, plain.Count + negated.Count);
        Assert.Empty(plain.Indices.Take(plain.Count).Intersect(negated.Indices.Take(negated.Count)));
    }

    [Fact]
    public void TextFilterIsCaseInsensitive()
    {
        Assert.Equal(FilterEngine.Apply(_store, Spec(text: "FAILURE")).Count,
                     FilterEngine.Apply(_store, Spec(text: "failure")).Count);
    }

    [Fact]
    public void TextFilterMatchesCategoryViaInternedIds()
    {
        // "PolicyAgent" appears only as a component, never in the message text
        var result = FilterEngine.Apply(_store, Spec(text: "PolicyAgent"));
        Assert.True(result.Count > 0);
        for (int k = 0; k < result.Count; k++)
            Assert.Equal("PolicyAgent", _store.MaterializeAt(result.Indices[k]).Category);
    }

    [Fact]
    public void NonAsciiPatternStillMatchesViaStringPath()
    {
        var path = Path.Combine(Path.GetTempPath(), $"mlv2-{Guid.NewGuid():N}.log");
        File.WriteAllText(path, "Größe überschritten\nplain ascii\n", new UTF8Encoding(false));
        _temp.Add(path);

        using var store  = new LogStore();
        var mapped = MappedLogFile.Open(path);
        int idx    = store.ReserveSliceIndex();
        var slice  = new LogFileSlice(idx, path, mapped, "Test");
        slice.Add(new LogRecord { RawOffset = 0,  RawLength = 20, MsgStart = 0, MsgLength = 20, Level = (byte)LogLevel.Info });
        slice.Add(new LogRecord { RawOffset = 21, RawLength = 11, MsgStart = 0, MsgLength = 11, Level = (byte)LogLevel.Info });
        store.PublishSlice(idx, slice);
        store.RebuildOrder();

        var result = FilterEngine.Apply(store, Spec(text: "Größe"));
        Assert.Equal(1, result.Count);
        Assert.Equal(0, result.Indices[0]);
    }

    /// <summary>
    /// Regression: Bis zum 10.08.2026 falteten vier Checkboxen sieben Level — Unknown hing an
    /// Info, Critical an Err, Trace an Debug. Mit sieben Pills ist jedes Bit eigenständig,
    /// und genau das wird hier festgenagelt.
    /// </summary>
    [Fact]
    public void EveryLevelHasItsOwnBitAndNoOther()
    {
        foreach (LogLevel level in Enum.GetValues<LogLevel>())
        {
            uint mask = FilterSpec.LevelMaskFrom(
                trace:    level == LogLevel.Trace,
                debug:    level == LogLevel.Debug,
                info:     level == LogLevel.Info,
                warning:  level == LogLevel.Warning,
                error:    level == LogLevel.Error,
                critical: level == LogLevel.Critical,
                unknown:  level == LogLevel.Unknown);

            Assert.Equal(1u << (int)level, mask);
        }
    }

    [Fact]
    public void UnknownNoLongerFollowsInfo()
    {
        uint mask = FilterSpec.LevelMaskFrom(
            trace: false, debug: false, info: true, warning: false,
            error: false, critical: false, unknown: false);

        Assert.Equal(0u, mask & (1u << (int)LogLevel.Unknown));
    }

    [Fact]
    public void CriticalNoLongerFollowsError()
    {
        uint mask = FilterSpec.LevelMaskFrom(
            trace: false, debug: false, info: false, warning: false,
            error: true, critical: false, unknown: false);

        Assert.Equal(0u, mask & (1u << (int)LogLevel.Critical));
    }

    [Fact]
    public void AllSevenTogetherEqualAllLevels()
    {
        uint mask = FilterSpec.LevelMaskFrom(true, true, true, true, true, true, true);
        Assert.Equal(FilterSpec.AllLevels, mask);
    }

    [Fact]
    public void BucketCountsSumToTimedMatchCount()
    {
        var spec   = Spec(text: "FAILURE");
        var result = FilterEngine.Apply(_store, spec);

        int timed = 0;
        for (int k = 0; k < result.Count; k++)
            if (_store.RecordAt(result.Indices[k]).HasTimestamp) timed++;

        Assert.Equal(timed, result.Buckets.Sum(b => b.Count));
    }

    [Fact]
    public void BucketErrorAndWarningCountsAreConsistent()
    {
        var result = FilterEngine.Apply(_store, Spec());
        foreach (var b in result.Buckets)
            Assert.True(b.ErrorCount + b.WarningCount <= b.Count);
    }

    [Fact]
    public void BucketBoundsComeFromTheStoreNotFromTheMatches()
    {
        var all      = FilterEngine.Apply(_store, Spec());
        var narrowed = FilterEngine.Apply(_store, Spec(text: "FAILURE"));

        // The timeline must not rescale while the user types
        Assert.Equal(all.Buckets.Length, narrowed.Buckets.Length);
        Assert.Equal(all.Buckets[0].StartUtcTicks, narrowed.Buckets[0].StartUtcTicks);
        Assert.Equal(all.Buckets[^1].EndUtcTicks,  narrowed.Buckets[^1].EndUtcTicks);
    }

    [Fact]
    public void DensityArrayHasFixedLengthRegardlessOfEntryCount()
    {
        var spec = Spec();
        var result = FilterEngine.Apply(_store, spec);
        Assert.Equal(spec.DensitySlots, result.DensityError.Length);
        Assert.Equal(spec.DensitySlots, result.DensityWarning.Length);
    }

    [Fact]
    public void DensityCountsMatchTheSelectedErrorsAndWarnings()
    {
        var result = FilterEngine.Apply(_store, Spec());

        int errors = 0, warnings = 0;
        for (int k = 0; k < result.Count; k++)
        {
            var level = (LogLevel)_store.RecordAt(result.Indices[k]).Level;
            if (level.IsAtLeastError()) errors++;
            else if (level == LogLevel.Warning) warnings++;
        }

        Assert.Equal(errors,   result.DensityError.Sum());
        Assert.Equal(warnings, result.DensityWarning.Sum());
    }

    [Fact]
    public void ResultIndicesAreAscending()
    {
        var result = FilterEngine.Apply(_store, Spec(text: "entry"));
        for (int k = 1; k < result.Count; k++)
            Assert.True(result.Indices[k] > result.Indices[k - 1]);
    }

    [Fact]
    public void RepeatedRunsAreDeterministic()
    {
        // Partitions are combined by index, so parallelism must not reorder or drop rows
        var spec  = Spec(text: "operation");
        var first = FilterEngine.Apply(_store, spec);

        for (int run = 0; run < 5; run++)
        {
            var again = FilterEngine.Apply(_store, spec);
            Assert.Equal(first.Count, again.Count);
            Assert.Equal(first.Indices.Take(first.Count), again.Indices.Take(again.Count));
        }

        Assert.Equal(NaiveReference(spec), first.Indices.Take(first.Count));
    }

    [Fact]
    public void EmptySpecReturnsEverything()
    {
        var result = FilterEngine.Apply(_store, Spec());
        Assert.Equal(_store.TotalCount, result.Count);
    }

    [Fact]
    public void ZeroLevelMaskReturnsNothing()
        => Assert.Equal(0, FilterEngine.Apply(_store, Spec(levels: 0)).Count);

    [Fact]
    public void NoVisibleSourcesReturnsNothing()
        => Assert.Equal(0, FilterEngine.Apply(_store, Spec(sources: 0)).Count);

    [Fact]
    public void EmptyStoreReturnsEmptyResult()
    {
        using var empty = new LogStore();
        empty.RebuildOrder();
        Assert.Equal(0, FilterEngine.Apply(empty, Spec()).Count);
    }

    [Fact]
    public void TimeRangeMatchingNothingReturnsOnlyUntimedEntries()
    {
        var spec = Spec(ranges: new TimeRange(T(0), T(0)));
        var result = FilterEngine.Apply(_store, spec);
        Assert.Equal(NaiveReference(spec), result.Indices.Take(result.Count));
    }

    [Fact]
    public void HonoursCancellation()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(
            () => FilterEngine.Apply(_store, Spec(), cts.Token));
    }

    // ════ VIEW WINDOW ═════════════════════════════════════════════════════

    private static FilterSpec Viewed(long fromTicks, long toTicks, long pinnedWidth = 0, long offset = 0)
    {
        var s = Spec();
        s.ViewStartUtcTicks    = fromTicks;
        s.ViewEndUtcTicks      = toTicks;
        s.BucketWidthTicks     = pinnedWidth;
        s.AlignmentOffsetTicks = offset;
        return s;
    }

    /// <summary>Timed matches that land inside the grid the result was built on.</summary>
    private int TimedMatchesWithin(FilterResult r)
    {
        if (r.Buckets.Length == 0) return 0;
        long from = r.Buckets[0].StartUtcTicks;
        long to   = r.Buckets[^1].EndUtcTicks;

        int n = 0;
        for (int k = 0; k < r.Count; k++)
        {
            var rec = _store.RecordAt(r.Indices[k]);
            if (rec.HasTimestamp && rec.TimestampUtcTicks >= from && rec.TimestampUtcTicks < to) n++;
        }
        return n;
    }

    [Fact]
    public void WithoutAViewWindowTheGridStillCoversTheWholeStore()
    {
        var result = FilterEngine.Apply(_store, Spec());

        Assert.True(result.Buckets[0].StartUtcTicks  <= _store.MinTimestampUtcTicks);
        Assert.True(result.Buckets[^1].EndUtcTicks   >  _store.MaxTimestampUtcTicks);
    }

    /// <summary>
    /// The point of the whole feature: zooming changes what the timeline draws and
    /// nothing else. The selected rows must be identical.
    /// </summary>
    [Fact]
    public void ViewWindowDoesNotChangeWhichEntriesMatch()
    {
        var wide   = FilterEngine.Apply(_store, Spec());
        var zoomed = FilterEngine.Apply(_store, Viewed(T(6), T(7)));

        Assert.Equal(wide.Count, zoomed.Count);
        Assert.Equal(wide.Indices.Take(wide.Count), zoomed.Indices.Take(zoomed.Count));
    }

    [Fact]
    public void ViewWindowNarrowsTheGridToTheWindow()
    {
        var result = FilterEngine.Apply(_store, Viewed(T(6), T(7)));

        Assert.NotEmpty(result.Buckets);
        Assert.True(result.Buckets[0].StartUtcTicks <= T(6));
        Assert.True(result.Buckets[^1].EndUtcTicks  >= T(7));

        // A one-hour window must not span the whole day the store covers
        Assert.True(result.Buckets[^1].EndUtcTicks - result.Buckets[0].StartUtcTicks
                    < TimeSpan.TicksPerHour * 2);
    }

    [Fact]
    public void EntriesOutsideTheViewWindowLandInNoBucket()
    {
        var result = FilterEngine.Apply(_store, Viewed(T(6), T(7)));

        Assert.Equal(TimedMatchesWithin(result), result.Buckets.Sum(b => b.Count));
        // and the window genuinely excludes something
        Assert.True(result.Buckets.Sum(b => b.Count) < result.Count);
    }

    [Fact]
    public void ZoomingDoesNotChangeTheScrollbarDensity()
    {
        var wide   = FilterEngine.Apply(_store, Spec());
        var zoomed = FilterEngine.Apply(_store, Viewed(T(6), T(7)));

        Assert.Equal(wide.DensityError,   zoomed.DensityError);
        Assert.Equal(wide.DensityWarning, zoomed.DensityWarning);
    }

    // ════ RESOLUTION ══════════════════════════════════════════════════════

    [Fact]
    public void BucketsSnapToWallClockBoundaries()
    {
        var result = FilterEngine.Apply(_store, Viewed(T(6, 37), T(7, 12)));

        long width = result.Buckets[0].EndUtcTicks - result.Buckets[0].StartUtcTicks;
        Assert.Equal(0, result.Buckets[0].StartUtcTicks % width);
    }

    [Fact]
    public void AlignmentOffsetMovesTheGridIntoTheLocalFrame()
    {
        long offset = new TimeSpan(5, 30, 0).Ticks;                 // India Standard Time
        var result  = FilterEngine.Apply(_store, Viewed(T(6), T(12), TimeSpan.TicksPerHour, offset));

        long localStart = result.Buckets[0].StartUtcTicks + offset;
        Assert.Equal(0, localStart % TimeSpan.TicksPerHour);
        // ...which in UTC is deliberately *not* on the hour
        Assert.NotEqual(0, result.Buckets[0].StartUtcTicks % TimeSpan.TicksPerHour);
    }

    [Fact]
    public void PinnedBucketWidthOverridesTheAutomaticChoice()
    {
        var auto   = FilterEngine.Apply(_store, Viewed(T(0), T(23, 59)));
        var pinned = FilterEngine.Apply(_store, Viewed(T(0), T(23, 59), TimeSpan.TicksPerMinute));

        long autoWidth   = auto.Buckets[0].EndUtcTicks   - auto.Buckets[0].StartUtcTicks;
        long pinnedWidth = pinned.Buckets[0].EndUtcTicks - pinned.Buckets[0].StartUtcTicks;

        Assert.Equal(TimeSpan.TicksPerMinute, pinnedWidth);
        Assert.NotEqual(autoWidth, pinnedWidth);
    }

    /// <summary>
    /// A one-tick width over a day would ask for 864 billion buckets. Falling back to an
    /// automatic width is the safe answer; truncating the grid would silently draw only
    /// the first sliver of the window.
    /// </summary>
    [Fact]
    public void AnUnreasonablyFinePinnedWidthFallsBackToAutomatic()
    {
        var result = FilterEngine.Apply(_store, Viewed(T(0), T(23, 59), pinnedWidth: 1));

        long width = result.Buckets[0].EndUtcTicks - result.Buckets[0].StartUtcTicks;
        Assert.True(width > 1);
        Assert.True(result.Buckets[^1].EndUtcTicks >= T(23, 59));
        Assert.InRange(result.Buckets.Length, 1, 4096);
    }

    [Fact]
    public void BucketCountStaysWithinTheCeiling()
    {
        foreach (long width in new[] { 0, TimeSpan.TicksPerSecond, TimeSpan.TicksPerMinute })
        {
            var result = FilterEngine.Apply(_store, Viewed(T(0), T(23, 59), width));
            Assert.InRange(result.Buckets.Length, 1, 4096);
        }
    }

    // ════ OVERVIEW STRIP ══════════════════════════════════════════════════

    [Fact]
    public void OverviewArrayHasTheRequestedLength()
    {
        var spec   = Spec();
        var result = FilterEngine.Apply(_store, spec);

        Assert.Equal(spec.OverviewBucketCount, result.OverviewCount.Length);
        Assert.Equal(spec.OverviewBucketCount, result.OverviewError.Length);
    }

    [Fact]
    public void OverviewCountsSumToEveryTimedMatch()
    {
        var result = FilterEngine.Apply(_store, Spec());

        int timed = 0;
        for (int k = 0; k < result.Count; k++)
            if (_store.RecordAt(result.Indices[k]).HasTimestamp) timed++;

        Assert.Equal(timed, result.OverviewCount.Sum());
    }

    /// <summary>The strip is the map you navigate by while zoomed in, so it must not zoom.</summary>
    [Fact]
    public void OverviewIgnoresTheViewWindow()
    {
        var wide   = FilterEngine.Apply(_store, Spec());
        var zoomed = FilterEngine.Apply(_store, Viewed(T(6), T(7)));

        Assert.Equal(wide.OverviewCount, zoomed.OverviewCount);
        Assert.Equal(wide.OverviewError, zoomed.OverviewError);
    }

    /// <summary>...but it does follow the filter, so it shows where the matches are.</summary>
    [Fact]
    public void OverviewFollowsTheTextFilter()
    {
        var all      = FilterEngine.Apply(_store, Spec());
        var narrowed = FilterEngine.Apply(_store, Spec(text: "FAILURE"));

        Assert.True(narrowed.OverviewCount.Sum() < all.OverviewCount.Sum());
        for (int i = 0; i < all.OverviewCount.Length; i++)
            Assert.True(narrowed.OverviewCount[i] <= all.OverviewCount[i]);
    }

    [Fact]
    public void OverviewErrorsAreASubsetOfOverviewCounts()
    {
        var result = FilterEngine.Apply(_store, Spec());
        for (int i = 0; i < result.OverviewCount.Length; i++)
            Assert.True(result.OverviewError[i] <= result.OverviewCount[i]);
    }

    // ── source focus ──────────────────────────────────────────────────────

    [Fact]
    public void FocusBucketsNeverExceedTheTotals()
    {
        var spec = Spec();
        spec.FocusedSliceIndex = 1;

        var result = FilterEngine.Apply(_store, spec);

        int focusTotal = 0;
        foreach (var b in result.Buckets)
        {
            Assert.True(b.FocusCount   <= b.Count,        "focus count above total");
            Assert.True(b.FocusError   <= b.ErrorCount,   "focus errors above total");
            Assert.True(b.FocusWarning <= b.WarningCount, "focus warnings above total");
            focusTotal += b.FocusCount;
        }

        Assert.True(focusTotal > 0, "slice 1 holds 2000 entries, so some must be counted");
    }

    [Fact]
    public void FocusingEachSliceInTurnSumsToTheTotal()
    {
        int summed = 0;
        foreach (int slice in new[] { 0, 1 })
        {
            var spec = Spec();
            spec.FocusedSliceIndex = slice;
            foreach (var b in FilterEngine.Apply(_store, spec).Buckets) summed += b.FocusCount;
        }

        int total = 0;
        foreach (var b in FilterEngine.Apply(_store, Spec()).Buckets) total += b.Count;

        Assert.Equal(total, summed);
    }

    [Fact]
    public void WithoutFocusTheFocusBucketsStayEmpty()
    {
        var result = FilterEngine.Apply(_store, Spec());   // FocusedSliceIndex defaults to -1

        foreach (var b in result.Buckets)
        {
            Assert.Equal(0, b.FocusCount);
            Assert.Equal(0, b.FocusError);
            Assert.Equal(0, b.FocusWarning);
        }
    }

    [Fact]
    public void FocusIndexOutsideTheStoreCountsNothing()
    {
        var spec = Spec();
        spec.FocusedSliceIndex = 99;

        foreach (var b in FilterEngine.Apply(_store, spec).Buckets) Assert.Equal(0, b.FocusCount);
    }

    [Fact]
    public void FocusDoesNotChangeWhichEntriesMatch()
    {
        var withoutFocus = FilterEngine.Apply(_store, Spec());

        var spec = Spec();
        spec.FocusedSliceIndex = 0;
        var withFocus = FilterEngine.Apply(_store, spec);

        Assert.Equal(withoutFocus.Count, withFocus.Count);
    }

    // ════ PERIPHERIE AUSSERHALB DER AUSWAHL ═══════════════════════════════

    /// <summary>
    /// Der tragende Vergleich: innen plus außen muss je Bucket genau das ergeben, was ein Lauf
    /// ganz ohne Zeitauswahl zählt. Eine Lücke im Komplement sähe im Diagramm wie eine ruhige
    /// Stelle im Log aus, eine Überlappung wie ein Peak — beides fällt hier auf.
    /// </summary>
    private void AssertInsideAndOutsideAddUp(params TimeRange[] ranges)
    {
        var unrestricted = FilterEngine.Apply(_store, Spec());
        var selected     = FilterEngine.Apply(_store, Spec(ranges: ranges));

        Assert.Equal(unrestricted.Buckets.Length, selected.Buckets.Length);

        for (int i = 0; i < unrestricted.Buckets.Length; i++)
        {
            Assert.Equal(unrestricted.Buckets[i].Count,
                         selected.Buckets[i].Count + selected.Buckets[i].OutsideCount);
            Assert.Equal(unrestricted.Buckets[i].ErrorCount,
                         selected.Buckets[i].ErrorCount + selected.Buckets[i].OutsideError);
            Assert.Equal(unrestricted.Buckets[i].WarningCount,
                         selected.Buckets[i].WarningCount + selected.Buckets[i].OutsideWarning);
        }
    }

    [Fact]
    public void OneRangeAddsUp()
        => AssertInsideAndOutsideAddUp(new TimeRange(T(6), T(12)));

    [Fact]
    public void TwoDisjointRangesAddUp()
        => AssertInsideAndOutsideAddUp(new TimeRange(T(2), T(5)), new TimeRange(T(14), T(18)));

    [Fact]
    public void OverlappingRangesAddUp()
        => AssertInsideAndOutsideAddUp(new TimeRange(T(6), T(12)), new TimeRange(T(10), T(15)));

    [Fact]
    public void ARangeCoveringEverythingAddsUp()
        => AssertInsideAndOutsideAddUp(new TimeRange(T(0), T(23, 59)));

    [Fact]
    public void ARangeEntirelyBeforeTheDataAddsUp()
        => AssertInsideAndOutsideAddUp(new TimeRange(T(0) - TimeSpan.TicksPerDay,
                                                    T(0) - TimeSpan.TicksPerHour));

    [Fact]
    public void ARangeEntirelyAfterTheDataAddsUp()
        => AssertInsideAndOutsideAddUp(new TimeRange(T(23, 59) + TimeSpan.TicksPerHour,
                                                    T(23, 59) + TimeSpan.TicksPerDay));

    [Fact]
    public void WithoutATimeRangeNothingCountsAsOutside()
    {
        var result = FilterEngine.Apply(_store, Spec());

        Assert.All(result.Buckets, b =>
        {
            Assert.Equal(0, b.OutsideCount);
            Assert.Equal(0, b.OutsideError);
            Assert.Equal(0, b.OutsideWarning);
        });
    }

    /// <summary>
    /// Die gedimmten Balken sind gefiltert wie alle anderen — nur eben nicht nach Zeit. Was der
    /// Level- oder Textfilter ausblendet, darf in der Peripherie nicht wieder auftauchen.
    /// </summary>
    [Fact]
    public void OutsideCountsStillHonourTheLevelAndTextFilter()
    {
        uint onlyErrors = FilterSpec.LevelMaskFrom(
            trace: false, debug: false, info: false, warning: false,
            error: true, critical: true, unknown: false);

        var unrestricted = FilterEngine.Apply(_store, Spec(onlyErrors, text: "FAILURE"));
        var selected     = FilterEngine.Apply(_store, Spec(onlyErrors, text: "FAILURE",
                                                           ranges: new TimeRange(T(6), T(12))));

        Assert.True(unrestricted.Buckets.Sum(b => b.Count) > 0,
                    "die Vorauswahl muss überhaupt etwas übrig lassen, sonst prüft der Test nichts");

        for (int i = 0; i < unrestricted.Buckets.Length; i++)
            Assert.Equal(unrestricted.Buckets[i].Count,
                         selected.Buckets[i].Count + selected.Buckets[i].OutsideCount);
    }

    /// <summary>
    /// Ein Bucket auf der Auswahlkante trägt beide Anteile — genau der Fall, für den der Chart
    /// die Abschnitte stapelt statt sie übereinanderzulegen. Die Bucket-Breite ist hier
    /// festgenagelt, damit der Test nicht davon abhängt, welches Raster TimeGrid gerade wählt.
    /// </summary>
    [Fact]
    public void ABucketOnTheSelectionEdgeCarriesBothShares()
    {
        var spec = Spec(ranges: new TimeRange(T(6, 7), T(12, 23)));
        spec.ViewStartUtcTicks = T(0);
        spec.ViewEndUtcTicks   = T(23, 59);
        spec.BucketWidthTicks  = TimeSpan.TicksPerHour;

        var result = FilterEngine.Apply(_store, spec);

        Assert.Contains(result.Buckets, b => b.Count > 0 && b.OutsideCount > 0);
    }

    /// <summary>
    /// Eine Auswahl ohne einen einzigen zeitlichen Treffer liefert eine leere Zeilenliste — und
    /// trotzdem den gedimmten Kontext. Genau dafür fällt der alte Frühausstieg weg.
    /// </summary>
    [Fact]
    public void ASelectionWithoutAnyMatchStillCountsTheContext()
    {
        var spec = Spec(ranges: new TimeRange(T(0) - TimeSpan.TicksPerDay * 10,
                                              T(0) - TimeSpan.TicksPerDay * 9));
        var result = FilterEngine.Apply(_store, spec);

        Assert.Equal(_store.NoTimestampCount, result.Count);
        Assert.Equal(0, result.Buckets.Sum(b => b.Count));
        Assert.True(result.Buckets.Sum(b => b.OutsideCount) > 0);
    }

    /// <summary>
    /// Die Peripherie ist reine Anzeige: sie erreicht weder die Zeilenliste noch die
    /// Fehlerdichte, die der Scrollbar-Streifen zeichnet.
    /// </summary>
    [Fact]
    public void OutsideEntriesReachNeitherTheRowListNorTheScrollbarDensity()
    {
        var spec   = Spec(ranges: new TimeRange(T(6), T(12)));
        var result = FilterEngine.Apply(_store, spec);

        Assert.Equal(NaiveReference(spec), result.Indices.Take(result.Count));

        int errors = 0, warnings = 0;
        for (int k = 0; k < result.Count; k++)
        {
            var level = (LogLevel)_store.RecordAt(result.Indices[k]).Level;
            if (level.IsAtLeastError())         errors++;
            else if (level == LogLevel.Warning) warnings++;
        }

        Assert.Equal(errors,   result.DensityError.Sum());
        Assert.Equal(warnings, result.DensityWarning.Sum());
    }

    /// <summary>Der Quellenfokus teilt die Auswahl auf, nicht die Peripherie.</summary>
    [Fact]
    public void FocusCountsStayInsideTheSelection()
    {
        var spec = Spec(ranges: new TimeRange(T(6), T(12)));
        spec.FocusedSliceIndex = 1;

        var result = FilterEngine.Apply(_store, spec);

        foreach (var b in result.Buckets)
            Assert.True(b.FocusCount <= b.Count, "Fokus-Anteil über dem selektierten Anteil");

        Assert.True(result.Buckets.Sum(b => b.FocusCount) > 0,
                    "Slice 1 hält 2000 Einträge, davon müssen welche im Bereich liegen");
    }

    /// <summary>
    /// Die Markierung <c>InSelection</c> muss auch überleben, wenn <c>BuildPartitions</c> ein
    /// einzelnes Segment aufteilt, weil es größer als eine Partition ist — nur dort, mit
    /// mehr als <see cref="FilterEngine"/>s <c>MinItemsPerPartition</c> (32768) Kandidaten,
    /// nimmt der Parallelpfad tatsächlich den Split statt des Kurzschlusses. Die geteilte
    /// Fixture (5000 Einträge) erreicht das nie; deshalb ein eigener, größerer Store, der die
    /// übrigen Tests nicht verlangsamt. Die schmale Auswahl lässt die Periphärie (das
    /// Gegenstück außerhalb) deutlich über die Partitionsgröße wachsen, sodass sie beim Bauen
    /// der Partitionen selbst gesplittet wird — genau der Pfad, den der Review-Befund als
    /// ungetestet markiert hat: ginge die Markierung dort verloren, würden Einträge aus der
    /// Periphärie als Treffer in die Zeilenliste rutschen.
    /// </summary>
    [Fact]
    public void PartitionSplittingPreservesTheInsideOutsideMarker()
    {
        using var store = new LogStore();
        BuildSlice(store, 100, 40_000);
        BuildSlice(store, 101, 40_000);
        store.RebuildOrder();

        Assert.True(store.TotalCount > 65_536,
                    "der Store muss über der doppelten Partitionsgröße liegen, sonst bleibt BuildPartitions beim Kurzschluss");

        var spec = Spec(ranges: new TimeRange(T(6), T(7)));   // schmal: die Periphärie bleibt groß

        var unrestricted = FilterEngine.Apply(store, Spec());
        var selected      = FilterEngine.Apply(store, spec);

        Assert.Equal(unrestricted.Buckets.Length, selected.Buckets.Length);
        for (int i = 0; i < unrestricted.Buckets.Length; i++)
        {
            Assert.Equal(unrestricted.Buckets[i].Count,
                         selected.Buckets[i].Count + selected.Buckets[i].OutsideCount);
            Assert.Equal(unrestricted.Buckets[i].ErrorCount,
                         selected.Buckets[i].ErrorCount + selected.Buckets[i].OutsideError);
            Assert.Equal(unrestricted.Buckets[i].WarningCount,
                         selected.Buckets[i].WarningCount + selected.Buckets[i].OutsideWarning);
        }

        Assert.Equal(NaiveReference(store, spec), selected.Indices.Take(selected.Count));
    }

    /// <summary>
    /// Derselbe Vergleich wie bei den Balken, für den Streifen: er ist die Anzeige, deren
    /// einziger Zweck Peripherie ist, und verlöre sie sonst als Erstes.
    /// </summary>
    [Fact]
    public void OverviewInsideAndOutsideAddUpToTheUnrestrictedRun()
    {
        var unrestricted = FilterEngine.Apply(_store, Spec());
        var selected     = FilterEngine.Apply(_store, Spec(ranges: new TimeRange(T(6), T(12))));

        Assert.Equal(unrestricted.OverviewCount.Length, selected.OverviewOutsideCount.Length);
        Assert.Equal(unrestricted.OverviewError.Length, selected.OverviewOutsideError.Length);

        for (int i = 0; i < unrestricted.OverviewCount.Length; i++)
        {
            Assert.Equal(unrestricted.OverviewCount[i],
                         selected.OverviewCount[i] + selected.OverviewOutsideCount[i]);
            Assert.Equal(unrestricted.OverviewError[i],
                         selected.OverviewError[i] + selected.OverviewOutsideError[i]);
        }
    }

    [Fact]
    public void OverviewOutsideStaysEmptyWithoutATimeRange()
    {
        var result = FilterEngine.Apply(_store, Spec());

        Assert.Equal(result.OverviewCount.Length, result.OverviewOutsideCount.Length);
        Assert.All(result.OverviewOutsideCount, c => Assert.Equal(0, c));
        Assert.All(result.OverviewOutsideError, c => Assert.Equal(0, c));
    }

    /// <summary>Der Streifen ist die Karte, nach der man beim Zoomen navigiert — auch gedimmt.</summary>
    [Fact]
    public void OverviewOutsideIgnoresTheViewWindow()
    {
        var wide = FilterEngine.Apply(_store, Spec(ranges: new TimeRange(T(6), T(12))));

        var zoomedSpec = Spec(ranges: new TimeRange(T(6), T(12)));
        zoomedSpec.ViewStartUtcTicks = T(8);
        zoomedSpec.ViewEndUtcTicks   = T(9);
        var zoomed = FilterEngine.Apply(_store, zoomedSpec);

        Assert.Equal(wide.OverviewOutsideCount, zoomed.OverviewOutsideCount);
        Assert.Equal(wide.OverviewOutsideError, zoomed.OverviewOutsideError);
    }

    [Fact]
    public void OverviewOutsideErrorsAreASubsetOfOverviewOutsideCounts()
    {
        var result = FilterEngine.Apply(_store, Spec(ranges: new TimeRange(T(6), T(12))));

        for (int i = 0; i < result.OverviewOutsideCount.Length; i++)
            Assert.True(result.OverviewOutsideError[i] <= result.OverviewOutsideCount[i]);
    }
}
