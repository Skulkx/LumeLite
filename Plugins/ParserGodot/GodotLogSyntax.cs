using LumeLite.Core.Storage;

namespace LumeLite.Plugins.Parsers;

/// <summary>
/// Shared byte-level syntax of Godot Engine logs. Godot itself writes no timestamps, but
/// captures piped through wrappers often prepend one; the parser and analyzers both use
/// this helper so a timestamped capture behaves like a native <c>godot.log</c>.
/// </summary>
internal static class GodotLogSyntax
{
    private static readonly ReadOnlyMemory<byte> HandleCrashPrefix = "handle_crash:"u8.ToArray();
    private static readonly ReadOnlyMemory<byte> CrashHandlerPrefix = "CrashHandlerException:"u8.ToArray();

    public static bool TryParseLeadingTimestamp(ReadOnlySpan<byte> line, out int contentStart,
                                                out long utcTicks)
    {
        contentStart = 0;
        utcTicks = LogRecord.NoTimestamp;

        int i = 0;
        bool bracket = line.Length > 0 && line[0] == (byte)'[';
        if (bracket) i = 1;

        if (!TryParseTimestampAt(line, i, out int end, out long ticks)) return false;
        i = end;

        if (bracket)
        {
            if (i >= line.Length || line[i] != (byte)']') return false;
            i++;
        }

        if (i >= line.Length || (line[i] != (byte)' ' && line[i] != (byte)'\t')) return false;
        while (i < line.Length && (line[i] == (byte)' ' || line[i] == (byte)'\t')) i++;
        if (i >= line.Length) return false;

        contentStart = i;
        utcTicks = ticks;
        return true;
    }

    /// <summary>YYYY-MM-DD[T ]HH:mm:ss[.fffffff][Z|±HH:MM] starting at <paramref name="at"/>.</summary>
    private static bool TryParseTimestampAt(ReadOnlySpan<byte> s, int at, out int end, out long ticks)
    {
        end = at;
        ticks = 0;
        if (at < 0 || at + 19 > s.Length) return false;

        if (!Digits(s, at, 4) || s[at + 4] != (byte)'-' ||
            !Digits(s, at + 5, 2) || s[at + 7] != (byte)'-' ||
            !Digits(s, at + 8, 2)) return false;

        byte sep = s[at + 10];
        if (sep != (byte)' ' && sep != (byte)'T') return false;

        if (!Digits(s, at + 11, 2) || s[at + 13] != (byte)':' ||
            !Digits(s, at + 14, 2) || s[at + 16] != (byte)':' ||
            !Digits(s, at + 17, 2)) return false;

        int y  = Num(s, at, 4);
        int mo = Num(s, at + 5, 2);
        int d  = Num(s, at + 8, 2);
        int h  = Num(s, at + 11, 2);
        int mi = Num(s, at + 14, 2);
        int se = Num(s, at + 17, 2);

        if (y < 1601 || y > 9999 || mo < 1 || mo > 12) return false;
        if (d < 1 || d > DateTime.DaysInMonth(y, mo)) return false;
        if (h > 23 || mi > 59 || se > 59) return false;

        int p = at + 19;
        long fractionTicks = 0;
        if (p < s.Length && s[p] == (byte)'.')
        {
            p++;
            int digits = 0;
            long value = 0;
            while (p < s.Length && IsDigit(s[p]))
            {
                if (digits < 7) { value = value * 10 + (s[p] - (byte)'0'); digits++; }
                p++;
            }
            if (digits == 0) return false;
            while (digits < 7) { value *= 10; digits++; }
            fractionTicks = value;
        }

        bool hasOffset = false;
        long offsetTicks = 0;
        if (p < s.Length && (s[p] == (byte)'Z' || s[p] == (byte)'z'))
        {
            hasOffset = true;
            p++;
        }
        else if (p < s.Length && (s[p] == (byte)'+' || s[p] == (byte)'-'))
        {
            bool negative = s[p] == (byte)'-';
            p++;
            if (p + 2 > s.Length || !Digits(s, p, 2)) return false;
            int oh = Num(s, p, 2);
            p += 2;
            if (p < s.Length && s[p] == (byte)':') p++;
            if (p + 2 > s.Length || !Digits(s, p, 2)) return false;
            int om = Num(s, p, 2);
            p += 2;
            if (oh > 14 || om > 59) return false;
            offsetTicks = (oh * 60L + om) * TimeSpan.TicksPerMinute;
            if (negative) offsetTicks = -offsetTicks;
            hasOffset = true;
        }

        var wall = new DateTime(y, mo, d, h, mi, se, DateTimeKind.Utc).AddTicks(fractionTicks);
        long utcTicks = hasOffset
            ? wall.Ticks - offsetTicks
            : DateTime.SpecifyKind(wall, DateTimeKind.Local).ToUniversalTime().Ticks;
        if (utcTicks < 0 || utcTicks > DateTime.MaxValue.Ticks) return false;
        ticks = utcTicks;

        end = p;
        return true;
    }

    public static bool IsDigit(byte b) => b >= (byte)'0' && b <= (byte)'9';

    private static bool Digits(ReadOnlySpan<byte> s, int at, int count)
    {
        if (at < 0 || at + count > s.Length) return false;
        for (int i = 0; i < count; i++)
            if (!IsDigit(s[at + i])) return false;
        return true;
    }

    private static int Num(ReadOnlySpan<byte> s, int at, int count)
    {
        int value = 0;
        for (int i = 0; i < count; i++) value = value * 10 + (s[at + i] - (byte)'0');
        return value;
    }

    /// <summary>First physical line of a record, without the trailing CR/LF.</summary>
    public static ReadOnlySpan<byte> FirstLine(ReadOnlySpan<byte> raw)
    {
        int nl = raw.IndexOf((byte)'\n');
        int end = nl < 0 ? raw.Length : nl;
        if (end > 0 && raw[end - 1] == (byte)'\r') end--;
        return raw[..end];
    }

    /// <summary>Line content with an optional wrapper timestamp removed.</summary>
    public static ReadOnlySpan<byte> Content(ReadOnlySpan<byte> line)
        => TryParseLeadingTimestamp(line, out int start, out _) ? line[start..] : line;

    public static bool StartsWith(ReadOnlySpan<byte> s, ReadOnlySpan<byte> prefix)
        => s.StartsWith(prefix);

    public static bool ContainsNoCase(ReadOnlySpan<byte> s, ReadOnlySpan<byte> needle)
    {
        if (needle.IsEmpty) return true;
        for (int i = 0; i <= s.Length - needle.Length; i++)
        {
            int k = 0;
            while (k < needle.Length && Fold(s[i + k]) == Fold(needle[k])) k++;
            if (k == needle.Length) return true;
        }
        return false;
    }

    private static byte Fold(byte b)
        => b >= (byte)'A' && b <= (byte)'Z' ? (byte)(b + 32) : b;

    public static bool IsCrashHeader(ReadOnlySpan<byte> content)
        => content.StartsWith(HandleCrashPrefix.Span) ||
           content.StartsWith(CrashHandlerPrefix.Span);
}
