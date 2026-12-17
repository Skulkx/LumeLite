using System.Runtime.CompilerServices;
using LumeLite.Core.Storage;
using Xunit;

namespace LumeLite.Tests.Storage;

public class LogRecordTests
{
    /// <summary>
    /// The whole memory budget rests on this number: 30 million entries × 40 B ≈ 1.2 GB.
    /// If this fails, fix the field layout — do not relax the assert.
    /// </summary>
    [Fact]
    public void RecordIsExactly40Bytes()
        => Assert.Equal(40, Unsafe.SizeOf<LogRecord>());

    [Fact]
    public void RowRefRoundTrips()
    {
        long r = RowRef.Pack(7, 4_900_000);
        Assert.Equal(7,         RowRef.Slice(r));
        Assert.Equal(4_900_000, RowRef.Row(r));
    }

    [Fact]
    public void RowRefRoundTripsAtBoundaries()
    {
        long zero = RowRef.Pack(0, 0);
        Assert.Equal(0, RowRef.Slice(zero));
        Assert.Equal(0, RowRef.Row(zero));

        long max = RowRef.Pack(ushort.MaxValue, int.MaxValue);
        Assert.Equal(ushort.MaxValue, RowRef.Slice(max));
        Assert.Equal(int.MaxValue,    RowRef.Row(max));
    }

    [Fact]
    public void RowRefKeepsSliceAndRowIndependent()
    {
        // A high row value must not bleed into the slice bits
        long r = RowRef.Pack(3, int.MaxValue);
        Assert.Equal(3,            RowRef.Slice(r));
        Assert.Equal(int.MaxValue, RowRef.Row(r));
    }

    [Fact]
    public void DefaultRecordHasEmptyIdsAndNoFlags()
    {
        var rec = default(LogRecord);
        Assert.Equal(0, rec.CategoryId);       // id 0 == empty string in the interner
        Assert.Equal(0, rec.ThreadId);
        Assert.Equal(0, rec.SourceId);
        Assert.Equal(LogRecordFlags.None, (LogRecordFlags)rec.Flags);
    }

    [Fact]
    public void HasTimestampDistinguishesNoTimestampSentinel()
    {
        Assert.False(new LogRecord { TimestampUtcTicks = LogRecord.NoTimestamp }.HasTimestamp);
        Assert.True(new LogRecord { TimestampUtcTicks = 0 }.HasTimestamp);
        Assert.True(new LogRecord { TimestampUtcTicks = DateTime.UtcNow.Ticks }.HasTimestamp);
    }

    [Fact]
    public void FlagsCombineIndependently()
    {
        var f = LogRecordFlags.LongMessage | LogRecordFlags.TimelineBlockStart;
        Assert.True(f.HasFlag(LogRecordFlags.LongMessage));
        Assert.True(f.HasFlag(LogRecordFlags.TimelineBlockStart));
        Assert.False(f.HasFlag(LogRecordFlags.MsgInOverflow));
    }

    [Fact]
    public void RawPositionRoundTripsUpTo35Bits()
    {
        long max = MappedLogFile.MaxFileBytes - 1;
        var rec = new LogRecord { RawPosition = max };
        Assert.Equal(max, rec.RawPosition);
        Assert.Equal(unchecked((int)0xFFFFFFFF), rec.RawOffset);
        Assert.Equal(0xE0, rec.Flags & 0xE0);

        rec.RawPosition = 5L * 1024 * 1024 * 1024 + 1234;
        Assert.Equal(5L * 1024 * 1024 * 1024 + 1234, rec.RawPosition);
    }

    [Fact]
    public void RawPositionAndFlagsDoNotClobberEachOther()
    {
        var rec = new LogRecord { RawPosition = 10L * 1024 * 1024 * 1024 + 7 };
        rec.Flags |= (byte)LogRecordFlags.LongMessage | (byte)LogRecordFlags.MsgInOverflow;
        rec.Flags |= (byte)LogRecordFlags.TimelineBlockStart;
        rec.Flags &= unchecked((byte)~(byte)LogRecordFlags.TimelineBlockStart);

        Assert.Equal(10L * 1024 * 1024 * 1024 + 7, rec.RawPosition);
        Assert.True(((LogRecordFlags)rec.Flags).HasFlag(LogRecordFlags.LongMessage));
        Assert.True(((LogRecordFlags)rec.Flags).HasFlag(LogRecordFlags.MsgInOverflow));
        Assert.False(((LogRecordFlags)rec.Flags).HasFlag(LogRecordFlags.TimelineBlockStart));

        rec.RawPosition = 8L * 1024 * 1024 * 1024;
        Assert.True(((LogRecordFlags)rec.Flags).HasFlag(LogRecordFlags.LongMessage));
        Assert.True(((LogRecordFlags)rec.Flags).HasFlag(LogRecordFlags.MsgInOverflow));
    }
}
