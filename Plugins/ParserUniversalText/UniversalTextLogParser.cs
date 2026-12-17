using System.Text.RegularExpressions;
using LumeLite.Core.Interfaces;
using LumeLite.Core.Models;
using LumeLite.Core.Storage;

namespace LumeLite.Plugins.Parsers;

public class UniversalTextLogParser : ILogParser, ISpanLogParser
{
    public string Name => "Universal Text";
    public string Description => "Generic parser for common text-based log formats";
    public IEnumerable<string> SupportedExtensions => new[] { ".log", ".txt", ".out" };
    public int Priority => 0;

    public bool CanParse(string[] firstLines) => true;

    /// <summary>Always true — this is the catch-all every unrecognised file lands on.</summary>
    public bool TryDetect(ReadOnlySpan<byte> head) => true;

    // ════ Span path ═══════════════════════════════════════════════════════
    // Timestamp and level detection by digit/word shape rather than regex, and
    // without DateTime.Parse, so results do not depend on the machine's locale.

    public void ParseBlock(ReadOnlySpan<byte> block, long blockOffset, int firstLineNumber, ILogRecordSink sink)
    {
        int pos  = 0;
        int line = firstLineNumber;

        while (pos < block.Length)
        {
            int nl      = block[pos..].IndexOf((byte)'\n');
            int lineEnd = nl < 0 ? block.Length : pos + nl;
            int trimEnd = lineEnd;
            if (trimEnd > pos && block[trimEnd - 1] == (byte)'\r') trimEnd--;

            if (!IsBlank(block[pos..trimEnd]))
                EmitLine(block[pos..trimEnd], pos, blockOffset, line, sink);

            pos = lineEnd + 1;
            line++;
        }
    }

    private static void EmitLine(ReadOnlySpan<byte> lineSpan, int start, long blockOffset,
                                 int line, ILogRecordSink sink)
    {
        var rec = new LogRecord
        {
            RawPosition       = blockOffset + start,
            RawLength         = lineSpan.Length,
            LineNumber        = line,
            TimestampUtcTicks = LogRecord.NoTimestamp,
            Level             = (byte)LogLevel.Unknown,
            MsgStart          = 0,
            MsgLength         = (ushort)Math.Min(lineSpan.Length, ushort.MaxValue),
        };
        if (lineSpan.Length > ushort.MaxValue) rec.Flags |= (byte)LogRecordFlags.LongMessage;

        if (TryFindTimestamp(lineSpan, out long ticks))
            rec.TimestampUtcTicks = ticks;

        if (TryFindLevel(lineSpan, out LogLevel level, out int levelEnd))
        {
            rec.Level = (byte)level;

            int msgStart = levelEnd;
            while (msgStart < lineSpan.Length &&
                   (lineSpan[msgStart] == (byte)':' || lineSpan[msgStart] == (byte)' ' ||
                    lineSpan[msgStart] == (byte)'-' || lineSpan[msgStart] == (byte)'|'))
                msgStart++;

            if (msgStart < lineSpan.Length && msgStart <= ushort.MaxValue)
            {
                rec.MsgStart  = (ushort)msgStart;
                rec.MsgLength = (ushort)Math.Min(lineSpan.Length - msgStart, ushort.MaxValue);
            }
        }

        sink.Add(in rec);
    }

    private static bool IsBlank(ReadOnlySpan<byte> s)
    {
        foreach (byte b in s)
            if (b != (byte)' ' && b != (byte)'\t') return false;
        return true;
    }

