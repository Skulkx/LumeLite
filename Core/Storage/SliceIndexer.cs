namespace LumeLite.Core.Storage;

public readonly record struct IndexProgress(long BytesDone, long TotalBytes, int RecordsParsed);

/// <summary>
/// Turns a mapped file into records. Because the file is mapped rather than read,
/// it can be split at record boundaries and parsed across all cores with no copying
/// and no buffer stitching.
/// </summary>
public static class SliceIndexer
{
    /// <summary>Below this, the coordination overhead outweighs the parallelism.</summary>
    public const int MinBytesForParallel = 4 * 1024 * 1024;

    /// <summary>
    /// Keeps every block's length inside a 32-bit <see cref="ReadOnlySpan{T}"/>, even for
    /// multi-gigabyte files on a machine with a single core.
    /// </summary>
    private const long MaxBlockBytes = 1L << 30;

    /// <summary>How far forward a split point may scan for a safe record boundary.</summary>
    private const int BoundaryScanWindow = 1024 * 1024;

    public static void Index(LogFileSlice slice, MappedLogFile file, ISpanLogParser parser,
                             IProgress<IndexProgress>? progress, CancellationToken ct)
        => Index(slice, file, parser, Environment.ProcessorCount, progress, ct);

    /// <param name="minBytesPerBlock">
    /// Smallest block worth handing to its own worker. Tests lower it to force many
    /// block boundaries on small inputs; production uses <see cref="MinBytesForParallel"/>.
    /// </param>
    public static void Index(LogFileSlice slice, MappedLogFile file, ISpanLogParser parser,
                             int maxParallelism, IProgress<IndexProgress>? progress, CancellationToken ct,
                             int minBytesPerBlock = MinBytesForParallel)
    {
        ct.ThrowIfCancellationRequested();

        long total = file.Length;
        if (total == 0)
        {
            progress?.Report(new IndexProgress(0, 0, 0));
            return;
        }

        var bounds = ComputeBlockBounds(file, parser, total, maxParallelism, minBytesPerBlock);
        int blocks = bounds.Length - 1;

        // Line numbers are known up front: counting newlines is far cheaper than
        // parsing, so a prefix sum beats fixing numbers up afterwards.
        var firstLine = new int[blocks];
        {
            var newlines = new int[blocks];
            RunBlocks(blocks, maxParallelism, ct, i =>
            {
                newlines[i] = CountNewlines(file.GetSpan(bounds[i], BlockLength(bounds[i], bounds[i + 1])));
            });

            int running = 1;
            for (int i = 0; i < blocks; i++)
            {
                firstLine[i] = running;
                running += newlines[i];
            }
        }

        var buffers = new RecordBuffer[blocks];
        long bytesDone = 0;
        int recordsParsed = 0;

        RunBlocks(blocks, maxParallelism, ct, i =>
        {
            var buffer = new RecordBuffer(file.Encoding);
            long start = bounds[i], end = bounds[i + 1];
            int len = BlockLength(start, end);
            parser.ParseBlock(file.GetSpan(start, len), start, firstLine[i], buffer);
            buffers[i] = buffer;

            if (progress != null)
            {
                long done = Interlocked.Add(ref bytesDone, len);
                int recs = Interlocked.Add(ref recordsParsed, buffer.Count);
                progress.Report(new IndexProgress(done, total, recs));
            }
        });

        // Serial merge in block order: re-intern each worker's private string table
        // into the slice's, then append its records with the remapped ids.
        for (int i = 0; i < blocks; i++)
        {
            ct.ThrowIfCancellationRequested();
            buffers[i].FlushInto(slice);
        }

        progress?.Report(new IndexProgress(total, total, slice.Count));
    }

    private static int BlockLength(long start, long end) => checked((int)(end - start));

    private static void RunBlocks(int count, int maxParallelism, CancellationToken ct, Action<int> body)
    {
        if (count == 1 || maxParallelism <= 1)
        {
            for (int i = 0; i < count; i++) { ct.ThrowIfCancellationRequested(); body(i); }
            return;
        }

        var options = new ParallelOptions
        {
            MaxDegreeOfParallelism = maxParallelism,
            CancellationToken      = ct,
        };
        Parallel.For(0, count, options, body);
    }

