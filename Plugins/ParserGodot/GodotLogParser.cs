using System.Text;
using LumeLite.Core.Interfaces;
using LumeLite.Core.Models;
using LumeLite.Core.Storage;

namespace LumeLite.Plugins.Parsers;

/// <summary>
/// Span parser for Godot Engine logs (4.x/3.x). It keeps Godot's two-line diagnostics together
/// with their GDScript/C# backtrace, as well as the indented blocks of <c>--gpu-profile</c> and
/// <c>--benchmark</c> output. Logs written by Godot have no timestamps; a timestamp prepended by
/// a wrapper script is accepted and converted to UTC.
/// </summary>
public class GodotLogParser : ILogParser, ISpanLogParser
{
    public string Name => "Godot Engine";
    public string Description =>
        "Godot Engine logs: errors/warnings with stack traces, FPS/GPU profile metrics and benchmarks.";
    public IEnumerable<string> SupportedExtensions => [".log", ".txt", ".out"];
    public int Priority => 560;

    // ════ Detection ═══════════════════════════════════════════════════════

    public bool CanParse(string[] firstLines)
    {
        bool weakError = false;
        bool location = false;
        foreach (string raw in firstLines)
        {
            string line = raw.TrimStart('\uFEFF');
            if (line.Length == 0) continue;

            var bytes = Encoding.UTF8.GetBytes(line);
            var content = GodotLogSyntax.Content(bytes);
            if (IsStrongMarker(content)) return true;
            if (IsWeakHeader(content)) weakError = true;
            if (HasGodotLocation(content)) location = true;
        }
        return weakError && location;
    }

    public bool TryDetect(ReadOnlySpan<byte> head)
    {
        int pos = 0, seen = 0;
        bool weakError = false, location = false;
        while (pos < head.Length && seen < 64)
        {
            int nl = head[pos..].IndexOf((byte)'\n');
            int end = nl < 0 ? head.Length : pos + nl;
            int trim = end > pos && head[end - 1] == (byte)'\r' ? end - 1 : end;
            var line = head[pos..trim];
            if (line.Length > 0)
            {
                seen++;
                var content = GodotLogSyntax.Content(line);
                if (IsStrongMarker(content)) return true;
                if (IsWeakHeader(content)) weakError = true;
                if (HasGodotLocation(content)) location = true;
            }
            if (nl < 0) break;
            pos = end + 1;
        }
        return weakError && location;
    }

    private static bool IsStrongMarker(ReadOnlySpan<byte> content)
        => content.StartsWith("Godot Engine v"u8) ||
           content.StartsWith("Project FPS:"u8) ||
           content.StartsWith("Editor FPS:"u8) ||
           content.StartsWith("GPU PROFILE ("u8) ||
           content.StartsWith("STARTUP BENCHMARK:"u8) ||
           content.StartsWith("BENCHMARK:"u8) ||
           content.StartsWith("SCRIPT ERROR:"u8) ||
           content.StartsWith("SCRIPT WARNING:"u8) ||
           content.StartsWith("SHADER ERROR:"u8) ||
           content.StartsWith("USER SCRIPT ERROR:"u8) ||
           content.StartsWith("USER SCRIPT WARNING:"u8) ||
           content.StartsWith("GDScript backtrace"u8) ||
           content.StartsWith("C# backtrace"u8) ||
           GodotLogSyntax.IsCrashHeader(content);

    private static bool IsWeakHeader(ReadOnlySpan<byte> content)
        => content.StartsWith("ERROR:"u8) ||
           content.StartsWith("WARNING:"u8) ||
           content.StartsWith("USER ERROR:"u8) ||
           content.StartsWith("USER WARNING:"u8) ||
           content.StartsWith("SHADER WARNING:"u8);

    private static bool HasGodotLocation(ReadOnlySpan<byte> content)
        => content.IndexOf("at: "u8) >= 0 &&
           (content.IndexOf("("u8) >= 0 ||
            content.IndexOf("res://"u8) >= 0 ||
            content.IndexOf("user://"u8) >= 0);

