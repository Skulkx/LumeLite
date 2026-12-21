using System.Collections.Concurrent;
using System.Text;
using LumeLite.Core.Analyzers;
using LumeLite.Core.Interfaces;
using LumeLite.Core.Models;
using LumeLite.Core.Storage;

namespace LumeLite.Core.Services;

public class LogService : IDisposable
{
    private readonly IParserRegistry   _parserRegistry;
    private readonly IAnalyzerRegistry _analyzerRegistry;
    private readonly ConcurrentDictionary<string, FileSystemWatcher> _watchers = new();
    private readonly ConcurrentDictionary<string, LogSource>         _sources  = new();
    private readonly ConcurrentDictionary<string, int>               _sliceIndexByPath = new();
    private int _nextColorIndex;

    /// <summary>The record store every front-end reads from.</summary>
    public LogStore Store { get; } = new();

    // Hex color palette (WPF ARGB #AARRGGBB format)
    private static readonly string[] SourceColorHexes =
    [
        "#FF64B5F6", // Blue
        "#FF81C784", // Green
        "#FFFFB74D", // Orange
        "#FFF08080", // Red
        "#FFBA68C8", // Purple
        "#FF4DD0E1", // Cyan
        "#FFFFF176", // Yellow
        "#FFFF8A65", // Deep Orange
    ];

    /// <summary>Raised once a file has been fully indexed.</summary>
    public event Action<LogFileSlice>? SourceIndexed;

    /// <summary>Live tail appended rows: (sliceIndex, fromRow, count).</summary>
    public event Action<int, int, int>? RecordsAppended;

    public event Action? SourcesChanged;
    public event Action<LoadProgress>? LoadProgressChanged;

    public LogService(IParserRegistry parserRegistry, IAnalyzerRegistry analyzerRegistry)
    {
        _parserRegistry   = parserRegistry;
        _analyzerRegistry = analyzerRegistry;
    }

    /// <summary>
    /// Indexes a file into <see cref="Store"/> and returns the number of entries.
    /// Entries themselves are not handed out — they are materialised on demand.
    /// </summary>
    public async Task<int> LoadFileAsync(string filePath, bool liveMode = false, CancellationToken ct = default)
    {
        if (_sources.ContainsKey(filePath)) return 0;

        var colorIndex = Interlocked.Increment(ref _nextColorIndex) - 1;
        var source = new LogSource
        {
            FilePath    = filePath,
            DisplayName = Path.GetFileName(filePath),
            ColorHex    = SourceColorHexes[colorIndex % SourceColorHexes.Length],
            IsLiveMode  = liveMode,
        };

        // Binary parsers are identified by extension only — CanParse cannot sniff binary data
        var ext = Path.GetExtension(filePath).ToLowerInvariant();
        var binaryParser = _parserRegistry.Parsers.FirstOrDefault(
            p => p.RequiresFilePath && p.SupportedExtensions.Any(e => e == ext));

        var progress = new Progress<IndexProgress>(p => LoadProgressChanged?.Invoke(new LoadProgress
        {
            FileName      = source.DisplayName,
            BytesRead     = p.BytesDone,
            TotalBytes    = p.TotalBytes,
            EntriesParsed = p.RecordsParsed,
        }));

        LogFileSlice slice = binaryParser != null
            ? await Task.Run(() => IndexBinary(filePath, source, binaryParser, ct), ct)
            : await Task.Run(() => IndexText(filePath, source, progress, ct), ct);

        source.EntryCount   = slice.Count;
        source.LastFileSize = new FileInfo(filePath).Length;
        _sources.TryAdd(filePath, source);
        _sliceIndexByPath[filePath] = slice.SliceIndex;

        Store.RebuildOrder();

        LoadProgressChanged?.Invoke(new LoadProgress
        {
            FileName      = source.DisplayName,
            BytesRead     = source.LastFileSize,
            TotalBytes    = source.LastFileSize,
            EntriesParsed = slice.Count,
            IsComplete    = true,
        });

        SourceIndexed?.Invoke(slice);
        SourcesChanged?.Invoke();

        if (liveMode && binaryParser == null) StartWatching(filePath);

        return slice.Count;
    }

