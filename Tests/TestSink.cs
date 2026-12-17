using System.Text;
using LumeLite.Core.Models;
using LumeLite.Core.Storage;

namespace LumeLite.Tests;

/// <summary>
/// Collects records in memory and resolves their offsets back to strings,
/// so parser tests can assert on content without building a whole slice.
/// </summary>
internal sealed class TestSink : ILogRecordSink
{
    private readonly byte[] _bytes;
    private readonly List<string> _overflow = new();
    private readonly ByteStringInterner _strings = new(Encoding.UTF8);

    public readonly List<LogRecord> Records = new();

    public TestSink(byte[] bytes) => _bytes = bytes;

    public void Add(in LogRecord record) => Records.Add(record);
    public int  Intern(ReadOnlySpan<byte> v) => _strings.Intern(v);
    public int  AddOverflowMessage(string m) { _overflow.Add(m); return _overflow.Count - 1; }

    public string Raw(int i) => Encoding.UTF8.GetString(_bytes, Records[i].RawOffset, Records[i].RawLength);

    public string Message(int i)
    {
        var r = Records[i];
        return ((LogRecordFlags)r.Flags & LogRecordFlags.MsgInOverflow) != 0
            ? _overflow[OverflowIndex.Read(in r)]
            : Encoding.UTF8.GetString(_bytes, r.RawOffset + r.MsgStart, r.MsgLength);
    }

    public string   Category(int i) => _strings.GetString(Records[i].CategoryId);
    public string   Thread(int i)   => _strings.GetString(Records[i].ThreadId);
    public string   Source(int i)   => _strings.GetString(Records[i].SourceId);
    public LogLevel Level(int i)    => (LogLevel)Records[i].Level;
}