    // ════ Span path ═══════════════════════════════════════════════════════

    public int FindRecordBoundary(ReadOnlySpan<byte> block, int from)
    {
        if (from <= 0) return 0;
        if (from >= block.Length) return block.Length;

        int nl = block[from..].IndexOf((byte)'\n');
        if (nl < 0) return block.Length;
        int candidate = from + nl + 1;

        while (candidate < block.Length)
        {
            int nextNl = block[candidate..].IndexOf((byte)'\n');
            int end = nextNl < 0 ? block.Length : candidate + nextNl;
            int trim = end > candidate && block[end - 1] == (byte)'\r' ? end - 1 : end;
            var content = GodotLogSyntax.Content(block[candidate..trim]);
            if (!IsContinuationLine(content))
                return candidate;
            if (nextNl < 0) return block.Length;
            candidate = end + 1;
        }
        return block.Length;
    }

    private static bool IsContinuationLine(ReadOnlySpan<byte> content)
    {
        if (content.IsEmpty) return false;
        if (content[0] == (byte)' ' || content[0] == (byte)'\t') return true;
        if (content.StartsWith("at:"u8) ||
            content.StartsWith("GDScript backtrace"u8) ||
            content.StartsWith("C# backtrace"u8) ||
            content.StartsWith("-- END OF"u8)) return true;
        if (content[0] == (byte)'[' && content.Length > 2 &&
            GodotLogSyntax.IsDigit(content[1])) return true;
        return content[0] == (byte)'-' || content[0] == (byte)'=';
    }

    public void ParseBlock(ReadOnlySpan<byte> block, long blockOffset, int firstLineNumber,
                           ILogRecordSink sink)
    {
        int pos = 0;
        int line = firstLineNumber;

        while (pos < block.Length)
        {
            var first = ReadLine(block, pos);
            var firstContent = first.Content(block);
            if (IsBlank(firstContent))
            {
                pos = first.Next;
                line++;
                continue;
            }

            var kind = Classify(firstContent, out int prefixLength);
            if (kind == HeaderKind.Separator)
            {
                if (first.Next < block.Length)
                {
                    var second = ReadLine(block, first.Next);
                    if (!IsBlank(second.Content(block)) &&
                        GodotLogSyntax.IsCrashHeader(second.Content(block)))
                        kind = HeaderKind.Crash;
                }
            }

            int rawEnd = first.End;
            int nextPos = first.Next;
            int consumed = 1;

            if (IsBlockKind(kind))
            {
                int scanPos = first.Next;
                while (scanPos < block.Length)
                {
                    var next = ReadLine(block, scanPos);
                    var nextContent = next.Content(block);
                    if (IsBlank(nextContent) || !IsContinuation(kind, nextContent)) break;
                    rawEnd = next.End;
                    nextPos = next.Next;
                    consumed++;
                    scanPos = next.Next;
                }
            }

            EmitRecord(block, first, rawEnd, kind, prefixLength, line, blockOffset, sink);
            pos = nextPos;
            line += consumed;
        }
    }

    private enum HeaderKind
    {
        Normal,
        Banner,
        EngineError,
        EngineWarning,
        ScriptError,
        ScriptWarning,
        ShaderError,
        ShaderWarning,
        UserError,
        UserWarning,
        Crash,
        GpuProfile,
        Benchmark,
        Separator,
    }

    private static bool IsBlockKind(HeaderKind kind)
        => kind is HeaderKind.EngineError or HeaderKind.EngineWarning or
                   HeaderKind.ScriptError or HeaderKind.ScriptWarning or
                   HeaderKind.ShaderError or HeaderKind.ShaderWarning or
                   HeaderKind.UserError or HeaderKind.UserWarning or
                   HeaderKind.Crash or HeaderKind.GpuProfile or HeaderKind.Benchmark;

