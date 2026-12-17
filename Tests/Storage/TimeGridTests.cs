using LumeLite.Core.Storage;
using Xunit;

namespace LumeLite.Tests.Storage;

public class TimeGridTests
{
    private const long Second = TimeSpan.TicksPerSecond;
    private const long Minute = TimeSpan.TicksPerMinute;
    private const long Hour   = TimeSpan.TicksPerHour;
    private const long Day    = TimeSpan.TicksPerDay;

    // ── ChooseWidth ───────────────────────────────────────────────────────

    [Fact]
    public void Ladder_is_strictly_ascending()
    {
        for (int i = 1; i < TimeGrid.Ladder.Length; i++)
            Assert.True(TimeGrid.Ladder[i] > TimeGrid.Ladder[i - 1],
                $"Ladder[{i}] = {TimeGrid.Ladder[i]} is not above Ladder[{i - 1}] = {TimeGrid.Ladder[i - 1]}");
    }

    [Theory]
    // span,            target, expected width
    [InlineData(60,     60,     1)]      // exactly one bucket per second
    [InlineData(61,     60,     2)]      // one second over the limit steps up
    [InlineData(120,    60,     2)]
    [InlineData(300,    60,     5)]
    [InlineData(3600,   60,     60)]     // one hour at 60 buckets → one minute
    public void ChooseWidth_picks_the_smallest_step_that_fits(int spanSeconds, int target, int expectedSeconds)
    {
        long width = TimeGrid.ChooseWidth(spanSeconds * Second, target);
        Assert.Equal(expectedSeconds * Second, width);
    }

    [Fact]
    public void ChooseWidth_over_a_day_lands_on_fifteen_minutes_at_two_hundred_buckets()
    {
        // 86400 s / 900 s = 96 ≤ 200, while the next step down (5 min) gives 288.
        Assert.Equal(15 * Minute, TimeGrid.ChooseWidth(Day, 200));
    }

    [Fact]
    public void ChooseWidth_doubles_beyond_one_day_rather_than_giving_up()
    {
        // 400 days at 200 buckets: one day yields 400 buckets, two days exactly 200.
        Assert.Equal(2 * Day, TimeGrid.ChooseWidth(400 * Day, 200));

        // Ten years must still terminate on a width that honours the budget.
        long width = TimeGrid.ChooseWidth(3650 * Day, 200);
        Assert.True(width >= Day);
        Assert.True(CeilDiv(3650 * Day, width) <= 200);
    }

    [Fact]
    public void ChooseWidth_never_exceeds_the_bucket_budget()
    {
        foreach (long span in new[] { 1L, Second, 7 * Second, Minute, 91 * Minute, Day, 33 * Day })
        foreach (int target in new[] { 1, 10, 200, 2000 })
        {
            long width = TimeGrid.ChooseWidth(span, target);
            Assert.True(width > 0);
            Assert.True(CeilDiv(span, width) <= target,
                $"span {span}, target {target}: width {width} yields {CeilDiv(span, width)} buckets");
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void ChooseWidth_falls_back_to_one_second_for_an_empty_span(long span)
        => Assert.Equal(Second, TimeGrid.ChooseWidth(span, 200));

    [Fact]
    public void ChooseWidth_tolerates_a_nonsensical_budget()
        => Assert.True(TimeGrid.ChooseWidth(Day, 0) > 0);

    // ── AlignDown ─────────────────────────────────────────────────────────

    [Fact]
    public void AlignDown_snaps_to_the_previous_boundary()
    {
        var t = new DateTime(2026, 8, 3, 12, 7, 33, DateTimeKind.Utc);
        long aligned = TimeGrid.AlignDown(t.Ticks, 5 * Minute, 0);

        Assert.Equal(new DateTime(2026, 8, 3, 12, 5, 0, DateTimeKind.Utc).Ticks, aligned);
    }

    /// <summary>
    /// The whole point of the offset: with a half-hour zone, aligning in UTC would put
    /// an hourly bucket on :30 local. Aligning in the local frame puts it on the hour.
    /// </summary>
    [Fact]
    public void AlignDown_uses_the_local_frame_for_a_half_hour_offset()
    {
        var utc    = new DateTime(2026, 8, 3, 12, 7, 0, DateTimeKind.Utc);
        long offset = new TimeSpan(5, 30, 0).Ticks;          // India Standard Time

        long aligned = TimeGrid.AlignDown(utc.Ticks, Hour, offset);
        var localBoundary = new DateTime(aligned + offset, DateTimeKind.Utc);

        Assert.Equal(0, localBoundary.Minute);
        Assert.Equal(0, localBoundary.Second);
        // 12:07 UTC is 17:37 local; the boundary below is 17:00 local = 11:30 UTC.
        Assert.Equal(new DateTime(2026, 8, 3, 11, 30, 0, DateTimeKind.Utc).Ticks, aligned);
    }

    [Fact]
    public void AlignDown_handles_a_negative_offset()
    {
        var utc     = new DateTime(2026, 8, 3, 12, 7, 0, DateTimeKind.Utc);
        long offset = -new TimeSpan(8, 0, 0).Ticks;          // US Pacific

        long aligned = TimeGrid.AlignDown(utc.Ticks, Hour, offset);

        Assert.Equal(new DateTime(2026, 8, 3, 12, 0, 0, DateTimeKind.Utc).Ticks, aligned);
    }

    [Fact]
    public void AlignDown_never_moves_forward_and_stays_within_one_width()
    {
        var t = new DateTime(2026, 8, 3, 12, 7, 33, DateTimeKind.Utc).Ticks;
        foreach (long width in TimeGrid.Ladder)
        foreach (long offset in new[] { 0L, 2 * Hour, -8 * Hour, new TimeSpan(5, 30, 0).Ticks })
        {
            long aligned = TimeGrid.AlignDown(t, width, offset);
            Assert.True(aligned <= t);
            Assert.True(t - aligned < width);
        }
    }

    [Fact]
    public void AlignDown_is_idempotent()
    {
        var t = new DateTime(2026, 8, 3, 12, 7, 33, DateTimeKind.Utc).Ticks;
        long once  = TimeGrid.AlignDown(t, 15 * Minute, 2 * Hour);
        long twice = TimeGrid.AlignDown(once, 15 * Minute, 2 * Hour);

        Assert.Equal(once, twice);
    }

    [Fact]
    public void AlignDown_leaves_the_value_alone_for_a_nonpositive_width()
    {
        long t = new DateTime(2026, 8, 3, 12, 7, 33, DateTimeKind.Utc).Ticks;
        Assert.Equal(t, TimeGrid.AlignDown(t, 0, 0));
        Assert.Equal(t, TimeGrid.AlignDown(t, -5, 0));
    }

    /// <summary>An offset larger than the timestamp must not wrap into a positive bucket.</summary>
    [Fact]
    public void AlignDown_survives_a_local_value_below_zero()
    {
        long aligned = TimeGrid.AlignDown(Second, Hour, -Day);
        Assert.True(aligned <= Second);
    }

    private static long CeilDiv(long a, long b) => (a + b - 1) / b;
}
