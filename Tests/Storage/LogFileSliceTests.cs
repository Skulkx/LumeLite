using System.Text;
using LumeLite.Core.Models;
using LumeLite.Core.Storage;
using Xunit;

namespace LumeLite.Tests.Storage;

public class LogFileSliceTests : IDisposable
{
    private readonly List<string>      _temp = new();
    private readonly List<IDisposable> _open = new();

    private LogFileSlice MakeSlice(string content, int sliceIndex = 0)
    {
        var p = Path.Combine(Path.GetTempPath(), $"mlv2-{Guid.NewGuid():N}.log");
        File.WriteAllText(p, content, new UTF8Encoding(false));
        _temp.Add(p);
        var mapped = MappedLogFile.Open(p);
        var slice  = new LogFileSlice(sliceIndex, p, mapped, "Test");
        _open.Add(slice);
        return slice;
    }

    public void Dispose()
    {
        foreach (var d in _open) d.Dispose();
        foreach (var p in _temp) { try { File.Delete(p); } catch { /* best effort */ } }
    }

    private static byte[] B(string s) => Encoding.UTF8.GetBytes(s);

    [Fact]
    public void MaterializeRoundTripsRawAndMessage()
    {
        var slice = MakeSlice("ERROR something broke\n");
        slice.Add(new LogRecord
        {
            TimestampUtcTicks = new DateTime(2026, 7, 30, 12, 0, 0, DateTimeKind.Utc).Ticks,
            RawOffset  = 0, RawLength = 21,
            MsgStart   = 6, MsgLength = 15,     // "something broke"
            LineNumber = 1,
            Level      = (byte)LogLevel.Error,
            CategoryId = slice.Intern(B("CcmExec")),
            ThreadId   = slice.Intern(B("4512")),
            SourceId   = slice.Intern(B("execreqmgr.cpp:1234")),
        });

        var e = slice.Materialize(0);
        Assert.Equal("ERROR something broke", e.RawLine);
        Assert.Equal("something broke",       e.Message);
        Assert.Equal("CcmExec",               e.Category);
        Assert.Equal("4512",                  e.ThreadId);
        Assert.Equal("execreqmgr.cpp:1234",   e.Source);
        Assert.Equal(LogLevel.Error,          e.Level);
        Assert.Equal(1,                       e.LineNumber);
        Assert.Equal(RowRef.Pack(0, 0),       e.Id);
    }

    [Fact]
    public void MaterializeUsesSliceIndexInId()
    {
        var slice = MakeSlice("x\n", sliceIndex: 5);
        slice.Add(new LogRecord { RawOffset = 0, RawLength = 1 });
        Assert.Equal(RowRef.Pack(5, 0), slice.Materialize(0).Id);
    }

    [Fact]
    public void CountsRecordsPerLevel()
    {
        var slice = MakeSlice("x\n");
        slice.Add(new LogRecord { Level = (byte)LogLevel.Error });
        slice.Add(new LogRecord { Level = (byte)LogLevel.Error });
        slice.Add(new LogRecord { Level = (byte)LogLevel.Warning });
        slice.Add(new LogRecord { Level = (byte)LogLevel.Info });

        Assert.Equal(2, slice.LevelCounts[(int)LogLevel.Error]);
        Assert.Equal(1, slice.LevelCounts[(int)LogLevel.Warning]);
        Assert.Equal(1, slice.LevelCounts[(int)LogLevel.Info]);
        Assert.Equal(0, slice.LevelCounts[(int)LogLevel.Critical]);
    }

    [Fact]
    public void MaterializeConvertsUtcTicksToLocalTime()
    {
        var slice = MakeSlice("x\n");
        var utc = new DateTime(2026, 7, 30, 12, 0, 0, DateTimeKind.Utc);
        slice.Add(new LogRecord { TimestampUtcTicks = utc.Ticks, RawOffset = 0, RawLength = 1 });
        Assert.Equal(utc.ToLocalTime(), slice.Materialize(0).Timestamp);
    }

    [Fact]
    public void MaterializeYieldsNullTimestampWhenAbsent()
    {
        var slice = MakeSlice("x\n");
        slice.Add(new LogRecord { TimestampUtcTicks = LogRecord.NoTimestamp, RawOffset = 0, RawLength = 1 });
        Assert.Null(slice.Materialize(0).Timestamp);
    }

    [Fact]
    public void MaterializeSetsSourceFileToTheSlicePath()
    {
        var slice = MakeSlice("x\n");
        slice.Add(new LogRecord { RawOffset = 0, RawLength = 1 });
        Assert.Equal(slice.FilePath, slice.Materialize(0).SourceFile);
    }