    private static bool IsContinuation(HeaderKind kind, ReadOnlySpan<byte> content)
    {
        if (content.IsEmpty) return false;
        if (content[0] == (byte)' ' || content[0] == (byte)'\t') return true;

        switch (kind)
        {
            case HeaderKind.EngineError:
            case HeaderKind.EngineWarning:
            case HeaderKind.ScriptError:
            case HeaderKind.ScriptWarning:
            case HeaderKind.ShaderError:
            case HeaderKind.ShaderWarning:
            case HeaderKind.UserError:
            case HeaderKind.UserWarning:
                return content.StartsWith("at:"u8) ||
                       content.StartsWith("GDScript backtrace"u8) ||
                       content.StartsWith("C# backtrace"u8) ||
                       content.StartsWith("-- END OF"u8) ||
                       IsFrameLine(content);

            case HeaderKind.Crash:
                return content.StartsWith("==="u8) ||
                       content.StartsWith("handle_crash:"u8) ||
                       content.StartsWith("CrashHandlerException:"u8) ||
                       content.StartsWith("Engine version:"u8) ||
                       content.StartsWith("Dumping the backtrace"u8) ||
                       content.StartsWith("Load address:"u8) ||
                       content.StartsWith("GDScript backtrace"u8) ||
                       content.StartsWith("C# backtrace"u8) ||
                       content.StartsWith("-- END OF"u8) ||
                       IsFrameLine(content);

            case HeaderKind.GpuProfile:
                return content[0] == (byte)'-' && content.IndexOf((byte)':') > 1;

            case HeaderKind.Benchmark:
                return content.StartsWith("["u8) ||
                       (content[0] == (byte)'-' && content.IndexOf((byte)':') > 1);

            default:
                return false;
        }
    }

    private static bool IsFrameLine(ReadOnlySpan<byte> content)
    {
        if (content.Length < 3 || content[0] != (byte)'[') return false;
        int i = 1;
        while (i < content.Length && GodotLogSyntax.IsDigit(content[i])) i++;
        return i > 1 && i < content.Length && content[i] == (byte)']';
    }

    private static HeaderKind Classify(ReadOnlySpan<byte> content, out int prefixLength)
    {
        prefixLength = 0;
        if (content.StartsWith("USER SCRIPT ERROR:"u8)) { prefixLength = 18; return HeaderKind.ScriptError; }
        if (content.StartsWith("USER SCRIPT WARNING:"u8)) { prefixLength = 20; return HeaderKind.ScriptWarning; }
        if (content.StartsWith("SCRIPT ERROR:"u8)) { prefixLength = 13; return HeaderKind.ScriptError; }
        if (content.StartsWith("SCRIPT WARNING:"u8)) { prefixLength = 15; return HeaderKind.ScriptWarning; }
        if (content.StartsWith("SHADER ERROR:"u8)) { prefixLength = 13; return HeaderKind.ShaderError; }
        if (content.StartsWith("SHADER WARNING:"u8)) { prefixLength = 15; return HeaderKind.ShaderWarning; }
        if (content.StartsWith("USER ERROR:"u8)) { prefixLength = 11; return HeaderKind.UserError; }
        if (content.StartsWith("USER WARNING:"u8)) { prefixLength = 13; return HeaderKind.UserWarning; }
        if (content.StartsWith("ERROR:"u8)) { prefixLength = 6; return HeaderKind.EngineError; }
        if (content.StartsWith("WARNING:"u8)) { prefixLength = 8; return HeaderKind.EngineWarning; }
        if (content.StartsWith("FATAL:"u8)) { prefixLength = 6; return HeaderKind.EngineError; }
        if (content.StartsWith("Godot Engine v"u8)) return HeaderKind.Banner;
        if (content.StartsWith("GPU PROFILE ("u8)) return HeaderKind.GpuProfile;
        if (content.StartsWith("STARTUP BENCHMARK:"u8) ||
            content.StartsWith("BENCHMARK:"u8)) return HeaderKind.Benchmark;
        if (GodotLogSyntax.IsCrashHeader(content)) return HeaderKind.Crash;
        if (IsSeparator(content)) return HeaderKind.Separator;
        return HeaderKind.Normal;
    }

