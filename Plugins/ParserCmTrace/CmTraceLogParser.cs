using System.Text.RegularExpressions;
using LumeLite.Core.Interfaces;
using LumeLite.Core.Models;
using LumeLite.Core.Storage;

namespace LumeLite.Plugins.Parsers;

internal static class CmTraceSyntax
{
    public static ReadOnlySpan<byte> Open   => "<![LOG["u8;
    public static ReadOnlySpan<byte> Close  => "]LOG]!>"u8;
    public static ReadOnlySpan<byte> Dollar => "$$<"u8;

    public static ReadOnlySpan<byte> TimeKey      => "time=\""u8;
    public static ReadOnlySpan<byte> DateKey      => "date=\""u8;
    public static ReadOnlySpan<byte> ComponentKey => "component=\""u8;
    public static ReadOnlySpan<byte> TypeKey      => "type=\""u8;
    public static ReadOnlySpan<byte> ThreadKey    => "thread=\""u8;
    public static ReadOnlySpan<byte> FileKey      => "file=\""u8;
}

public class CmTraceLogParser : ILogParser, ISpanLogParser
{
    public string Name => "CMTrace";
    public string Description => "Microsoft ConfigMgr / SCCM CMTrace log format";
    public IEnumerable<string> SupportedExtensions => new[] { ".log", ".lo_" };
    public int Priority => 500;

    public bool CanParse(string[] firstLines) => firstLines.Any(l => l.Contains("<![LOG[") || l.Contains("$$<"));

    public bool TryDetect(ReadOnlySpan<byte> head)
        => head.IndexOf(CmTraceSyntax.Open) >= 0 || head.IndexOf(CmTraceSyntax.Dollar) >= 0;

    /// <summary>
    /// A CMTrace entry can span several physical lines, so the next newline is not
    /// necessarily a safe split point. Scan forward from the candidate: if a closing
    /// tag turns up before an opening one, the candidate sits inside an entry and the
    /// boundary moves past that entry's end.
    /// </summary>
    public int FindRecordBoundary(ReadOnlySpan<byte> block, int from)
    {
        if (from <= 0) return 0;
        if (from >= block.Length) return block.Length;

        int nl = block[from..].IndexOf((byte)'\n');
        if (nl < 0) return block.Length;
        int candidate = from + nl + 1;
        if (candidate >= block.Length) return block.Length;

        var rest      = block[candidate..];
        int nextOpen  = rest.IndexOf(CmTraceSyntax.Open);
        int nextClose = rest.IndexOf(CmTraceSyntax.Close);

        // Inside an entry when its closing tag comes first.
        if (nextClose >= 0 && (nextOpen < 0 || nextClose < nextOpen))
        {
            int afterClose = candidate + nextClose + CmTraceSyntax.Close.Length;
            if (afterClose >= block.Length) return block.Length;
            int gt = block[afterClose..].IndexOf((byte)'>');
            if (gt < 0) return block.Length;
            int end = afterClose + gt + 1;
            if (end < block.Length && block[end] == (byte)'\r') end++;
            if (end < block.Length && block[end] == (byte)'\n') end++;
            return end;
        }

        return candidate;
    }

    // ════ Span path ═══════════════════════════════════════════════════════
    // No regex: the old CmTracePattern combined a lazy .*? with Singleline,
    // which backtracks quadratically on long non-matching lines.