    [Fact]
    public void OverflowMessageIsUsedWhenFlagged()
    {
        var slice = MakeSlice("raw bytes here\n");
        var rec = new LogRecord { RawOffset = 0, RawLength = 14, Flags = (byte)LogRecordFlags.MsgInOverflow };
        OverflowIndex.Write(ref rec, slice.AddOverflowMessage("decoded \"json\" message"));
        slice.Add(rec);

        Assert.Equal("decoded \"json\" message", slice.Materialize(0).Message);
        Assert.Equal("raw bytes here",          slice.Materialize(0).RawLine);
    }

    [Fact]
    public void OverflowIndexSurvivesBeyondUshortRange()
    {
        var slice = MakeSlice("x\n");
        // A ushort-only index would wrap here; the 32-bit split must not.
        int idx = 0;
        for (int i = 0; i <= 70_000; i++) idx = slice.AddOverflowMessage($"m{i}");
        Assert.Equal(70_000, idx);

        var rec = new LogRecord { RawOffset = 0, RawLength = 1, Flags = (byte)LogRecordFlags.MsgInOverflow };
        OverflowIndex.Write(ref rec, idx);
        slice.Add(rec);
        Assert.Equal("m70000", slice.Materialize(0).Message);
    }

    [Fact]
    public void TracksErrorWarningCountsAndTimeBounds()
    {
        var slice = MakeSlice("aaa\n");
        var t1 = new DateTime(2026, 7, 30,  8, 0, 0, DateTimeKind.Utc).Ticks;
        var t2 = new DateTime(2026, 7, 30, 18, 0, 0, DateTimeKind.Utc).Ticks;
        slice.Add(new LogRecord { TimestampUtcTicks = t2, Level = (byte)LogLevel.Error });
        slice.Add(new LogRecord { TimestampUtcTicks = t1, Level = (byte)LogLevel.Warning });
        slice.Add(new LogRecord { TimestampUtcTicks = LogRecord.NoTimestamp, Level = (byte)LogLevel.Unknown });

        Assert.Equal(3,  slice.Count);
        Assert.Equal(1,  slice.ErrorCount);
        Assert.Equal(1,  slice.WarningCount);
        Assert.Equal(t1, slice.MinTimestampUtcTicks);
        Assert.Equal(t2, slice.MaxTimestampUtcTicks);
    }

    [Fact]
    public void UnknownLevelDoesNotCountAsError()
    {
        var slice = MakeSlice("x\n");
        slice.Add(new LogRecord { Level = (byte)LogLevel.Unknown });
        Assert.Equal(0, slice.ErrorCount);
        Assert.Equal(0, slice.WarningCount);
    }

    [Fact]
    public void CriticalCountsAsError()
    {
        var slice = MakeSlice("x\n");
        slice.Add(new LogRecord { Level = (byte)LogLevel.Critical });
        Assert.Equal(1, slice.ErrorCount);
    }

    [Fact]
    public void GrowsBeyondInitialRecordCapacity()
    {
        var slice = MakeSlice("x\n");
        for (int i = 0; i < 10_000; i++)
            slice.Add(new LogRecord { RawOffset = 0, RawLength = 1, LineNumber = i + 1 });

        Assert.Equal(10_000, slice.Count);
        Assert.Equal(1,      slice[0].LineNumber);
        Assert.Equal(10_000, slice[9_999].LineNumber);
    }

    [Fact]
    public void RawBytesAndMessageBytesExposeTheMappedRegions()
    {
        var slice = MakeSlice("ERROR something broke\n");
        slice.Add(new LogRecord { RawOffset = 0, RawLength = 21, MsgStart = 6, MsgLength = 15 });

        Assert.Equal("ERROR something broke", Encoding.UTF8.GetString(slice.RawBytes(0)));
        Assert.Equal("something broke",       Encoding.UTF8.GetString(slice.MessageBytes(0)));
    }

    [Fact]
    public void SetBlockStartTogglesTheFlagWithoutTouchingOthers()
    {
        var slice = MakeSlice("x\n");
        slice.Add(new LogRecord { RawOffset = 0, RawLength = 1, Flags = (byte)LogRecordFlags.LongMessage });

        slice.SetBlockStart(0, true);
        Assert.True(slice.Materialize(0).IsTimelineBlockStart);
        Assert.True(((LogRecordFlags)slice[0].Flags).HasFlag(LogRecordFlags.LongMessage));

        slice.SetBlockStart(0, false);
        Assert.False(slice.Materialize(0).IsTimelineBlockStart);
        Assert.True(((LogRecordFlags)slice[0].Flags).HasFlag(LogRecordFlags.LongMessage));
    }

    [Fact]
    public void EmptySliceHasInvertedTimeBounds()
    {
        var slice = MakeSlice("x\n");
        Assert.Equal(0, slice.Count);
        Assert.True(slice.MinTimestampUtcTicks > slice.MaxTimestampUtcTicks);
    }
}