    private static bool IsSeparator(ReadOnlySpan<byte> content)
    {
        if (content.Length < 8) return false;
        for (int i = 0; i < content.Length; i++)
            if (content[i] != (byte)'=') return false;
        return true;
    }

    private readonly struct LineSlice
    {
        public readonly int Start;
        public readonly int End;
        public readonly int Next;
        public readonly int ContentStart;
        public readonly long Ticks;

        public LineSlice(int start, int end, int next, int contentStart, long ticks)
        {
            Start = start; End = end; Next = next; ContentStart = contentStart; Ticks = ticks;
        }

        public ReadOnlySpan<byte> Content(ReadOnlySpan<byte> block) => block[ContentStart..End];
    }

    private static LineSlice ReadLine(ReadOnlySpan<byte> block, int pos)
    {
        int nl = block[pos..].IndexOf((byte)'\n');
        int end = nl < 0 ? block.Length : pos + nl;
        int next = nl < 0 ? block.Length : end + 1;
        if (end > pos && block[end - 1] == (byte)'\r') end--;

        var raw = block[pos..end];
        int contentStart = pos;
        long ticks = LogRecord.NoTimestamp;
        if (GodotLogSyntax.TryParseLeadingTimestamp(raw, out int rel, out long parsed))
        {
            contentStart = pos + rel;
            ticks = parsed;
        }
        return new LineSlice(pos, end, next, contentStart, ticks);
    }

    private static bool IsBlank(ReadOnlySpan<byte> content)
    {
        foreach (byte b in content)
            if (b != (byte)' ' && b != (byte)'\t') return false;
        return true;
    }

    private static void EmitRecord(ReadOnlySpan<byte> block, in LineSlice first, int rawEnd,
                                   HeaderKind kind, int prefixLength, int lineNumber,
                                   long blockOffset, ILogRecordSink sink)
    {
        int start = first.Start;
        int rawLength = rawEnd - start;
        var raw = block[start..rawEnd];

        var rec = new LogRecord
        {
            RawPosition       = blockOffset + start,
            RawLength         = rawLength,
            LineNumber        = lineNumber,
            TimestampUtcTicks = first.Ticks,
            Level             = (byte)LevelOf(kind),
        };

        int msgAbs;
        int msgLen;
        if (kind == HeaderKind.Crash)
        {
            if (!TryFindCrashMessage(raw, out int relStart, out int relLen))
            {
                relStart = first.ContentStart - start;
                relLen = first.End - first.ContentStart;
            }
            msgAbs = start + relStart;
            msgLen = relLen;
        }
        else if (HasMessagePrefix(kind))
        {
            msgAbs = first.ContentStart + prefixLength;
            if (msgAbs < first.End && block[msgAbs] == (byte)' ') msgAbs++;
            msgAbs = Math.Min(msgAbs, first.End);
            msgLen = first.End - msgAbs;
        }
        else
        {
            msgAbs = first.ContentStart;
            msgLen = first.End - msgAbs;
        }

        SetMessage(ref rec, msgAbs - start, msgLen);

        if (CategoryOf(kind) is { Length: > 0 } category)
            rec.CategoryId = sink.Intern(category);

        if (kind is HeaderKind.EngineError or HeaderKind.EngineWarning or
                    HeaderKind.ScriptError or HeaderKind.ScriptWarning or
                    HeaderKind.ShaderError or HeaderKind.ShaderWarning or
                    HeaderKind.UserError or HeaderKind.UserWarning)
        {
            if (TryExtractSource(raw, out var source))
                rec.SourceId = sink.Intern(source);
        }

        sink.Add(in rec);
    }