    public void ParseBlock(ReadOnlySpan<byte> block, long blockOffset, int firstLineNumber, ILogRecordSink sink)
    {
        int pos  = 0;
        int line = firstLineNumber;

        while (pos < block.Length)
        {
            int nl      = block[pos..].IndexOf((byte)'\n');
            int lineEnd = nl < 0 ? block.Length : pos + nl;
            int trimEnd = TrimCr(block, pos, lineEnd);

            if (trimEnd == pos) { pos = lineEnd + 1; line++; continue; }   // blank line

            var current  = block[pos..trimEnd];
            int openIdx  = current.IndexOf(CmTraceSyntax.Open);

            if (openIdx >= 0)
            {
                // The entry may span several physical lines, so search the rest of
                // the block for the closing tag rather than just this line.
                int absStart = pos + openIdx;
                int closeRel = block[absStart..].IndexOf(CmTraceSyntax.Close);

                if (closeRel < 0)
                {
                    // Unterminated (truncated or rotating file): emit the remainder
                    // rather than silently dropping it.
                    EmitRaw(block, absStart, block.Length - absStart, blockOffset, line, sink);
                    return;
                }

                int msgStart = absStart + CmTraceSyntax.Open.Length;
                int msgLen   = closeRel - CmTraceSyntax.Open.Length;

                int attrStart = absStart + closeRel + CmTraceSyntax.Close.Length;
                int gt        = block[attrStart..].IndexOf((byte)'>');
                int recEnd    = gt < 0 ? block.Length : attrStart + gt + 1;

                EmitCmTrace(block, absStart, recEnd - absStart,
                            msgStart - absStart, msgLen,
                            block[attrStart..recEnd], blockOffset, line, sink);

                line += CountNewlines(block[absStart..recEnd]);
                pos   = recEnd;
                if (pos < block.Length && block[pos] == (byte)'\r') pos++;
                if (pos < block.Length && block[pos] == (byte)'\n') { pos++; line++; }
                continue;
            }

            int dollarIdx = current.IndexOf(CmTraceSyntax.Dollar);
            if (dollarIdx >= 0) EmitDollar(block, pos, trimEnd - pos, dollarIdx, blockOffset, line, sink);
            else                EmitRaw(block, pos, trimEnd - pos, blockOffset, line, sink);

            pos = lineEnd + 1;
            line++;
        }
    }

    private static void EmitCmTrace(ReadOnlySpan<byte> block, int start, int length,
                                    int msgStartRel, int msgLen, ReadOnlySpan<byte> attrs,
                                    long blockOffset, int line, ILogRecordSink sink)
    {
        var rec = new LogRecord
        {
            RawPosition       = blockOffset + start,
            RawLength         = length,
            LineNumber        = line,
            TimestampUtcTicks = LogRecord.NoTimestamp,
            Level             = (byte)LogLevel.Info,
        };

        SetMessage(ref rec, msgStartRel, msgLen);

        var time = ReadAttribute(attrs, CmTraceSyntax.TimeKey);
        var date = ReadAttribute(attrs, CmTraceSyntax.DateKey);
        if (CmTraceTimestamp.TryParse(date, time, out long ticks, out short bias))
        {
            rec.TimestampUtcTicks = ticks;
            rec.TzOffsetMinutes   = bias;
        }

        var type = ReadAttribute(attrs, CmTraceSyntax.TypeKey);
        rec.Level = (byte)(type.Length == 1
            ? type[0] switch { (byte)'2' => LogLevel.Warning, (byte)'3' => LogLevel.Error, _ => LogLevel.Info }
            : LogLevel.Info);

        rec.CategoryId = sink.Intern(ReadAttribute(attrs, CmTraceSyntax.ComponentKey));
        rec.ThreadId   = sink.Intern(ReadAttribute(attrs, CmTraceSyntax.ThreadKey));
        rec.SourceId   = sink.Intern(ReadAttribute(attrs, CmTraceSyntax.FileKey));

        sink.Add(in rec);
    }

    /// <summary>Legacy layout: <c>message $$&lt;component&gt;&lt;date time&gt;&lt;thread=N&gt;</c>.</summary>
    private static void EmitDollar(ReadOnlySpan<byte> block, int start, int length, int dollarRel,
                                   long blockOffset, int line, ILogRecordSink sink)
    {
        var whole = block.Slice(start, length);

        var rec = new LogRecord
        {
            RawPosition       = blockOffset + start,
            RawLength         = length,
            LineNumber        = line,
            TimestampUtcTicks = LogRecord.NoTimestamp,
            Level             = (byte)LogLevel.Info,
        };

        int msgLen = TrimTrailingSpace(whole, dollarRel);
        SetMessage(ref rec, 0, msgLen);

        // Three angle-bracket groups follow "$$<"
        int cursor = dollarRel + CmTraceSyntax.Dollar.Length;
        var component = ReadUntil(whole, ref cursor, (byte)'>');
        rec.CategoryId = sink.Intern(component);

        if (cursor < whole.Length && whole[cursor] == (byte)'<')
        {
            cursor++;
            var stamp = ReadUntil(whole, ref cursor, (byte)'>');
            int sp = stamp.IndexOf((byte)' ');
            if (sp > 0 && CmTraceTimestamp.TryParse(stamp[..sp], stamp[(sp + 1)..],
                                                    out long ticks, out short bias))
            {
                rec.TimestampUtcTicks = ticks;
                rec.TzOffsetMinutes   = bias;
            }
        }

        if (cursor < whole.Length && whole[cursor] == (byte)'<')
        {
            cursor++;
            var thread = ReadUntil(whole, ref cursor, (byte)'>');
            int eq = thread.IndexOf((byte)'=');
            rec.ThreadId = sink.Intern(eq >= 0 ? thread[(eq + 1)..] : thread);
        }

        sink.Add(in rec);
    }

