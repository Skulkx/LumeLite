using LumeLite.Core.Interfaces;
using LumeLite.Core.Models;

namespace LumeLite.Core.Storage;

/// <summary>
/// Bridges a string-based <see cref="ILogParser"/> into the record store.
/// These formats gain the memory model and the fast filter/timeline pipeline,
/// just not the allocation-free parse path — their per-line strings are produced,
/// converted to records, and dropped again.
/// </summary>
public sealed class LegacyParserAdapter : ISpanLogParser
{
    private readonly ILogParser _inner;

    public LegacyParserAdapter(ILogParser inner) => _inner = inner;

    public ILogParser Inner => _inner;

    public string Name => _inner.Name;
    public string Description => _inner.Description;
    public IEnumerable<string> SupportedExtensions => _inner.SupportedExtensions;
    public bool CanParse(string[] firstLines) => _inner.CanParse(firstLines);

    /// <summary>Ohne dies naehme ein Aufruf auf dem Adapter still den Default und der
    /// innere Parser verloere seinen Referenzzeitpunkt.</summary>
    public ILogParser ForFile(string filePath) => new LegacyParserAdapter(_inner.ForFile(filePath));

    public IEnumerable<LogEntry> Parse(IEnumerable<string> lines, string sourceFile)
        => _inner.Parse(lines, sourceFile);

    public bool TryDetect(ReadOnlySpan<byte> head)
    {
        // The inner parser only speaks strings, so decode the sample and ask it.
        var text  = System.Text.Encoding.UTF8.GetString(head);
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries)
                        .Select(l => l.TrimEnd('\r'))
                        .Take(10)
                        .ToArray();
        return lines.Length > 0 && _inner.CanParse(lines);
    }

    public void ParseBlock(ReadOnlySpan<byte> block, long blockOffset, int firstLineNumber, ILogRecordSink sink)
    {
        // Materialise the block's lines, remembering where each started so records
        // can still point back into the mapped file.
        var starts  = new List<int>();
        var lengths = new List<int>();
        var lines   = new List<string>();

        int pos = 0;
        while (pos < block.Length)
        {
            int nl      = block[pos..].IndexOf((byte)'\n');
            int lineEnd = nl < 0 ? block.Length : pos + nl;
            int trimEnd = lineEnd;
            if (trimEnd > pos && block[trimEnd - 1] == (byte)'\r') trimEnd--;

            starts.Add(pos);
            lengths.Add(trimEnd - pos);
            lines.Add(System.Text.Encoding.UTF8.GetString(block[pos..trimEnd]));

            pos = lineEnd + 1;
        }

        // Inner parsers number lines from 1 within the sequence they are given,
        // which maps back onto our list index.
        foreach (var entry in _inner.Parse(lines, string.Empty))
        {
            int idx = entry.LineNumber - 1;
            if ((uint)idx >= (uint)starts.Count) idx = Math.Clamp(idx, 0, starts.Count - 1);
            if (starts.Count == 0) break;

            var rec = new LogRecord
            {
                RawPosition       = blockOffset + starts[idx],
                RawLength         = lengths[idx],
                LineNumber        = firstLineNumber + idx,
                Level             = (byte)entry.Level,
                TimestampUtcTicks = entry.Timestamp.HasValue
                                  ? ToUtcTicks(entry.Timestamp.Value)
                                  : LogRecord.NoTimestamp,
                CategoryId = InternOrEmpty(sink, entry.Category),
                ThreadId   = InternOrEmpty(sink, entry.ThreadId),
                SourceId   = InternOrEmpty(sink, entry.Source),
            };

            // Re-encoded byte offsets are only meaningful when the line was valid UTF-8;
            // invalid bytes decode through U+FFFD, whose re-encoded length differs from the
            // original slice and would produce record offsets outside the mapped buffer.
            bool byteExact = System.Text.Encoding.UTF8.GetByteCount(lines[idx]) == lengths[idx];
            SetMessage(ref rec, sink, entry, lines[idx], byteExact);
            sink.Add(in rec);
        }
    }

    /// <summary>Legacy parsers hand back local times; the store keeps UTC ticks.</summary>
    private static long ToUtcTicks(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc   => value.Ticks,
        DateTimeKind.Local => value.ToUniversalTime().Ticks,
        _                  => DateTime.SpecifyKind(value, DateTimeKind.Local).ToUniversalTime().Ticks,
    };

    private static int InternOrEmpty(ILogRecordSink sink, string? value)
        => string.IsNullOrEmpty(value)
            ? sink.Intern(ReadOnlySpan<byte>.Empty)
            : sink.Intern(System.Text.Encoding.UTF8.GetBytes(value));

    private static void SetMessage(ref LogRecord rec, ILogRecordSink sink, LogEntry entry,
                                   string rawLine, bool byteExact)
    {
        // Almost every parser's Message is a contiguous slice of its RawLine, which
        // means it needs no storage of its own. The exceptions (unescaping, joining or
        // non-UTF-8 lines) go to the overflow table.
        int charIndex = !byteExact || string.IsNullOrEmpty(entry.Message)
            ? -1
            : rawLine.IndexOf(entry.Message, StringComparison.Ordinal);

        if (charIndex >= 0)
        {
            int byteStart = System.Text.Encoding.UTF8.GetByteCount(rawLine.AsSpan(0, charIndex));
            int byteLen   = System.Text.Encoding.UTF8.GetByteCount(entry.Message);
            if (byteStart <= ushort.MaxValue && byteLen <= ushort.MaxValue)
            {
                rec.MsgStart  = (ushort)byteStart;
                rec.MsgLength = (ushort)byteLen;
                return;
            }
        }

        rec.Flags |= (byte)LogRecordFlags.MsgInOverflow;
        OverflowIndex.Write(ref rec, sink.AddOverflowMessage(entry.Message));
    }
}
