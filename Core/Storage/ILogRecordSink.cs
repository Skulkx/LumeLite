using LumeLite.Core.Interfaces;

namespace LumeLite.Core.Storage;

/// <summary>
/// Target a parser writes records into. Offsets carried on the record are
/// absolute to the mapped file, not relative to the block being parsed.
/// </summary>
public interface ILogRecordSink
{
    void Add(in LogRecord record);

    /// <summary>Interns a field value (component, thread, file) and returns its id.</summary>
    int Intern(ReadOnlySpan<byte> value);

    /// <summary>
    /// Stores a message that is not a contiguous sub-region of the raw bytes and
    /// returns its index. Callers must set <see cref="LogRecordFlags.MsgInOverflow"/>
    /// and encode the index with <see cref="OverflowIndex.Write"/>.
    /// </summary>
    int AddOverflowMessage(string message);
}

/// <summary>
/// Encodes a 32-bit overflow index across the record's two 16-bit message fields.
/// A single ushort would cap a file at 65535 overflow messages, which formats that
/// unescape every message (JSON Lines) would blow through immediately.
/// </summary>
public static class OverflowIndex
{
    public static void Write(ref LogRecord record, int index)
    {
        record.MsgStart  = (ushort)(index >> 16);
        record.MsgLength = (ushort)(index & 0xFFFF);
    }

    public static int Read(in LogRecord record)
        => (record.MsgStart << 16) | record.MsgLength;
}

/// <summary>
/// Opt-in fast path: parses raw bytes without allocating a string per line.
/// Implemented by CMTrace and Universal Text; every other parser reaches the
/// store through <c>LegacyParserAdapter</c>.
/// </summary>
public interface ISpanLogParser : ILogParser
{
    /// <summary>Content sniff over the first few KB of the mapped file.</summary>
    bool TryDetect(ReadOnlySpan<byte> head);

    /// <param name="block">A byte range starting and ending on record boundaries.</param>
    /// <param name="blockOffset">Absolute offset of <paramref name="block"/> within the file (may exceed 4 GiB).</param>
    /// <param name="firstLineNumber">1-based line number of the block's first line.</param>
    void ParseBlock(ReadOnlySpan<byte> block, long blockOffset, int firstLineNumber, ILogRecordSink sink);

    /// <summary>
    /// Offset of the next record start at or after <paramref name="from"/>, used by
    /// <see cref="SliceIndexer"/> to split a file for parallel parsing without cutting
    /// an entry in half. The default treats every line as a record start; formats with
    /// multi-line entries (CMTrace) must override it.
    /// </summary>
    int FindRecordBoundary(ReadOnlySpan<byte> block, int from)
    {
        if (from <= 0) return 0;
        if (from >= block.Length) return block.Length;
        int nl = block[from..].IndexOf((byte)'\n');
        return nl < 0 ? block.Length : from + nl + 1;
    }
}