    /// <summary>Anything the format does not recognise is kept verbatim, never dropped.</summary>
    private static void EmitRaw(ReadOnlySpan<byte> block, int start, int length,
                                long blockOffset, int line, ILogRecordSink sink)
    {
        var rec = new LogRecord
        {
            RawPosition       = blockOffset + start,
            RawLength         = length,
            LineNumber        = line,
            TimestampUtcTicks = LogRecord.NoTimestamp,
            Level             = (byte)LogLevel.Unknown,
        };
        SetMessage(ref rec, 0, length);
        sink.Add(in rec);
    }

    private static void SetMessage(ref LogRecord rec, int startRel, int length)
    {
        if (startRel > ushort.MaxValue) { rec.MsgStart = 0; rec.MsgLength = 0; return; }
        rec.MsgStart = (ushort)startRel;
        if (length > ushort.MaxValue)
        {
            rec.MsgLength = ushort.MaxValue;
            rec.Flags    |= (byte)LogRecordFlags.LongMessage;
        }
        else rec.MsgLength = (ushort)length;
    }

    private static ReadOnlySpan<byte> ReadAttribute(ReadOnlySpan<byte> attrs, ReadOnlySpan<byte> key)
    {
        int i = attrs.IndexOf(key);
        if (i < 0) return ReadOnlySpan<byte>.Empty;
        var rest = attrs[(i + key.Length)..];
        int end  = rest.IndexOf((byte)'"');
        return end < 0 ? ReadOnlySpan<byte>.Empty : rest[..end];
    }

    private static ReadOnlySpan<byte> ReadUntil(ReadOnlySpan<byte> s, ref int cursor, byte terminator)
    {
        if (cursor >= s.Length) return ReadOnlySpan<byte>.Empty;
        var rest = s[cursor..];
        int end  = rest.IndexOf(terminator);
        if (end < 0) { cursor = s.Length; return rest; }
        cursor += end + 1;
        return rest[..end];
    }

    private static int TrimCr(ReadOnlySpan<byte> block, int start, int end)
        => end > start && block[end - 1] == (byte)'\r' ? end - 1 : end;

    private static int TrimTrailingSpace(ReadOnlySpan<byte> s, int end)
    {
        while (end > 0 && (s[end - 1] == (byte)' ' || s[end - 1] == (byte)'\t')) end--;
        return end;
    }

    private static int CountNewlines(ReadOnlySpan<byte> s)
    {
        int n = 0;
        for (int i = 0; i < s.Length; i++) if (s[i] == (byte)'\n') n++;
        return n;
    }

    // ════ Legacy string path ══════════════════════════════════════════════
    // Kept for LegacyParserAdapter, live-tail fallback and existing callers.

    private static readonly Regex CmTracePattern = new(
        @"<!\[LOG\[(?<msg>.*?)\]LOG\]!><time=""(?<time>[^""]+)""\s+date=""(?<date>[^""]+)""\s+component=""(?<comp>[^""]*)""\s+context=""(?<ctx>[^""]*)""\s+type=""(?<type>\d+)""\s+thread=""(?<thread>[^""]*)""\s+file=""(?<file>[^""]*)"">",
        RegexOptions.Compiled | RegexOptions.Singleline);

    private static readonly Regex SimplePattern = new(
        @"^(?<msg>.+?)\s+\$\$<(?<comp>[^>]+)><(?<date>[^>]+)><thread=(?<thread>\d+)>",
        RegexOptions.Compiled);