    /// <summary>
    /// Scans for the first position matching one of four known layouts.
    /// Shapes are matched on digits and separators, never handed to a culture-aware parser.
    /// </summary>
    private static bool TryFindTimestamp(ReadOnlySpan<byte> s, out long ticks)
    {
        ticks = 0;

        for (int i = 0; i < s.Length; i++)
        {
            if (!IsDigit(s[i])) continue;

            // yyyy-MM-dd[T ]HH:mm:ss[.fff]
            if (Shape(s, i, "dddd-dd-dd") &&
                i + 10 < s.Length && (s[i + 10] == (byte)' ' || s[i + 10] == (byte)'T') &&
                Shape(s, i + 11, "dd:dd:dd"))
            {
                int y = Num(s, i, 4), mo = Num(s, i + 5, 2), d = Num(s, i + 8, 2);
                int h = Num(s, i + 11, 2), mi = Num(s, i + 14, 2), se = Num(s, i + 17, 2);
                int ms = ReadFraction(s, i + 19);
                return TryBuild(y, mo, d, h, mi, se, ms, out ticks);
            }

            // MM/dd/yyyy HH:mm:ss
            if (Shape(s, i, "dd/dd/dddd") && i + 10 < s.Length && s[i + 10] == (byte)' ' &&
                Shape(s, i + 11, "dd:dd:dd"))
            {
                int mo = Num(s, i, 2), d = Num(s, i + 3, 2), y = Num(s, i + 6, 4);
                return TryBuild(y, mo, d, Num(s, i + 11, 2), Num(s, i + 14, 2), Num(s, i + 17, 2), 0, out ticks);
            }

            // dd.MM.yyyy HH:mm:ss
            if (Shape(s, i, "dd.dd.dddd") && i + 10 < s.Length && s[i + 10] == (byte)' ' &&
                Shape(s, i + 11, "dd:dd:dd"))
            {
                int d = Num(s, i, 2), mo = Num(s, i + 3, 2), y = Num(s, i + 6, 4);
                return TryBuild(y, mo, d, Num(s, i + 11, 2), Num(s, i + 14, 2), Num(s, i + 17, 2), 0, out ticks);
            }

            // HH:mm:ss[.fff] — no date, so anchor to today like the previous implementation did
            if (Shape(s, i, "dd:dd:dd"))
            {
                var today = DateTime.Now;
                int ms = ReadFraction(s, i + 8);
                return TryBuild(today.Year, today.Month, today.Day,
                                Num(s, i, 2), Num(s, i + 3, 2), Num(s, i + 6, 2), ms, out ticks);
            }

            // Skip the rest of this digit run so we do not re-test every offset inside it
            while (i < s.Length && IsDigit(s[i])) i++;
        }
        return false;
    }

    private static int ReadFraction(ReadOnlySpan<byte> s, int at)
    {
        if (at >= s.Length || s[at] != (byte)'.') return 0;
        int i = at + 1, value = 0, digits = 0;
        while (i < s.Length && IsDigit(s[i]) && digits < 9) { value = value * 10 + (s[i] - (byte)'0'); i++; digits++; }
        if (digits == 0) return 0;
        while (digits > 3) { value /= 10; digits--; }
        while (digits < 3) { value *= 10; digits++; }
        return value;
    }

    private static bool TryBuild(int y, int mo, int d, int h, int mi, int se, int ms, out long ticks)
    {
        ticks = 0;
        if (y < 1601 || y > 9999 || mo < 1 || mo > 12) return false;
        if (d < 1 || d > DateTime.DaysInMonth(y, mo))  return false;
        if (h > 23 || mi > 59 || se > 59)              return false;
        // The field is LogRecord.TimestampUtcTicks, so the wall-clock time the log was
        // written in has to be converted, not stored raw. Writing local ticks here made
        // every entry appear shifted by the local UTC offset once LogFileSlice.Materialize
        // read them back as UTC — and put this parser's files hours away from CMTrace and
        // JSON sources on a shared timeline, which is the whole point of merging them.
        // Same convention as LegacyParserAdapter.ToUtcTicks: an unqualified timestamp is
        // local time.
        ticks = DateTime.SpecifyKind(new DateTime(y, mo, d, h, mi, se, ms), DateTimeKind.Local)
                        .ToUniversalTime().Ticks;
        return true;
    }

    /// <summary>Pattern letters: 'd' = digit, anything else = that literal byte.</summary>
    private static bool Shape(ReadOnlySpan<byte> s, int at, string pattern)
    {
        if (at < 0 || at + pattern.Length > s.Length) return false;
        for (int k = 0; k < pattern.Length; k++)
        {
            byte b = s[at + k];
            if (pattern[k] == 'd') { if (!IsDigit(b)) return false; }
            else if (b != (byte)pattern[k]) return false;
        }
        return true;
    }

    private static int Num(ReadOnlySpan<byte> s, int at, int len)
    {
        int v = 0;
        for (int k = 0; k < len; k++) v = v * 10 + (s[at + k] - (byte)'0');
        return v;
    }

    private static bool IsDigit(byte b) => b >= (byte)'0' && b <= (byte)'9';