    private static bool HasMessagePrefix(HeaderKind kind)
        => kind is HeaderKind.EngineError or HeaderKind.EngineWarning or
                   HeaderKind.ScriptError or HeaderKind.ScriptWarning or
                   HeaderKind.ShaderError or HeaderKind.ShaderWarning or
                   HeaderKind.UserError or HeaderKind.UserWarning;

    private static LogLevel LevelOf(HeaderKind kind) => kind switch
    {
        HeaderKind.EngineError or HeaderKind.ScriptError or HeaderKind.ShaderError or HeaderKind.UserError
            => LogLevel.Error,
        HeaderKind.EngineWarning or HeaderKind.ScriptWarning or HeaderKind.ShaderWarning or HeaderKind.UserWarning
            => LogLevel.Warning,
        HeaderKind.Crash => LogLevel.Critical,
        _ => LogLevel.Info,
    };

    private static ReadOnlySpan<byte> CategoryOf(HeaderKind kind) => kind switch
    {
        HeaderKind.EngineError or HeaderKind.EngineWarning or HeaderKind.Banner => "Engine"u8,
        HeaderKind.ScriptError or HeaderKind.ScriptWarning => "Script"u8,
        HeaderKind.ShaderError or HeaderKind.ShaderWarning => "Shader"u8,
        HeaderKind.UserError or HeaderKind.UserWarning => "User"u8,
        HeaderKind.Crash => "Crash"u8,
        HeaderKind.GpuProfile => "GPU"u8,
        HeaderKind.Benchmark => "Benchmark"u8,
        _ => ReadOnlySpan<byte>.Empty,
    };

    private static bool TryFindCrashMessage(ReadOnlySpan<byte> raw, out int start, out int length)
    {
        start = 0;
        length = 0;
        var prefix = raw.IndexOf("handle_crash:"u8) >= 0
            ? "handle_crash:"u8 : "CrashHandlerException:"u8;
        int at = raw.IndexOf(prefix);
        if (at < 0) return false;

        int lineEnd = raw[at..].IndexOf((byte)'\n');
        lineEnd = lineEnd < 0 ? raw.Length : at + lineEnd;
        if (lineEnd > 0 && raw[lineEnd - 1] == (byte)'\r') lineEnd--;

        int i = at + prefix.Length;
        while (i < lineEnd && (raw[i] == (byte)' ' || raw[i] == (byte)'\t')) i++;
        if (i >= lineEnd)
        {
            start = at;
            length = lineEnd - at;
            return true;
        }
        start = i;
        length = lineEnd - i;
        return true;
    }

    private static bool TryExtractSource(ReadOnlySpan<byte> raw, out ReadOnlySpan<byte> source)
    {
        source = default;
        int at = raw.IndexOf("at: "u8);
        if (at >= 0)
        {
            int open = raw[at..].IndexOf((byte)'(');
            if (open >= 0)
            {
                int openAbs = at + open;
                int close = raw[(openAbs + 1)..].IndexOf((byte)')');
                if (close >= 0)
                {
                    var inside = raw.Slice(openAbs + 1, close);
                    TrimWhitespace(ref inside);
                    if (inside.Length > 0)
                    {
                        int colon = inside.LastIndexOf((byte)':');
                        if (colon > 0 && colon + 1 < inside.Length)
                        {
                            bool allDigits = true;
                            for (int i = colon + 1; i < inside.Length; i++)
                                if (!GodotLogSyntax.IsDigit(inside[i])) { allDigits = false; break; }
                            if (allDigits) inside = inside[..colon];
                        }
                        source = inside;
                        return true;
                    }
                }
            }
        }

        if (TryExtractResourcePath(raw, "res://"u8, out source)) return true;
        if (TryExtractResourcePath(raw, "user://"u8, out source)) return true;
        return false;
    }