    private static long[] ComputeBlockBounds(MappedLogFile file, ISpanLogParser parser, long total,
                                             int maxParallelism, int minBytesPerBlock)
    {
        long sizeBlocks = (total + MaxBlockBytes - 1) / MaxBlockBytes;
        int parallelBlocks = total < minBytesPerBlock || maxParallelism <= 1
            ? 1
            : (int)Math.Min(maxParallelism, Math.Max(1, total / minBytesPerBlock));
        int blocks = (int)Math.Max(sizeBlocks, parallelBlocks);

        if (blocks <= 1) return new[] { 0L, total };

        var bounds = new List<long>(blocks + 1) { 0 };
        for (int i = 1; i < blocks; i++)
        {
            long approx   = total * i / blocks;
            long boundary = FindBoundaryNear(file, parser, approx, total);
            if (boundary > bounds[^1] && boundary < total) bounds.Add(boundary);
        }

        bounds.Add(total);
        return bounds.ToArray();
    }

    /// <summary>
    /// Asks the parser for the next record start after <paramref name="approx"/> using a
    /// bounded window instead of a whole-file span (which cannot exceed 2 GiB). When the
    /// window ends before a boundary is found, the split point is skipped — fewer blocks
    /// are safe, an unsafe boundary is not.
    /// </summary>
    private static long FindBoundaryNear(MappedLogFile file, ISpanLogParser parser,
                                         long approx, long total)
    {
        if (approx <= 0 || approx >= total) return -1;

        long scanStart = Math.Max(0, approx - 1);
        int len = (int)Math.Min(BoundaryScanWindow, total - scanStart);
        int from = (int)(approx - scanStart);
        int boundary = parser.FindRecordBoundary(file.GetSpan(scanStart, len), from);
        if (boundary <= 0 || boundary >= len) return -1;
        return scanStart + boundary;
    }

    private static int CountNewlines(ReadOnlySpan<byte> s)
    {
        int n = 0, i = 0;
        while (i < s.Length)
        {
            int k = s[i..].IndexOf((byte)'\n');
            if (k < 0) break;
            n++;
            i += k + 1;
        }
        return n;
    }
}

/// <summary>
/// Per-worker sink. Owns a private interner so workers never contend, and is merged
/// into the slice serially afterwards.
/// </summary>
internal sealed class RecordBuffer : ILogRecordSink
{
    private LogRecord[] _records = new LogRecord[1024];
    private readonly List<string> _overflow = new();
    private readonly ByteStringInterner _strings;

    public int Count { get; private set; }

    public RecordBuffer(System.Text.Encoding encoding) => _strings = new ByteStringInterner(encoding);

    public void Add(in LogRecord record)
    {
        if (Count == _records.Length) Array.Resize(ref _records, _records.Length * 2);
        _records[Count++] = record;
    }

    public int Intern(ReadOnlySpan<byte> value) => _strings.Intern(value);

    public int AddOverflowMessage(string message)
    {
        _overflow.Add(message);
        return _overflow.Count - 1;
    }

    public void FlushInto(LogFileSlice slice)
    {
        // local id -> slice id
        var map = new int[_strings.Count];
        for (int id = 0; id < _strings.Count; id++)
            map[id] = slice.Intern(_strings.GetBytes(id));

        var overflowBase = new int[_overflow.Count];
        for (int i = 0; i < _overflow.Count; i++)
            overflowBase[i] = slice.AddOverflowMessage(_overflow[i]);

        for (int i = 0; i < Count; i++)
        {
            ref var r = ref _records[i];
            r.CategoryId = map[r.CategoryId];
            r.ThreadId   = map[r.ThreadId];
            r.SourceId   = map[r.SourceId];

            if (((LogRecordFlags)r.Flags & LogRecordFlags.MsgInOverflow) != 0)
                OverflowIndex.Write(ref r, overflowBase[OverflowIndex.Read(in r)]);

            slice.Add(in r);
        }
    }
}