    // Longest-first so WARNING wins over WARN and CRITICAL over CRIT.
    private static readonly (string Word, LogLevel Level)[] LevelWords =
    [
        ("INFORMATION", LogLevel.Info),
        ("CRITICAL",    LogLevel.Critical),
        ("VERBOSE",     LogLevel.Trace),
        ("WARNING",     LogLevel.Warning),
        ("TRACE",       LogLevel.Trace),
        ("DEBUG",       LogLevel.Debug),
        ("FATAL",       LogLevel.Critical),
        ("ERROR",       LogLevel.Error),
        ("CRIT",        LogLevel.Critical),
        ("INFO",        LogLevel.Info),
        ("WARN",        LogLevel.Warning),
        ("ERR",         LogLevel.Error),
    ];

    private static bool TryFindLevel(ReadOnlySpan<byte> s, out LogLevel level, out int end)
    {
        level = LogLevel.Unknown;
        end   = 0;

        for (int i = 0; i < s.Length; i++)
        {
            if (i > 0 && IsWordChar(s[i - 1])) continue;   // must start on a word boundary

            foreach (var (word, lvl) in LevelWords)
            {
                if (i + word.Length > s.Length) continue;
                if (!EqualsIgnoreAsciiCase(s.Slice(i, word.Length), word)) continue;
                if (i + word.Length < s.Length && IsWordChar(s[i + word.Length])) continue;   // whole word only

                level = lvl;
                end   = i + word.Length;
                return true;
            }
        }
        return false;
    }

    private static bool IsWordChar(byte b)
        => (b >= (byte)'a' && b <= (byte)'z') || (b >= (byte)'A' && b <= (byte)'Z') ||
           (b >= (byte)'0' && b <= (byte)'9') || b == (byte)'_';

    private static bool EqualsIgnoreAsciiCase(ReadOnlySpan<byte> s, string upper)
    {
        for (int k = 0; k < upper.Length; k++)
        {
            byte b = s[k];
            if (b >= (byte)'a' && b <= (byte)'z') b -= 32;
            if (b != (byte)upper[k]) return false;
        }
        return true;
    }

    // ════ Legacy string path ══════════════════════════════════════════════
    // Kept for LegacyParserAdapter, live-tail fallback and existing callers.

    private static readonly Regex[] TimestampPatterns =
    [
        new(@"(?<ts>\d{4}-\d{2}-\d{2}[T ]\d{2}:\d{2}:\d{2}(?:\.\d+)?(?:Z|[+-]\d{2}:?\d{2})?)", RegexOptions.Compiled),
        new(@"(?<ts>\d{2}/\d{2}/\d{4} \d{2}:\d{2}:\d{2})", RegexOptions.Compiled),
        new(@"(?<ts>\d{2}\.\d{2}\.\d{4} \d{2}:\d{2}:\d{2})", RegexOptions.Compiled),
        new(@"(?<ts>\d{2}:\d{2}:\d{2}(?:\.\d+)?)", RegexOptions.Compiled),
    ];

    private static readonly Regex LevelPattern = new(
        @"\b(?<level>TRACE|DEBUG|INFO|INFORMATION|WARN(?:ING)?|ERROR|ERR|CRIT(?:ICAL)?|FATAL|VERBOSE)\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public IEnumerable<LogEntry> Parse(IEnumerable<string> lines, string sourceFile)
    {
        long id = 0;
        int lineNum = 0;
        foreach (var line in lines)
        {
            lineNum++;
            if (string.IsNullOrWhiteSpace(line)) continue;
            var entry = new LogEntry { Id = id++, RawLine = line, LineNumber = lineNum, SourceFile = sourceFile, Message = line };
            foreach (var pattern in TimestampPatterns)
            {
                var m = pattern.Match(line);
                if (m.Success && DateTime.TryParse(m.Groups["ts"].Value, out var dt)) { entry.Timestamp = dt; break; }
            }
            var levelMatch = LevelPattern.Match(line);
            if (levelMatch.Success)
            {
                entry.Level = ParseLevel(levelMatch.Groups["level"].Value);
                var afterLevel = line[(levelMatch.Index + levelMatch.Length)..].TrimStart(':', ' ', '-', '|');
                if (!string.IsNullOrWhiteSpace(afterLevel)) entry.Message = afterLevel;
            }
            yield return entry;
        }
    }

    /// <summary>Compatibility wrapper around <see cref="LogLevelText.Parse"/>.</summary>
    public static LogLevel ParseLevel(string raw) => LogLevelText.Parse(raw);
}
