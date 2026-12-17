using System.Runtime.InteropServices;

namespace LumeLite.Core.Storage;

[Flags]
public enum LogRecordFlags : byte
{
    None = 0,

    /// <summary>Message exceeds ushort range; <see cref="LogRecord.MsgLength"/> is clamped.</summary>
    LongMessage = 1,

    /// <summary>
    /// Message is not a contiguous sub-region of the raw bytes (e.g. a parser that
    /// unescapes JSON). <see cref="LogRecord.MsgStart"/> then indexes the slice's
    /// overflow table instead of the mapped file.
    /// </summary>
    MsgInOverflow = 2,

    TimelineBlockStart = 4,

    // Bits 3-4 are reserved for future flags. Bits 5-7 carry the upper offset bits
    // for files above 4 GiB; do not assign raw values that touch them.
}

/// <summary>
/// One log entry in 40 bytes. Offsets point into the memory-mapped source file;
/// no strings are held, so the managed heap cost is independent of line length.
/// See docs/superpowers/specs/2026-07-30-large-file-log-pipeline-design.md §3.1.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct LogRecord
{
    /// <summary>Sentinel for entries whose source format carried no parseable timestamp.</summary>
    public const long NoTimestamp = long.MinValue;

    /// <summary>Upper RawOffset bits packed into the top three bits of <see cref="Flags"/>.</summary>
    private const byte OffsetHighMask = 0xE0;
    private const int  OffsetHighShift = 5;
    private const long MaxRawPosition = (1L << 35) - 1;

    public long   TimestampUtcTicks;
    /// <summary>Low 32 bits of the absolute file offset; use <see cref="RawPosition"/> for the full value.</summary>
    public int    RawOffset;
    public int    RawLength;
    public int    LineNumber;
    /// <summary>Offset of the message relative to <see cref="RawPosition"/>.</summary>
    public ushort MsgStart;
    public ushort MsgLength;
    public int    CategoryId;
    public int    ThreadId;
    public int    SourceId;
    /// <summary>Raw timezone value from the source, kept for display; see CmTraceTimestamp.</summary>
    public short  TzOffsetMinutes;
    public byte   Level;
    public byte   Flags;

    public readonly bool HasTimestamp => TimestampUtcTicks != NoTimestamp;

    /// <summary>
    /// Absolute byte offset of the raw line in the mapped file. The low 32 bits live in
    /// <see cref="RawOffset"/>; bits 32-34 live in the top three bits of <see cref="Flags"/>,
    /// giving 35-bit offsets (up to 32 GiB) while keeping the record at 40 bytes.
    /// </summary>
    public long RawPosition
    {
        readonly get => ((long)(Flags >> OffsetHighShift) << 32) | (uint)RawOffset;
        set
        {
            RawOffset = unchecked((int)(uint)value);
            Flags = (byte)((Flags & ~OffsetHighMask) |
                           ((byte)((value >> 32) & 0x7) << OffsetHighShift));
        }
    }

    public static long MaxFileSize => MaxRawPosition + 1;
}

/// <summary>
/// Packs (slice index, row) into the single long used as <c>LogEntry.Id</c>,
/// which makes "jump to entry" an array index instead of a linear scan.
/// </summary>
public static class RowRef
{
    public static long Pack(int sliceIndex, int row)
        => ((long)(ushort)sliceIndex << 32) | (uint)row;

    public static int Slice(long rowRef) => (int)((rowRef >> 32) & 0xFFFF);

    public static int Row(long rowRef) => unchecked((int)rowRef);
}
