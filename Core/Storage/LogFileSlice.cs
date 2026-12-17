using LumeLite.Core.Models;

namespace LumeLite.Core.Storage;

/// <summary>
/// One loaded file: its mapped bytes, its records, and its string table.
/// <see cref="Materialize"/> is the only place a <see cref="LogEntry"/> object
/// comes into existence — for the handful of rows actually on screen.
/// </summary>
public sealed class LogFileSlice : IDisposable, ILogRecordSink
{
    private readonly MappedLogFile _file;
    private LogRecord[]   _records  = new LogRecord[4096];
    private readonly List<string> _overflow = new();

    public int    SliceIndex { get; }
    public string FilePath   { get; }
    public string ParserName { get; internal set; }

    /// <summary>Colour of the source this slice belongs to; stamped onto materialised entries.</summary>
    public string ColorHex { get; set; } = string.Empty;
    public ByteStringInterner Strings { get; }

    /// <summary>The mapped bytes behind this slice; exposed for live tail.</summary>
    public MappedLogFile File => _file;

    public int  Count        { get; private set; }
    public int  ErrorCount   { get; private set; }
    public int  WarningCount { get; private set; }

    /// <summary>Number of records per <see cref="LogLevel"/> ordinal. Cheap to aggregate
    /// across slices and used by the severity popover's counts.</summary>
    public const int LevelCount = 7;
    public int[] LevelCounts { get; } = new int[LevelCount];

    /// <summary>Inverted (Min &gt; Max) while the slice holds no timestamped record.</summary>
    public long MinTimestampUtcTicks { get; private set; } = long.MaxValue;
    public long MaxTimestampUtcTicks { get; private set; } = long.MinValue;

    public LogFileSlice(int sliceIndex, string filePath, MappedLogFile file, string parserName)
    {
        SliceIndex = sliceIndex;
        FilePath   = filePath;
        ParserName = parserName;
        _file      = file;
        Strings    = new ByteStringInterner(file.Encoding);
    }

    public ref readonly LogRecord this[int row] => ref _records[row];

    public void Add(in LogRecord record)
    {
        if (Count == _records.Length) Array.Resize(ref _records, _records.Length * 2);
        _records[Count++] = record;

        var level = (LogLevel)record.Level;
        if ((uint)record.Level < LevelCount) LevelCounts[record.Level]++;
        if (level.IsAtLeastError())         ErrorCount++;
        else if (level == LogLevel.Warning) WarningCount++;

        if (record.HasTimestamp)
        {
            if (record.TimestampUtcTicks < MinTimestampUtcTicks) MinTimestampUtcTicks = record.TimestampUtcTicks;
            if (record.TimestampUtcTicks > MaxTimestampUtcTicks) MaxTimestampUtcTicks = record.TimestampUtcTicks;
        }
    }

    public int Intern(ReadOnlySpan<byte> value) => Strings.Intern(value);

    public int AddOverflowMessage(string message)
    {
        _overflow.Add(message);
        return _overflow.Count - 1;
    }

    public ReadOnlySpan<byte> RawBytes(int row)
    {
        ref readonly var r = ref _records[row];
        return _file.GetSpan(r.RawPosition, r.RawLength);
    }

    /// <summary>Empty when the message lives in the overflow table rather than the mapped file.</summary>
    public ReadOnlySpan<byte> MessageBytes(int row)
    {
        ref readonly var r = ref _records[row];
        if (((LogRecordFlags)r.Flags & LogRecordFlags.MsgInOverflow) != 0)
            return ReadOnlySpan<byte>.Empty;
        return _file.GetSpan(r.RawPosition + r.MsgStart, r.MsgLength);
    }

    /// <summary>
    /// The message as a string — for the handful of rows an analyzer really needs. Unlike
    /// <see cref="Materialize"/> this creates no <see cref="LogEntry"/> and no second string
    /// for the raw line.
    /// </summary>
    public string MessageString(int row)
    {
        ref readonly var r = ref _records[row];
        return ((LogRecordFlags)r.Flags & LogRecordFlags.MsgInOverflow) != 0
             ? _overflow[OverflowIndex.Read(in r)]
             : _file.GetString(r.RawPosition + r.MsgStart, r.MsgLength);
    }

    /// <summary>The raw line as a string; see <see cref="MessageString"/>.</summary>
    public string RawString(int row)
    {
        ref readonly var r = ref _records[row];
        return _file.GetString(r.RawPosition, r.RawLength);
    }

    public LogEntry Materialize(int row)
    {
        ref readonly var r = ref _records[row];
        var flags = (LogRecordFlags)r.Flags;

        string message = (flags & LogRecordFlags.MsgInOverflow) != 0
            ? _overflow[OverflowIndex.Read(in r)]
            : _file.GetString(r.RawPosition + r.MsgStart, r.MsgLength);

        return new LogEntry
        {
            Id        = RowRef.Pack(SliceIndex, row),
            Timestamp = r.HasTimestamp
                      ? new DateTime(r.TimestampUtcTicks, DateTimeKind.Utc).ToLocalTime()
                      : null,
            Level      = (LogLevel)r.Level,
            Message    = message,
            RawLine    = _file.GetString(r.RawPosition, r.RawLength),
            Category   = Strings.GetString(r.CategoryId),
            ThreadId   = Strings.GetString(r.ThreadId),
            Source     = Strings.GetString(r.SourceId),
            LineNumber = r.LineNumber,
            SourceFile = FilePath,
            SourceColorHex = ColorHex,
            IsTimelineBlockStart = (flags & LogRecordFlags.TimelineBlockStart) != 0,
        };
    }

    /// <summary>Re-maps after the source grew; existing offsets stay valid because bytes are only appended.</summary>
    public void Remap() => _file.Remap();

    public void SetBlockStart(int row, bool value)
    {
        if (value) _records[row].Flags |= (byte)LogRecordFlags.TimelineBlockStart;
        else       _records[row].Flags &= unchecked((byte)~(byte)LogRecordFlags.TimelineBlockStart);
    }

    public void Dispose() => _file.Dispose();
}
