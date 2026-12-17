using System.IO.MemoryMappedFiles;
using System.Text;

namespace LumeLite.Core.Storage;

/// <summary>
/// Read-only view of a log file's bytes backed by a memory mapping.
/// The bytes live in the OS page cache, never on the managed heap, so an
/// 800 MB log costs nothing in GC terms and Windows can evict it under pressure.
/// UTF-16 sources are transcoded to UTF-8 in %TEMP% once at open time, so the
/// rest of the pipeline only ever deals with one byte encoding family.
/// </summary>
public sealed unsafe class MappedLogFile : IDisposable
{
    /// <summary>
    /// 35-bit record offsets (32 GiB) are the hard limit; see <see cref="LogRecord.RawPosition"/>.
    /// </summary>
    public const long MaxFileBytes = 1L << 35;

    private readonly string _mappedPath;
    private readonly bool   _mappedPathIsTemp;

    private MemoryMappedFile?         _mmf;
    private MemoryMappedViewAccessor? _view;
    private byte* _ptr;
    private long  _length;

    public Encoding Encoding     { get; }
    public string   OriginalPath { get; }

    private MappedLogFile(string originalPath, string mappedPath, bool isTemp, Encoding encoding)
    {
        OriginalPath      = originalPath;
        _mappedPath       = mappedPath;
        _mappedPathIsTemp = isTemp;
        Encoding          = encoding;
        Map();
    }

    public static MappedLogFile Open(string path)
    {
        var info = new FileInfo(path);
        if (info.Length > MaxFileBytes)
            throw new NotSupportedException(
                $"'{info.Name}' ist {info.Length / (1024.0 * 1024 * 1024):F1} GB groß. " +
                "Einzeldateien über 32 GB werden nicht unterstützt.");

        var (encoding, bomLength, needsTranscode) = DetectEncoding(path);

        if (needsTranscode)
        {
            var temp = NewTempPath();
            using (var src = new StreamReader(
                       new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite),
                       encoding, detectEncodingFromByteOrderMarks: true))
            using (var dst = new StreamWriter(temp, false, new UTF8Encoding(false)))
            {
                var buf = new char[64 * 1024];
                int n;
                while ((n = src.Read(buf, 0, buf.Length)) > 0) dst.Write(buf, 0, n);
            }
            return new MappedLogFile(path, temp, true, new UTF8Encoding(false));
        }

        if (bomLength > 0)
        {
            // Strip the BOM so offset 0 is the first content byte.
            var temp = NewTempPath();
            using (var src = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var dst = File.Create(temp))
            {
                src.Seek(bomLength, SeekOrigin.Begin);
                src.CopyTo(dst, 1024 * 1024);
            }
            return new MappedLogFile(path, temp, true, encoding);
        }