    private static bool TryExtractResourcePath(ReadOnlySpan<byte> raw, ReadOnlySpan<byte> marker,
                                               out ReadOnlySpan<byte> source)
    {
        source = default;
        int idx = raw.IndexOf(marker);
        if (idx < 0) return false;
        int end = idx;
        while (end < raw.Length)
        {
            byte b = raw[end];
            if (b == (byte)' ' || b == (byte)'\t' || b == (byte)'\r' || b == (byte)'\n' ||
                b == (byte)')' || b == (byte)']' || b == (byte)',' || b == (byte)'\'' ||
                b == (byte)'"') break;
            end++;
        }
        if (end <= idx) return false;
        source = raw[idx..end];
        return true;
    }

    private static void TrimWhitespace(ref ReadOnlySpan<byte> s)
    {
        int a = 0, b = s.Length;
        while (a < b && (s[a] == (byte)' ' || s[a] == (byte)'\t')) a++;
        while (b > a && (s[b - 1] == (byte)' ' || s[b - 1] == (byte)'\t')) b--;
        s = s[a..b];
    }

    private static void SetMessage(ref LogRecord rec, int startRel, int length)
    {
        if (startRel < 0) { startRel = 0; length = 0; }
        if (startRel > ushort.MaxValue) { rec.MsgStart = 0; rec.MsgLength = 0; return; }
        rec.MsgStart = (ushort)startRel;
        if (length > ushort.MaxValue)
        {
            rec.MsgLength = ushort.MaxValue;
            rec.Flags    |= (byte)LogRecordFlags.LongMessage;
        }
        else rec.MsgLength = (ushort)length;
    }

    // ════ Legacy string path ══════════════════════════════════════════════

    public IEnumerable<LogEntry> Parse(IEnumerable<string> lines, string sourceFile)
    {
        string text = string.Join("\n", lines);
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        var sink = new ListSink(bytes);
        ParseBlock(bytes, 0, 1, sink);
        return sink.Materialize(sourceFile);
    }

    private sealed class ListSink : ILogRecordSink
    {
        private readonly byte[] _bytes;
        private readonly ByteStringInterner _strings = new(Encoding.UTF8);
        private readonly List<string> _overflow = new();
        public readonly List<LogRecord> Records = new();

        public ListSink(byte[] bytes) => _bytes = bytes;

        public void Add(in LogRecord record) => Records.Add(record);
        public int Intern(ReadOnlySpan<byte> value) => _strings.Intern(value);
        public int AddOverflowMessage(string message) { _overflow.Add(message); return _overflow.Count - 1; }

        public List<LogEntry> Materialize(string sourceFile)
        {
            var entries = new List<LogEntry>(Records.Count);
            for (int i = 0; i < Records.Count; i++)
            {
                var rec = Records[i];
                int rawAt = (int)rec.RawPosition;
                string rawLine = Encoding.UTF8.GetString(_bytes, rawAt, rec.RawLength);
                string message;
                if (((LogRecordFlags)rec.Flags & LogRecordFlags.MsgInOverflow) != 0)
                    message = _overflow[OverflowIndex.Read(in rec)];
                else
                    message = Encoding.UTF8.GetString(_bytes, rawAt + rec.MsgStart, rec.MsgLength);

                entries.Add(new LogEntry
                {
                    Id         = i,
                    LineNumber = rec.LineNumber,
                    SourceFile = sourceFile,
                    RawLine    = rawLine,
                    Message    = message,
                    Timestamp  = rec.HasTimestamp
                        ? new DateTime(rec.TimestampUtcTicks, DateTimeKind.Utc).ToLocalTime()
                        : null,
                    Level      = (LogLevel)rec.Level,
                    Category   = _strings.GetString(rec.CategoryId),
                    ThreadId   = _strings.GetString(rec.ThreadId),
                    Source     = _strings.GetString(rec.SourceId),
                });
            }
            return entries;
        }
    }
}
