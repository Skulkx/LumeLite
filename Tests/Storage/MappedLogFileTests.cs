using System.Runtime.InteropServices;
using System.Text;
using LumeLite.Core.Storage;
using Microsoft.Win32.SafeHandles;
using Xunit;

namespace LumeLite.Tests.Storage;

public class MappedLogFileTests : IDisposable
{
    private const uint FsctlSetSparse = 0x000900C4;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(
        SafeFileHandle hDevice, uint dwIoControlCode, IntPtr lpInBuffer, uint nInBufferSize,
        IntPtr lpOutBuffer, uint nOutBufferSize, out uint lpBytesReturned, IntPtr lpOverlapped);

    private readonly List<string> _temp = new();

    private string Write(byte[] bytes)
    {
        var p = Path.Combine(Path.GetTempPath(), $"mlv2-{Guid.NewGuid():N}.log");
        File.WriteAllBytes(p, bytes);
        _temp.Add(p);
        return p;
    }

    public void Dispose()
    {
        foreach (var p in _temp) { try { File.Delete(p); } catch { /* best effort */ } }
    }

    [Fact]
    public void MapsUtf8ContentVerbatim()
    {
        var path = Write(Encoding.UTF8.GetBytes("hello log"));
        using var m = MappedLogFile.Open(path);
        Assert.Equal(9, m.Length);
        Assert.Equal("hello log", Encoding.UTF8.GetString(m.Span));
    }

    [Fact]
    public void SkipsUtf8Bom()
    {
        var bytes = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(Encoding.UTF8.GetBytes("abc")).ToArray();
        using var m = MappedLogFile.Open(Write(bytes));
        Assert.Equal(3, m.Length);
        Assert.Equal("abc", Encoding.UTF8.GetString(m.Span));
    }