    private LogFileSlice IndexText(string filePath, LogSource source,
                                   IProgress<IndexProgress> progress, CancellationToken ct)
    {
        var mapped = MappedLogFile.Open(filePath);
        try
        {
            var parser = SelectParser(filePath, mapped);
            source.ParserName = parser.Name;

            int index = Store.ReserveSliceIndex();
            var slice = new LogFileSlice(index, filePath, mapped, parser.Name) { ColorHex = source.ColorHex };
            SliceIndexer.Index(slice, mapped, parser, progress, ct);
            Store.PublishSlice(index, slice);
            return slice;
        }
        catch
        {
            mapped.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Binary formats have no text file to map. Their parser yields entries whose raw
    /// text is concatenated into one buffer, which is then mapped like any other source.
    /// </summary>
    private LogFileSlice IndexBinary(string filePath, LogSource source, ILogParser parser, CancellationToken ct)
    {
        source.ParserName = parser.Name;

        var entries = new List<LogEntry>();
        var buffer  = new MemoryStream();
        var offsets = new List<(int Start, int Len)>();

        foreach (var entry in parser.ParseFile(filePath))
        {
            ct.ThrowIfCancellationRequested();
            var bytes = Encoding.UTF8.GetBytes(entry.RawLine);
            offsets.Add(((int)buffer.Position, bytes.Length));
            buffer.Write(bytes);
            buffer.WriteByte((byte)'\n');
            entries.Add(entry);
        }

        var mapped = MappedLogFile.FromBytes(buffer.ToArray(), filePath);
        try
        {
            int index = Store.ReserveSliceIndex();
            var slice = new LogFileSlice(index, filePath, mapped, parser.Name) { ColorHex = source.ColorHex };

            for (int i = 0; i < entries.Count; i++)
            {
                var e   = entries[i];
                var rec = new LogRecord
                {
                    RawPosition       = offsets[i].Start,
                    RawLength         = offsets[i].Len,
                    LineNumber        = e.LineNumber > 0 ? e.LineNumber : i + 1,
                    Level             = (byte)e.Level,
                    TimestampUtcTicks = e.Timestamp.HasValue ? ToUtcTicks(e.Timestamp.Value) : LogRecord.NoTimestamp,
                    CategoryId        = InternOrEmpty(slice, e.Category),
                    ThreadId          = InternOrEmpty(slice, e.ThreadId),
                    SourceId          = InternOrEmpty(slice, e.Source),
                };

                int at = string.IsNullOrEmpty(e.Message) ? -1 : e.RawLine.IndexOf(e.Message, StringComparison.Ordinal);
                if (at >= 0)
                {
                    int byteStart = Encoding.UTF8.GetByteCount(e.RawLine.AsSpan(0, at));
                    int byteLen   = Encoding.UTF8.GetByteCount(e.Message);
                    if (byteStart <= ushort.MaxValue && byteLen <= ushort.MaxValue)
                    {
                        rec.MsgStart  = (ushort)byteStart;
                        rec.MsgLength = (ushort)byteLen;
                    }
                    else at = -1;
                }
                if (at < 0)
                {
                    rec.Flags |= (byte)LogRecordFlags.MsgInOverflow;
                    OverflowIndex.Write(ref rec, slice.AddOverflowMessage(e.Message));
                }

                slice.Add(in rec);
            }

            Store.PublishSlice(index, slice);
            return slice;
        }
        catch
        {
            mapped.Dispose();
            throw;
        }
    }

    private static long ToUtcTicks(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc   => value.Ticks,
        DateTimeKind.Local => value.ToUniversalTime().Ticks,
        _                  => DateTime.SpecifyKind(value, DateTimeKind.Local).ToUniversalTime().Ticks,
    };

    private static int InternOrEmpty(ILogRecordSink sink, string? value)
        => string.IsNullOrEmpty(value)
            ? sink.Intern(ReadOnlySpan<byte>.Empty)
            : sink.Intern(Encoding.UTF8.GetBytes(value));

    /// <summary>
    /// Keeps the existing selection semantics (extension + CanParse, Universal Text last)
    /// and wraps anything that is not span-capable in <see cref="LegacyParserAdapter"/>.
    /// </summary>
    private ISpanLogParser SelectParser(string filePath, MappedLogFile mapped)
    {
        var head = mapped.GetSpan(0, (int)Math.Min(8192, mapped.Length));
        var text = mapped.Encoding.GetString(head);
        var firstLines = text.Split('\n')
                             .Select(l => l.TrimEnd('\r'))
                             .Where(l => l.Length > 0)
                             .Take(10)
                             .ToArray();

        var parser = _parserRegistry.GetBestParser(filePath, firstLines).ForFile(filePath);
        return parser as ISpanLogParser ?? new LegacyParserAdapter(parser);
    }

    /// <summary>Lazily materialises one source's entries — for TUI, PowerShell and export.</summary>
    public IEnumerable<LogEntry> StreamEntries(string filePath)
    {
        if (!_sliceIndexByPath.TryGetValue(filePath, out int index)) yield break;
        var slice = Store.GetSlice(index);
        if (slice == null) yield break;

        for (int row = 0; row < slice.Count; row++)
            yield return slice.Materialize(row);
    }

    private void StartWatching(string filePath)
    {
        var dir = Path.GetDirectoryName(filePath) ?? ".";
        var watcher = new FileSystemWatcher(dir, Path.GetFileName(filePath))
        {
            NotifyFilter        = NotifyFilters.LastWrite | NotifyFilters.Size,
            EnableRaisingEvents = true,
        };
        watcher.Changed += OnFileChanged;
        _watchers.TryAdd(filePath, watcher);
    }

    private void OnFileChanged(object sender, FileSystemEventArgs e)
    {
        if (!_sources.TryGetValue(e.FullPath, out var source)) return;
        if (!_sliceIndexByPath.TryGetValue(e.FullPath, out int sliceIndex)) return;

        var slice = Store.GetSlice(sliceIndex);
        if (slice == null) return;

        try
        {
            var info = new FileInfo(e.FullPath);
            if (info.Length <= source.LastFileSize) return;

            int fromRow   = slice.Count;
            long fromByte = source.LastFileSize;
            int nextLine  = fromRow > 0 ? slice[fromRow - 1].LineNumber + 1 : 1;

            slice.Remap();
            var parser = _parserRegistry.GetParserByName(source.ParserName).ForFile(source.FilePath);
            var span   = parser as ISpanLogParser ?? new LegacyParserAdapter(parser);

            var mapped = slice.File;
            if (fromByte >= mapped.Length) return;
            int tailLength = checked((int)(mapped.Length - fromByte));
            span.ParseBlock(mapped.GetSpan(fromByte, tailLength), fromByte, nextLine, slice);

            source.LastFileSize = info.Length;
            source.EntryCount   = slice.Count;

            int added = slice.Count - fromRow;
            if (added > 0)
            {
                Store.RebuildOrder();
                RecordsAppended?.Invoke(sliceIndex, fromRow, added);
            }
        }
        catch (IOException)             { /* file may be locked briefly */ }
        catch (ObjectDisposedException) { }
    }

    public void RemoveSource(string filePath)
    {
        _sources.TryRemove(filePath, out _);
        if (_watchers.TryRemove(filePath, out var watcher)) watcher.Dispose();
        if (_sliceIndexByPath.TryRemove(filePath, out int sliceIndex)) Store.RemoveSlice(sliceIndex);
        SourcesChanged?.Invoke();
    }

    public void ToggleLiveMode(string filePath, bool enable)
    {
        if (!_sources.TryGetValue(filePath, out var source)) return;
        source.IsLiveMode = enable;
        // Treat unknown parser names as binary (safe default: no watcher)
        var knownParser = _parserRegistry.Parsers.FirstOrDefault(p => p.Name == source.ParserName);
        var isBinary = knownParser?.RequiresFilePath ?? true;
        if (enable && !isBinary && !_watchers.ContainsKey(filePath))
            StartWatching(filePath);
        else if (!enable && _watchers.TryRemove(filePath, out var w))
            w.Dispose();
    }

    public IReadOnlyList<LogSource> GetSources() => _sources.Values.ToList().AsReadOnly();

    /// <summary>Slice index for a loaded path, or -1.</summary>
    public int GetSliceIndex(string filePath)
        => _sliceIndexByPath.TryGetValue(filePath, out int i) ? i : -1;

    /// <summary>
    /// Ein Scan für alle registrierten Analyzer UND die Statistik. Getrennte Läufe wären zwei
    /// Durchgänge über denselben Store; die Statistik reitet deshalb als
    /// <see cref="StatisticsCollector"/> im selben Durchlauf mit.
    /// </summary>
    public AnalysisRun RunAnalysis(LogScanContext ctx, IReadOnlyList<LogSource> sources,
                                   CancellationToken ct = default)
    {
        // Je Lauf frische Instanzen: ein IRecordAnalyzer ist über einen Lauf zustandsbehaftet.
        var analyzers  = _analyzerRegistry.RecordAnalyzers.Select(f => f()).ToList();
        var statistics = new StatisticsCollector(sources);

        var all = new List<IRecordAnalyzer>(analyzers.Count + 1);
        all.AddRange(analyzers);
        all.Add(statistics);

        ctx.Run(all, ct);

        // ToList() ZUERST, dann Curves lesen: Finish() ist in den meisten Analyzern ein Iterator
        // und baut seinen Zustand erst beim Enumerieren zusammen. Generische Musterbefunde für
        // bereits fachspezifisch abgedeckte Einträge werden dabei entfernt.
        var rawResults = analyzers
            .SelectMany(a => a.Finish())
            .ToList();
        var results = GenericFindingSuppressor.Filter(analyzers, rawResults)
            .OrderByDescending(r => r.Severity)
            .ToList();

        var curves = analyzers.OfType<IMetricProducer>().SelectMany(p => p.Curves).ToList();

        return new AnalysisRun(results, statistics.Build(ctx), curves);
    }

    public static List<LogEntry> MergeAndSort(IEnumerable<LogEntry> entries)
    {
        return entries
            .OrderBy(e => e.Timestamp ?? DateTime.MinValue)
            .ThenBy(e => e.Id)
            .ToList();
    }

    public void Dispose()
    {
        foreach (var w in _watchers.Values) w.Dispose();
        _watchers.Clear();
        Store.Dispose();
    }
}
