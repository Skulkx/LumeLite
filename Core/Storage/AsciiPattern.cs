namespace LumeLite.Core.Storage;

/// <summary>
/// Case-insensitive byte search folding ASCII only. Log messages — ConfigMgr's in particular —
/// are English throughout, so this matches OrdinalIgnoreCase in practice; non-ASCII patterns
/// take the string path in their caller.
/// <para>
/// Candidate positions are located with the vectorised IndexOf/IndexOfAny rather than a
/// byte-at-a-time loop: scanning is what dominates a full-store pass, and the naive version
/// ran roughly an order of magnitude slower.
/// </para>
/// </summary>
public readonly struct AsciiPattern
{
    public readonly byte[] Lower;
    public readonly byte   FirstLower;
    public readonly byte   FirstUpper;

    public AsciiPattern(ReadOnlySpan<byte> needle)
    {
        Lower = new byte[needle.Length];
        for (int i = 0; i < needle.Length; i++) Lower[i] = ToLower(needle[i]);
        FirstLower = Lower.Length > 0 ? Lower[0] : (byte)0;
        FirstUpper = ToUpper(FirstLower);
    }

    public int IndexIn(ReadOnlySpan<byte> haystack)
    {
        if (Lower.Length == 0) return 0;

        int offset = 0;
        while (offset + Lower.Length <= haystack.Length)
        {
            var window = haystack[offset..];
            int k = FirstLower == FirstUpper
                ? window.IndexOf(FirstLower)
                : window.IndexOfAny(FirstLower, FirstUpper);
            if (k < 0) return -1;

            offset += k;
            if (offset + Lower.Length > haystack.Length) return -1;

            int j = 1;
            while (j < Lower.Length && ToLower(haystack[offset + j]) == Lower[j]) j++;
            if (j == Lower.Length) return offset;

            offset++;
        }
        return -1;
    }

    public bool ContainsIn(ReadOnlySpan<byte> haystack) => IndexIn(haystack) >= 0;

    public static bool IsAscii(ReadOnlySpan<byte> s)
    {
        foreach (byte b in s) if (b >= 0x80) return false;
        return true;
    }

    private static byte ToLower(byte b) => b >= (byte)'A' && b <= (byte)'Z' ? (byte)(b + 32) : b;
    private static byte ToUpper(byte b) => b >= (byte)'a' && b <= (byte)'z' ? (byte)(b - 32) : b;
}