        return new MappedLogFile(path, path, false, encoding);
    }

    /// <summary>
    /// Maps a buffer the caller assembled itself. Used for binary formats such as
    /// EVTX, which have no text file to map — their parser yields entries whose raw
    /// text is concatenated into one buffer so the rest of the pipeline is unchanged.
    /// </summary>
    public static MappedLogFile FromBytes(byte[] utf8, string originalPath)
    {
        var temp = NewTempPath();
        File.WriteAllBytes(temp, utf8);
        return new MappedLogFile(originalPath, temp, true, new UTF8Encoding(false));
    }

    private static string NewTempPath()
        => Path.Combine(Path.GetTempPath(), $"mlv2-{Guid.NewGuid():N}.u8");

    private static (Encoding encoding, int bomLength, bool needsTranscode) DetectEncoding(string path)
    {
        Span<byte> head = stackalloc byte[4096];
        int read;
        using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            read = fs.Read(head);
        head = head[..read];

        if (read >= 3 && head[0] == 0xEF && head[1] == 0xBB && head[2] == 0xBF)
            return (new UTF8Encoding(false), 3, false);
        if (read >= 2 && head[0] == 0xFF && head[1] == 0xFE)
            return (Encoding.Unicode, 2, true);
        if (read >= 2 && head[0] == 0xFE && head[1] == 0xFF)
            return (Encoding.BigEndianUnicode, 2, true);

        // A short read means we saw the whole file, so a multi-byte sequence
        // running off the end is genuinely invalid rather than merely clipped.
        bool sampleIsWholeFile = read < 4096;

        return IsValidUtf8(head, sampleIsWholeFile)
            ? (new UTF8Encoding(false), 0, false)
            : (Encoding.Latin1, 0, false);
    }

    private static bool IsValidUtf8(ReadOnlySpan<byte> data, bool sampleIsWholeFile)
    {
        int i = 0;
        while (i < data.Length)
        {
            byte b = data[i];
            int extra = b switch
            {
                < 0x80              => 0,
                >= 0xC2 and <= 0xDF => 1,
                >= 0xE0 and <= 0xEF => 2,
                >= 0xF0 and <= 0xF4 => 3,
                _                   => -1
            };
            if (extra < 0) return false;
            if (i + extra >= data.Length)
                return !sampleIsWholeFile;   // clipped sample: benefit of the doubt; whole file: invalid
            for (int k = 1; k <= extra; k++)
                if ((data[i + k] & 0xC0) != 0x80) return false;
            i += extra + 1;
        }
        return true;
    }

    private void Map()
    {
        long len = new FileInfo(_mappedPath).Length;
        _length = CheckedLength(len, _mappedPath);
        if (_length == 0) { _ptr = null; return; }

        // FileShare.ReadWrite keeps the source writable — live tail depends on it.
        var fs = new FileStream(_mappedPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        _mmf  = MemoryMappedFile.CreateFromFile(
            fs, null, len, MemoryMappedFileAccess.Read, HandleInheritability.None, leaveOpen: false);
        _view = _mmf.CreateViewAccessor(0, len, MemoryMappedFileAccess.Read);
        _view.SafeMemoryMappedViewHandle.AcquirePointer(ref _ptr);
    }

    /// <summary>
    /// Validates the file length against the 35-bit record-offset limit before mapping.
    /// Open checks once, but a live-tailed file can keep growing past the limit between
    /// Remap() calls.
    /// </summary>
    internal static long CheckedLength(long length, string path)
    {
        if (length > MaxFileBytes)
            throw new NotSupportedException(
                $"'{Path.GetFileName(path)}' ist {length / (1024.0 * 1024 * 1024):F1} GB groß. " +
                "Einzeldateien über 32 GB werden nicht unterstützt.");
        return length;
    }

    private void Unmap()
    {
        if (_ptr != null) { _view!.SafeMemoryMappedViewHandle.ReleasePointer(); _ptr = null; }
        _view?.Dispose(); _view = null;
        _mmf?.Dispose();  _mmf  = null;
    }

    public long Length => _length;

    /// <summary>
    /// Whole-file view for callers that know the file fits in an int-sized span (tests,
    /// small helpers). Files above 2 GiB must use <see cref="GetSpan"/> instead.
    /// </summary>
    public ReadOnlySpan<byte> Span
        => _ptr == null ? ReadOnlySpan<byte>.Empty : new ReadOnlySpan<byte>(_ptr, checked((int)_length));

    /// <summary>A byte range of the mapped file; the length is an int so blocks stay span-sized.</summary>
    public ReadOnlySpan<byte> GetSpan(long offset, int length)
    {
        if (offset < 0 || length < 0 || offset > _length - length)
            throw new ArgumentOutOfRangeException(nameof(offset));
        if (length == 0) return ReadOnlySpan<byte>.Empty;
        if (_ptr == null) throw new InvalidOperationException("The log file is not mapped.");
        return new ReadOnlySpan<byte>(_ptr + offset, length);
    }

    public string GetString(long offset, int length)
    {
        if (offset < 0 || length < 0 || offset > _length - length)
            throw new ArgumentOutOfRangeException(nameof(offset));
        if (length == 0) return string.Empty;
        if (_ptr == null) throw new InvalidOperationException("The log file is not mapped.");
        return Encoding.GetString(_ptr + offset, length);
    }

    /// <summary>Re-maps after the file grew (live tail).</summary>
    public void Remap()
    {
        Unmap();
        Map();
    }

    public void Dispose()
    {
        Unmap();
        if (_mappedPathIsTemp) { try { File.Delete(_mappedPath); } catch { /* best effort */ } }
    }
}
