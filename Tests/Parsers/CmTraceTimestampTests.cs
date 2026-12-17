using System.Globalization;
using System.Text;
using LumeLite.Plugins.Parsers;
using Xunit;

namespace LumeLite.Tests.Parsers;

public class CmTraceTimestampTests
{
    private static byte[] B(string s) => Encoding.UTF8.GetBytes(s);

    private static DateTime Utc(long ticks) => new(ticks, DateTimeKind.Utc);

    [Fact]
    public void ParsesUsFormatDate()
    {
        Assert.True(CmTraceTimestamp.TryParse(B("07-30-2026"), B("14:23:45.123+000"), out var ticks, out _));
        Assert.Equal(new DateTime(2026, 7, 30, 14, 23, 45, 123, DateTimeKind.Utc), Utc(ticks));
    }

    [Fact]
    public void ParsesWithoutLeadingZeros()
    {
        Assert.True(CmTraceTimestamp.TryParse(B("7-3-2026"), B("9:05:01.000+000"), out var ticks, out _));
        Assert.Equal(new DateTime(2026, 7, 3, 9, 5, 1, DateTimeKind.Utc), Utc(ticks));
    }

    [Fact]
    public void DisambiguatesDayMonthWhenFirstFieldExceedsTwelve()
    {
        // 30-07-2026 can only be dd-MM-yyyy
        Assert.True(CmTraceTimestamp.TryParse(B("30-07-2026"), B("00:00:00.000+000"), out var ticks, out _));
        Assert.Equal(7,  Utc(ticks).Month);
        Assert.Equal(30, Utc(ticks).Day);
    }

    [Fact]
    public void PrefersMonthFirstWhenAmbiguous()
    {
        // 07-08-2026 is valid either way; CMTrace's canonical writer emits MM-dd-yyyy
        Assert.True(CmTraceTimestamp.TryParse(B("07-08-2026"), B("00:00:00.000+000"), out var ticks, out _));
        Assert.Equal(7, Utc(ticks).Month);
        Assert.Equal(8, Utc(ticks).Day);
    }

    [Fact]
    public void AppliesWindowsBiasConvention()
    {
        // Windows defines Bias as UTC = local + Bias
        Assert.True(CmTraceTimestamp.TryParse(B("07-30-2026"), B("14:00:00.000+120"), out var ticks, out var bias));
        Assert.Equal((short)120, bias);
        Assert.Equal(new DateTime(2026, 7, 30, 16, 0, 0, DateTimeKind.Utc), Utc(ticks));
    }

    [Fact]
    public void AppliesNegativeBias()
    {
        Assert.True(CmTraceTimestamp.TryParse(B("07-30-2026"), B("14:00:00.000-060"), out var ticks, out var bias));
        Assert.Equal((short)-60, bias);
        Assert.Equal(new DateTime(2026, 7, 30, 13, 0, 0, DateTimeKind.Utc), Utc(ticks));
    }

    /// <summary>
    /// Verified against a real ConfigMgr log written in Berlin on 2026-07-27.
    /// Berlin is CEST (UTC+2) on that date and the file carries -120, confirming both
    /// the Windows Bias convention (UTC = local + Bias) and that ConfigMgr writes the
    /// effective bias including daylight saving — CET in winter would be -060.
    /// </summary>
    [Fact]
    public void MatchesRealConfigMgrLogFromBerlin()
    {
        Assert.True(CmTraceTimestamp.TryParse(B("07-27-2026"), B("06:27:59.597-120"),
                                              out var ticks, out var bias));

        Assert.Equal((short)-120, bias);
        Assert.Equal(new DateTime(2026, 7, 27, 4, 27, 59, 597, DateTimeKind.Utc), Utc(ticks));
    }

    [Fact]
    public void ToleratesMissingBias()
    {
        Assert.True(CmTraceTimestamp.TryParse(B("07-30-2026"), B("14:00:00.000"), out var ticks, out var bias));
        Assert.Equal((short)0, bias);
        Assert.Equal(new DateTime(2026, 7, 30, 14, 0, 0, DateTimeKind.Utc), Utc(ticks));
    }

    [Fact]
    public void ToleratesMissingMilliseconds()
    {
        Assert.True(CmTraceTimestamp.TryParse(B("07-30-2026"), B("14:00:00+000"), out var ticks, out _));
        Assert.Equal(new DateTime(2026, 7, 30, 14, 0, 0, DateTimeKind.Utc), Utc(ticks));
    }

    [Theory]
    [InlineData("1",       100)]
    [InlineData("12",      120)]
    [InlineData("123",     123)]
    [InlineData("1234",    123)]   // over-precise fractions are truncated, not rounded
    [InlineData("1234567", 123)]
    public void NormalisesFractionalSecondsToMilliseconds(string frac, int expectedMs)
    {
        Assert.True(CmTraceTimestamp.TryParse(B("07-30-2026"), B($"14:00:00.{frac}+000"), out var ticks, out _));
        Assert.Equal(expectedMs, Utc(ticks).Millisecond);
    }

    [Fact]
    public void HandlesLeapDay()
    {
        Assert.True(CmTraceTimestamp.TryParse(B("02-29-2024"), B("00:00:00.000+000"), out var ticks, out _));
        Assert.Equal(new DateTime(2024, 2, 29, 0, 0, 0, DateTimeKind.Utc), Utc(ticks));
    }

    [Fact]
    public void RejectsNonLeapDay()
        => Assert.False(CmTraceTimestamp.TryParse(B("02-29-2026"), B("00:00:00.000+000"), out _, out _));

    [Theory]
    [InlineData("",           "14:00:00.000+000")]
    [InlineData("07-30-2026", "")]
    [InlineData("13-45-2026", "14:00:00.000+000")]   // neither field can be a month
    [InlineData("07-30-2026", "25:00:00.000+000")]   // hour out of range
    [InlineData("07-30-2026", "14:60:00.000+000")]   // minute out of range
    [InlineData("07-30-2026", "14:00:61.000+000")]   // second out of range
    [InlineData("not-a-date", "14:00:00.000+000")]
    [InlineData("07-30-2026", "no-time")]
    [InlineData("07-30",      "14:00:00.000+000")]   // missing year
    [InlineData("07-30-1500", "14:00:00.000+000")]   // year before 1601
    public void RejectsMalformedInput(string date, string time)
        => Assert.False(CmTraceTimestamp.TryParse(B(date), B(time), out _, out _));

    /// <summary>
    /// Regression for the core bug: DateTime.TryParse without a CultureInfo returned
    /// false under de-DE for every CMTrace entry, because "07-30-2026" is invalid there.
    /// The result was Timestamp = null throughout — no timeline, no time sorting,
    /// no cross-file correlation on any German machine.
    /// </summary>
    [Theory]
    [InlineData("de-DE")]
    [InlineData("en-US")]
    [InlineData("ja-JP")]
    [InlineData("ar-SA")]
    [InlineData("th-TH")]   // Buddhist calendar
    public void IsCultureIndependent(string culture)
    {
        var prevCulture   = CultureInfo.CurrentCulture;
        var prevUiCulture = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentCulture   = CultureInfo.GetCultureInfo(culture);
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);

            Assert.True(CmTraceTimestamp.TryParse(B("07-30-2026"), B("14:23:45.123+000"), out var ticks, out _));
            Assert.Equal(new DateTime(2026, 7, 30, 14, 23, 45, 123, DateTimeKind.Utc), Utc(ticks));
        }
        finally
        {
            CultureInfo.CurrentCulture   = prevCulture;
            CultureInfo.CurrentUICulture = prevUiCulture;
        }
    }
}
