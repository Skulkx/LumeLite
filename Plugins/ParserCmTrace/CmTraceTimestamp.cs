namespace LumeLite.Plugins.Parsers;

/// <summary>
/// Parses CMTrace's <c>date="MM-dd-yyyy"</c> and <c>time="HH:mm:ss.fff±bbb"</c>
/// fields by digit arithmetic.
/// <para>
/// Never use DateTime.Parse here. CMTrace writes the date in a fixed US layout
/// regardless of the writing machine's locale, so a culture-sensitive parse fails
/// on any machine whose culture reads "07-30-2026" as day-month — which silently
/// stripped the timestamp off every entry on German systems.
/// </para>
/// </summary>
public static class CmTraceTimestamp
{
    /// <summary>
    /// The trailing number in the time field is the Windows
    /// TIME_ZONE_INFORMATION.Bias, defined as <c>UTC = local + Bias</c> — the
    /// opposite sign of a colloquial UTC offset.
    /// <para>
    /// Confirmed against a real ConfigMgr log written in Berlin on 2026-07-27:
    /// <c>time="06:27:59.597-120" date="07-27-2026"</c>. Berlin is CEST (UTC+2) on
    /// that date, and 06:27:59 local is 04:27:59 UTC — which is what adding the
    /// -120 bias yields. ConfigMgr therefore writes the effective bias including
    /// daylight saving (CET in winter would be -060).
    /// See CmTraceTimestampTests.MatchesRealConfigMgrLogFromBerlin.
    /// </para>
    /// </summary>
    public const bool BiasIsWindowsConvention = true;

    private const int MinYear = 1601;
    private const int MaxYear = 9999;

    public static bool TryParse(ReadOnlySpan<byte> date, ReadOnlySpan<byte> time,
                                out long utcTicks, out short biasMinutes)
    {
        utcTicks    = 0;
        biasMinutes = 0;

        if (!TryParseDate(date, out int year, out int month, out int day)) return false;
        if (!TryParseTime(time, out int h, out int m, out int s, out int ms, out biasMinutes)) return false;

        if (month < 1 || month > 12) return false;
        if (day   < 1 || day   > DateTime.DaysInMonth(year, month)) return false;
        if (h > 23 || m > 59 || s > 59) return false;

        var local = new DateTime(year, month, day, h, m, s, ms, DateTimeKind.Unspecified);
        utcTicks  = BiasIsWindowsConvention
                  ? local.Ticks + biasMinutes * TimeSpan.TicksPerMinute
                  : local.Ticks - biasMinutes * TimeSpan.TicksPerMinute;
        return true;
    }

    private static bool TryParseDate(ReadOnlySpan<byte> s, out int year, out int month, out int day)
    {
        year = month = day = 0;

        int i = 0;
        if (!ReadInt(s, ref i, out int a) || !Expect(s, ref i, (byte)'-')) return false;
        if (!ReadInt(s, ref i, out int b) || !Expect(s, ref i, (byte)'-')) return false;
        if (!ReadInt(s, ref i, out year)) return false;
        if (year < MinYear || year > MaxYear) return false;

        // CMTrace's canonical writer emits MM-dd-yyyy. Some writers emit dd-MM-yyyy;
        // a first field above 12 can only be a day, so use that to disambiguate.
        if (a > 12 && b <= 12) { day = a;   month = b; }
        else                   { month = a; day   = b; }
        return true;
    }

    private static bool TryParseTime(ReadOnlySpan<byte> s, out int h, out int m, out int sec,
                                     out int ms, out short bias)
    {
        h = m = sec = ms = 0;
        bias = 0;

        int i = 0;
        if (!ReadInt(s, ref i, out h)   || !Expect(s, ref i, (byte)':')) return false;
        if (!ReadInt(s, ref i, out m)   || !Expect(s, ref i, (byte)':')) return false;
        if (!ReadInt(s, ref i, out sec)) return false;

        if (i < s.Length && s[i] == (byte)'.')
        {
            i++;
            int start = i;
            if (!ReadInt(s, ref i, out int frac)) return false;
            int digits = i - start;
            while (digits > 3) { frac /= 10; digits--; }   // truncate, matching CMTrace's own display
            while (digits < 3) { frac *= 10; digits++; }
            ms = frac;
        }

        if (i < s.Length && (s[i] == (byte)'+' || s[i] == (byte)'-'))
        {
            bool negative = s[i] == (byte)'-';
            i++;
            if (!ReadInt(s, ref i, out int b)) return false;
            if (b > short.MaxValue) return false;
            bias = (short)(negative ? -b : b);
        }

        return true;
    }

    private static bool ReadInt(ReadOnlySpan<byte> s, ref int i, out int value)
    {
        value = 0;
        int start = i;
        while (i < s.Length && s[i] >= (byte)'0' && s[i] <= (byte)'9')
        {
            value = value * 10 + (s[i] - (byte)'0');
            if (value > 99_999_999) return false;
            i++;
        }
        return i > start;
    }

    private static bool Expect(ReadOnlySpan<byte> s, ref int i, byte c)
    {
        if (i >= s.Length || s[i] != c) return false;
        i++;
        return true;
    }
}