    [Fact]
    public void TranscodesUtf16LeToUtf8()
    {
        var bytes = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes("Größe")).ToArray();
        using var m = MappedLogFile.Open(Write(bytes));
        Assert.Equal("Größe", Encoding.UTF8.GetString(m.Span));
    }

    [Fact]
    public void TranscodesUtf16BeToUtf8()
    {
        var bytes = Encoding.BigEndianUnicode.GetPreamble()
            .Concat(Encoding.BigEndianUnicode.GetBytes("Größe")).ToArray();
        using var m = MappedLogFile.Open(Write(bytes));
        Assert.Equal("Größe", Encoding.UTF8.GetString(m.Span));
    }

    [Fact]
    public void FallsBackToLatin1ForInvalidUtf8()
    {
        // 0xE4 on its own is not valid UTF-8 but is 'ä' in Latin-1
        using var m = MappedLogFile.Open(Write(new byte[] { (byte)'a', 0xE4, (byte)'b' }));
        Assert.Equal("aäb", m.GetString(0, (int)m.Length));
    }

    [Fact]
    public void DetectsPlainUtf8WithoutBom()
    {
        using var m = MappedLogFile.Open(Write(Encoding.UTF8.GetBytes("Größe")));
        Assert.Equal("Größe", m.GetString(0, (int)m.Length));
    }

    [Fact]
    public void EmptyFileMapsToEmptySpan()
    {
        using var m = MappedLogFile.Open(Write(Array.Empty<byte>()));
        Assert.Equal(0, m.Length);
        Assert.True(m.Span.IsEmpty);
    }

    [Fact]
    public void GetStringReadsSubRange()
    {
        using var m = MappedLogFile.Open(Write(Encoding.UTF8.GetBytes("0123456789")));
        Assert.Equal("345", m.GetString(3, 3));
        Assert.Equal(string.Empty, m.GetString(3, 0));
    }

    [Fact]
    public void GetStringRejectsOutOfRange()
    {
        using var m = MappedLogFile.Open(Write(Encoding.UTF8.GetBytes("abc")));
        Assert.Throws<ArgumentOutOfRangeException>(() => m.GetString(2, 5));
        Assert.Throws<ArgumentOutOfRangeException>(() => m.GetString(-1, 1));
    }

    [Fact]
    public void RemapSeesAppendedBytes()
    {
        var path = Write(Encoding.UTF8.GetBytes("line1\n"));
        using var m = MappedLogFile.Open(path);
        Assert.Equal(6, m.Length);

        File.AppendAllText(path, "line2\n");
        m.Remap();

        Assert.Equal(12, m.Length);
        Assert.Equal("line1\nline2\n", Encoding.UTF8.GetString(m.Span));
    }

    [Fact]
    public void DoesNotLockFileAgainstOtherWriters()
    {
        var path = Write(Encoding.UTF8.GetBytes("line1\n"));
        using var m = MappedLogFile.Open(path);
        // Live tail relies on the source staying writable while mapped
        using var fs = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
        fs.Write(Encoding.UTF8.GetBytes("line2\n"));
    }

    [Fact]
    public void DisposeRemovesTranscodedTempFile()
    {
        var bytes = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes("x")).ToArray();
        var before = Directory.GetFiles(Path.GetTempPath(), "mlv2-*.u8").Length;
        using (var m = MappedLogFile.Open(Write(bytes)))
        {
            Assert.Equal(before + 1, Directory.GetFiles(Path.GetTempPath(), "mlv2-*.u8").Length);
        }
        Assert.Equal(before, Directory.GetFiles(Path.GetTempPath(), "mlv2-*.u8").Length);
    }

    [Fact]
    public void ExposesOriginalPathEvenWhenTranscoded()
    {
        var bytes = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes("x")).ToArray();
        var path  = Write(bytes);
        using var m = MappedLogFile.Open(path);
        Assert.Equal(path, m.OriginalPath);
    }

    [Fact]
    public void CheckedLengthAccepts32GiBMaximumAndRejectsOverflow()
    {
        Assert.Equal(32L * 1024 * 1024 * 1024, MappedLogFile.MaxFileBytes);
        Assert.Equal(MappedLogFile.MaxFileBytes, MappedLogFile.CheckedLength(MappedLogFile.MaxFileBytes, "max.log"));
        Assert.Equal(0, MappedLogFile.CheckedLength(0, "empty.log"));

        var ex = Assert.Throws<NotSupportedException>(
            () => MappedLogFile.CheckedLength(MappedLogFile.MaxFileBytes + 1L, "huge.log"));
        Assert.Contains("32 GB", ex.Message);
    }

    [Fact]
    public void GetSpanRejectsOutOfRange()
    {
        using var m = MappedLogFile.Open(Write(Encoding.UTF8.GetBytes("abc")));
        Assert.Throws<ArgumentOutOfRangeException>(() => m.GetSpan(2, 5));
        Assert.Throws<ArgumentOutOfRangeException>(() => m.GetSpan(-1, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => m.GetSpan(1L << 30, 1));
    }

    [Fact]
    public void MapsAndReadsBytesBeyondTenGiB()
    {
        const long offset = 10L * 1024 * 1024 * 1024 + 17;
        var path = Path.Combine(Path.GetTempPath(), $"mlv2-{Guid.NewGuid():N}.log");
        _temp.Add(path);
        byte[] payload = Encoding.UTF8.GetBytes("tail-at-five-gigabytes\n");
        using (var fs = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite))
        {
            if (!DeviceIoControl(fs.SafeFileHandle, FsctlSetSparse, IntPtr.Zero, 0,
                                 IntPtr.Zero, 0, out _, IntPtr.Zero))
                throw new InvalidOperationException("FSCTL_SET_SPARSE failed: " + Marshal.GetLastWin32Error());
            fs.SetLength(offset + payload.Length);
            fs.Seek(offset, SeekOrigin.Begin);
            fs.Write(payload);
        }

        using var m = MappedLogFile.Open(path);
        Assert.Equal(offset + payload.Length, m.Length);
        Assert.Equal("tail-at-five-gigabytes\n", m.GetString(offset, payload.Length));
        Assert.Equal(payload, m.GetSpan(offset, payload.Length).ToArray());

        var slice = new LogFileSlice(0, path, m, "Universal Text");
        var rec = new LogRecord
        {
            RawPosition = offset,
            RawLength = payload.Length - 1,
            MsgStart = 0,
            MsgLength = (ushort)(payload.Length - 1),
            Level = (byte)LumeLite.Core.Models.LogLevel.Info,
        };
        slice.Add(in rec);
        Assert.Equal("tail-at-five-gigabytes", slice.RawString(0));
        Assert.Equal("tail-at-five-gigabytes", slice.Materialize(0).Message);
    }

    [Fact]
    public void RemapMapsAFileThatStartedEmpty()
    {
        var path = Write(Array.Empty<byte>());
        using var m = MappedLogFile.Open(path);

        Assert.Equal(0, m.Length);
        Assert.True(m.Span.IsEmpty);
        Assert.Equal(string.Empty, m.GetString(0, 0));

        File.WriteAllBytes(path, Encoding.UTF8.GetBytes("again\n"));
        m.Remap();
        Assert.Equal("again\n", Encoding.UTF8.GetString(m.Span));
    }
}