    public IEnumerable<LogEntry> Parse(IEnumerable<string> lines, string sourceFile)
    {
        long id = 0;
        int lineNum = 0;
        var buffer = new System.Text.StringBuilder();
        string? bufferFirstLine = null;
        int bufferLineNum = 0;

        foreach (var line in lines)
        {
            lineNum++;
            if (bufferFirstLine != null)
            {
                buffer.Append(' ').Append(line.Trim());
                if (line.Contains(">") && buffer.ToString().Contains("]LOG]!>"))
                {
                    var entry = ParseCmTraceLine(buffer.ToString(), bufferLineNum, sourceFile, ref id);
                    if (entry != null) yield return entry;
                    buffer.Clear();
                    bufferFirstLine = null;
                }
                continue;
            }
            if (line.Contains("<![LOG["))
            {
                if (line.Contains("]LOG]!>")) { var entry = ParseCmTraceLine(line, lineNum, sourceFile, ref id); if (entry != null) yield return entry; }
                else { buffer.Clear(); buffer.Append(line); bufferFirstLine = line; bufferLineNum = lineNum; }
            }
            else if (line.Contains("$$<")) { var entry = ParseSimpleLine(line, lineNum, sourceFile, ref id); if (entry != null) yield return entry; }
            else if (!string.IsNullOrWhiteSpace(line))
                yield return new LogEntry { Id = id++, RawLine = line, LineNumber = lineNum, SourceFile = sourceFile, Message = line, Level = LogLevel.Unknown };
        }

        // Flush an unterminated block instead of losing it at end of input.
        if (bufferFirstLine != null)
        {
            var text = buffer.ToString();
            yield return new LogEntry
            {
                Id = id++, RawLine = text, LineNumber = bufferLineNum, SourceFile = sourceFile,
                Message = text, Level = LogLevel.Unknown
            };
        }
    }

    private LogEntry? ParseCmTraceLine(string line, int lineNum, string sourceFile, ref long id)
    {
        var m = CmTracePattern.Match(line);
        if (!m.Success)
        {
            // Keep the line rather than dropping it (all parsers but JsonLinesParser do).
            return new LogEntry
            {
                Id = id++, RawLine = line, LineNumber = lineNum, SourceFile = sourceFile,
                Message = line, Level = LogLevel.Unknown
            };
        }

        DateTime? ts = null;
        if (CmTraceTimestamp.TryParse(
                System.Text.Encoding.UTF8.GetBytes(m.Groups["date"].Value),
                System.Text.Encoding.UTF8.GetBytes(m.Groups["time"].Value),
                out long ticks, out _))
            ts = new DateTime(ticks, DateTimeKind.Utc).ToLocalTime();

        var typeNum = int.TryParse(m.Groups["type"].Value, out var t) ? t : 1;
        var level = typeNum switch { 2 => LogLevel.Warning, 3 => LogLevel.Error, _ => LogLevel.Info };
        return new LogEntry { Id = id++, RawLine = line, LineNumber = lineNum, SourceFile = sourceFile, Timestamp = ts, Level = level, Message = m.Groups["msg"].Value.Trim(), Category = m.Groups["comp"].Value, ThreadId = m.Groups["thread"].Value, Source = m.Groups["file"].Value };
    }

    private LogEntry? ParseSimpleLine(string line, int lineNum, string sourceFile, ref long id)
    {
        var m = SimplePattern.Match(line);
        if (!m.Success)
        {
            return new LogEntry
            {
                Id = id++, RawLine = line, LineNumber = lineNum, SourceFile = sourceFile,
                Message = line, Level = LogLevel.Unknown
            };
        }

        DateTime? ts = null;
        var stamp = m.Groups["date"].Value;
        int sp = stamp.IndexOf(' ');
        if (sp > 0 && CmTraceTimestamp.TryParse(
                System.Text.Encoding.UTF8.GetBytes(stamp[..sp]),
                System.Text.Encoding.UTF8.GetBytes(stamp[(sp + 1)..]),
                out long ticks, out _))
            ts = new DateTime(ticks, DateTimeKind.Utc).ToLocalTime();

        return new LogEntry { Id = id++, RawLine = line, LineNumber = lineNum, SourceFile = sourceFile, Timestamp = ts, Message = m.Groups["msg"].Value.Trim(), Category = m.Groups["comp"].Value, ThreadId = m.Groups["thread"].Value, Level = LogLevel.Info };
    }
}
