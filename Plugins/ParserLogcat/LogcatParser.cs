using System.IO;
using System.Text.RegularExpressions;
using LumeLite.Core.Interfaces;
using LumeLite.Core.Models;
using LumeLite.Core.Storage;

namespace LumeLite.Plugins.Parsers;

/// <summary>
/// Parses Android logcat output (threadtime and brief formats).
/// Useful for diagnosing Bluetooth HID device issues from the Android side.
/// </summary>
public class LogcatParser : ILogParser, ISpanLogParser
{
    private readonly DateTime _reference;

    /// <summary>Referenzzeitpunkt ist die aktuelle Zeit; <see cref="ForFile"/> ersetzt sie
    /// durch die Änderungszeit der Datei.</summary>
    public LogcatParser() : this(DateTime.Now) { }

    /// <param name="reference">
    /// Zeitpunkt, gegen den das fehlende Jahr aufgelöst wird. Als Parameter, damit die Regel
    /// prüfbar ist, ohne die Systemuhr zu stellen.
    /// <para>
    /// Der Tag Kulanz ist kein Sicherheitsabstand, sondern behebt einen echten Fehler: der
    /// Referenzzeitpunkt ist die Änderungszeit der Datei, also die Uhr des PCs, während die
    /// Zeitstempel von der RTC des Telefons stammen. Beide gehen auseinander.
    /// samples/real-S20fe-logcat.log endet 811 ms nach seiner eigenen mtime — ohne Kulanz
    /// rutschten dessen letzte zehn Zeilen ins Vorjahr und sortierten sich zwölf Monate vor
    /// den Rest der Datei. Ein Eintrag bis zu einem Tag in der Zukunft ist Uhrenversatz;
    /// ein echter Eintrag von vor elf Monaten wäre die weit unwahrscheinlichere Erklärung.
    /// </para>
    /// </param>
    public LogcatParser(DateTime reference) => _reference = reference.AddDays(1);

    /// <summary>
    /// <c>File.GetLastWriteTime</c> wirft nicht, wenn die Datei fehlt oder unlesbar ist — es
    /// liefert still den Sentinel 1601-01-01. Ohne diese Prüfung bekäme jeder Eintrag der
    /// Datei ein Jahr um 1600, ohne dass irgendwo ein Fehler auftaucht. Nachgemessen am
    /// 11.08.2026 unter .NET 8: weder eine fehlende noch eine exklusiv gesperrte Datei löst
    /// eine Exception aus.
    /// </summary>
    public ILogParser ForFile(string filePath)
    {
        var stamp = File.GetLastWriteTime(filePath);
        return stamp.Year < 1900 ? this : new LogcatParser(stamp);
    }

    /// <summary>
    /// Baut den UTC-Tick-Wert aus den Feldern einer Logcat-Zeile. Logcat schreibt MM-TT ohne
    /// Jahr; ein Datum, das nach dem Referenzzeitpunkt läge, kann nur aus dessen Vorjahr
    /// stammen — sonst käme der Eintrag aus der Zukunft.
    /// <para>
    /// Die Regel ist bewusst zustandslos: <c>SliceIndexer</c> parst die Blöcke einer Datei
    /// parallel, ein mitlaufender Jahreszähler wäre nichtdeterministisch. Sie erzwingt auch
    /// keine Monotonie — ein Dump aus <c>logcat -b all</c> enthält mehrere Puffer mit je
    /// eigener Zeitachse, und <c>LogStore.RebuildOrder</c> sortiert das bereits.
    /// </para>
    /// </summary>
    internal bool TryBuildTicks(int mo, int d, int h, int mi, int se, int ms, out long ticks)
    {
        ticks = 0;
        if (mo < 1 || mo > 12 || d < 1 || h > 23 || mi > 59 || se > 59) return false;

        int year = _reference.Year;
        if (d <= DateTime.DaysInMonth(year, mo))
        {
            if (new DateTime(year, mo, d, h, mi, se, ms) > _reference) year--;
        }
        else year--;      // 29.02. in einem Nicht-Schaltjahr: nur das Vorjahr kommt in Frage

        if (d > DateTime.DaysInMonth(year, mo)) return false;

        // Ein Zeitstempel ohne Zonenangabe ist Lokalzeit; siehe UniversalTextLogParser.cs:159-166.
        ticks = DateTime.SpecifyKind(new DateTime(year, mo, d, h, mi, se, ms), DateTimeKind.Local)
                        .ToUniversalTime().Ticks;
        return true;
    }

    // ════ Span path ═══════════════════════════════════════════════════════
    // Ohne Regex. Eine Zeile ist ein Record, deshalb genuegt die Default-Implementierung
    // von FindRecordBoundary (ILogRecordSink.cs:62-68) — kein Override noetig.

    public bool TryDetect(ReadOnlySpan<byte> head)
    {
        int pos = 0, seen = 0;
        while (pos < head.Length && seen < 20)
        {
            int nl   = head[pos..].IndexOf((byte)'\n');
            int end  = nl < 0 ? head.Length : pos + nl;
            int trim = end > pos && head[end - 1] == (byte)'\r' ? end - 1 : end;

            var line = head[pos..trim];
            if (line.Length > 0)
            {
                seen++;
                if (Shape(line, 0, "dd-dd dd:dd:dd.ddd")) return true;
                if (IsBriefStart(line)) return true;
            }

            if (nl < 0) break;
            pos = end + 1;
        }
        return false;
    }

    public void ParseBlock(ReadOnlySpan<byte> block, long blockOffset, int firstLineNumber,
                           ILogRecordSink sink)
    {
        int pos  = 0;
        int line = firstLineNumber;

        while (pos < block.Length)
        {
            int nl      = block[pos..].IndexOf((byte)'\n');
            int lineEnd = nl < 0 ? block.Length : pos + nl;
            int trimEnd = lineEnd > pos && block[lineEnd - 1] == (byte)'\r' ? lineEnd - 1 : lineEnd;

            if (trimEnd > pos)
                EmitLine(block[pos..trimEnd], pos, blockOffset, line, sink);

            pos = lineEnd + 1;
            line++;
        }
    }

    private void EmitLine(ReadOnlySpan<byte> s, int start, long blockOffset, int line,
                          ILogRecordSink sink)
    {
        // Vorbelegung ist die unerkannte Zeile: voller Rohtext als Message, Level Unknown.
        // Erkennt eines der Formate, ueberschreiben TryThreadtime/TryBrief die Felder.
        var rec = new LogRecord
        {
            RawPosition       = blockOffset + start,
            RawLength         = s.Length,
            LineNumber        = line,
            TimestampUtcTicks = LogRecord.NoTimestamp,
            Level             = (byte)LogLevel.Unknown,
        };
        SetMessage(ref rec, 0, s.Length);

        if (!TryThreadtime(s, ref rec, sink)) TryBrief(s, ref rec, sink);

        sink.Add(in rec);
    }

    private bool TryThreadtime(ReadOnlySpan<byte> s, ref LogRecord rec, ILogRecordSink sink)
    {
        if (!Shape(s, 0, "dd-dd dd:dd:dd.ddd")) return false;
        if (!TryBuildTicks(Num(s, 0, 2), Num(s, 3, 2), Num(s, 6, 2),
                           Num(s, 9, 2), Num(s, 12, 2), Num(s, 15, 3), out long ticks))
            return false;

        int i = 18;
        if (!TryReadNumber(s, ref i, out int pidStart, out int pidLen)) return false;
        if (!TryReadNumber(s, ref i, out int tidStart, out int tidLen)) return false;

        while (i < s.Length && s[i] == (byte)' ') i++;
        if (i >= s.Length) return false;

        var level = MapLevel((char)s[i]);
        if (level == LogLevel.Unknown) return false;
        i++;
        if (i >= s.Length || s[i] != (byte)' ') return false;   // Level ist genau ein Zeichen
        while (i < s.Length && s[i] == (byte)' ') i++;

        int tagStart = i;
        int sep      = FindTagSeparator(s, i);
        if (sep < 0) return false;

        int tagEnd = sep;
        while (tagEnd > tagStart && (s[tagEnd - 1] == (byte)' ' || s[tagEnd - 1] == (byte)'\t'))
            tagEnd--;
        if (tagEnd == tagStart) return false;

        int msgStart = sep + 1;
        while (msgStart < s.Length && s[msgStart] == (byte)' ') msgStart++;

        rec.TimestampUtcTicks = ticks;
        rec.Level      = (byte)level;
        rec.CategoryId = sink.Intern(s[tagStart..tagEnd]);
        rec.ThreadId   = sink.Intern(s.Slice(tidStart, tidLen));
        rec.SourceId   = sink.Intern(s.Slice(pidStart, pidLen));   // LogRecord hat kein PID-Feld
        SetMessage(ref rec, msgStart, s.Length - msgStart);
        return true;
    }

    /// <summary>
    /// Logcats Formatstring ist <c>"%-8s: %s"</c>: der Tag endet am ersten Doppelpunkt, auf den
    /// ein Leerzeichen oder das Zeilenende folgt. Am schlicht ersten Doppelpunkt zu trennen wäre
    /// falsch — Tags wie <c>SDHMS:BatteryStatsDBProvider</c> tragen selbst welche, und genau die
    /// hat die alte Regex zu <c>SDHMS</c> verstümmelt (1.514 Zeilen im Referenzdump).
    /// </summary>
    private static int FindTagSeparator(ReadOnlySpan<byte> s, int from)
    {
        for (int i = from; i < s.Length; i++)
            if (s[i] == (byte)':' && (i + 1 == s.Length || s[i + 1] == (byte)' ')) return i;
        return -1;
    }

    private static bool TryReadNumber(ReadOnlySpan<byte> s, ref int i, out int start, out int len)
    {
        while (i < s.Length && s[i] == (byte)' ') i++;
        start = i;
        while (i < s.Length && IsDigit(s[i])) i++;
        len = i - start;
        return len > 0;
    }

    private static void SetMessage(ref LogRecord rec, int startRel, int length)
    {
        if (startRel > ushort.MaxValue) { rec.MsgStart = 0; rec.MsgLength = 0; return; }
        rec.MsgStart = (ushort)startRel;
        if (length > ushort.MaxValue)
        {
            rec.MsgLength = ushort.MaxValue;
            rec.Flags    |= (byte)LogRecordFlags.LongMessage;
        }
        else rec.MsgLength = (ushort)length;
    }

    /// <summary>Musterzeichen: 'd' = Ziffer, alles andere = genau dieses Byte.</summary>
    private static bool Shape(ReadOnlySpan<byte> s, int at, string pattern)
    {
        if (at < 0 || at + pattern.Length > s.Length) return false;
        for (int k = 0; k < pattern.Length; k++)
        {
            byte b = s[at + k];
            if (pattern[k] == 'd') { if (!IsDigit(b)) return false; }
            else if (b != (byte)pattern[k]) return false;
        }
        return true;
    }

    private static int Num(ReadOnlySpan<byte> s, int at, int len)
    {
        int v = 0;
        for (int k = 0; k < len; k++) v = v * 10 + (s[at + k] - (byte)'0');
        return v;
    }

    private static bool IsDigit(byte b) => b >= (byte)'0' && b <= (byte)'9';

    /// <summary>Billiger Vorabtest für <c>L/Tag(PID): msg</c>, ohne die Zeile zu zerlegen.</summary>
    private static bool IsBriefStart(ReadOnlySpan<byte> s)
        => s.Length > 3 && s[1] == (byte)'/' &&
           MapLevel((char)s[0]) != LogLevel.Unknown && s.IndexOf((byte)'(') > 1;

    /// <summary>Kurzformat <c>L/Tag(PID): msg</c>. Trägt keinen Zeitstempel.</summary>
    private static bool TryBrief(ReadOnlySpan<byte> s, ref LogRecord rec, ILogRecordSink sink)
    {
        if (s.Length < 4 || s[1] != (byte)'/') return false;

        var level = MapLevel((char)s[0]);
        if (level == LogLevel.Unknown) return false;

        int paren = s.IndexOf((byte)'(');
        if (paren < 3) return false;

        int tagEnd = paren;
        while (tagEnd > 2 && (s[tagEnd - 1] == (byte)' ' || s[tagEnd - 1] == (byte)'\t')) tagEnd--;
        if (tagEnd <= 2) return false;

        int i = paren + 1;
        while (i < s.Length && s[i] == (byte)' ') i++;
        int pidStart = i;
        while (i < s.Length && IsDigit(s[i])) i++;
        int pidLen = i - pidStart;

        if (pidLen == 0 || i >= s.Length || s[i] != (byte)')') return false;
        i++;
        if (i >= s.Length || s[i] != (byte)':') return false;
        i++;
        while (i < s.Length && s[i] == (byte)' ') i++;

        rec.Level      = (byte)level;
        rec.CategoryId = sink.Intern(s[2..tagEnd]);
        rec.SourceId   = sink.Intern(s.Slice(pidStart, pidLen));
        SetMessage(ref rec, i, s.Length - i);
        return true;
    }

    public string Name => "Android Logcat";
    public string Description => "Android logcat output (threadtime and brief formats). "
        + "Useful for diagnosing Bluetooth HID device issues from the Android side.";
    public IEnumerable<string> SupportedExtensions => new[] { ".log", ".txt", ".logcat" };
    public int Priority => 600;

    // threadtime: MM-DD HH:mm:ss.mmm  PID  TID LEVEL Tag  : Message
    private static readonly Regex ThreadtimePattern = new(
        @"^(?<month>\d{2})-(?<day>\d{2})\s+(?<time>\d{2}:\d{2}:\d{2}\.\d{3})\s+(?<pid>\d+)\s+(?<tid>\d+)\s+(?<level>[VDIWEFS])\s+(?<tag>[^\s:][^:]*?)\s*:\s*(?<msg>.*)$",
        RegexOptions.Compiled);

    // brief: LEVEL/Tag(PID): Message
    private static readonly Regex BriefPattern = new(
        @"^(?<level>[VDIWEFS])/(?<tag>[^\(]+?)\s*\((?<pid>\s*\d+)\):\s*(?<msg>.*)$",
        RegexOptions.Compiled);

    public bool CanParse(string[] firstLines)
        => firstLines.Any(l => ThreadtimePattern.IsMatch(l) || BriefPattern.IsMatch(l));

    public IEnumerable<LogEntry> Parse(IEnumerable<string> lines, string sourceFile)
    {
        long id = 0;
        int lineNum = 0;

        foreach (var line in lines)
        {
            lineNum++;
            if (string.IsNullOrWhiteSpace(line)) continue;

            var m = ThreadtimePattern.Match(line);
            if (m.Success)
            {
                var g  = m.Groups;
                var ts = TryBuildTicks(
                             int.Parse(g["month"].Value), int.Parse(g["day"].Value),
                             int.Parse(g["time"].Value[..2]), int.Parse(g["time"].Value[3..5]),
                             int.Parse(g["time"].Value[6..8]), int.Parse(g["time"].Value[9..12]),
                             out long ticks)
                         ? new DateTime(ticks, DateTimeKind.Utc).ToLocalTime()
                         : (DateTime?)null;
                yield return new LogEntry
                {
                    Id = id++, LineNumber = lineNum, SourceFile = sourceFile, RawLine = line,
                    Timestamp = ts,
                    Level     = MapLevel(m.Groups["level"].Value[0]),
                    Message   = m.Groups["msg"].Value,
                    Category  = m.Groups["tag"].Value.Trim(),
                    ProcessId = m.Groups["pid"].Value,
                    ThreadId  = m.Groups["tid"].Value,
                };
                continue;
            }

            m = BriefPattern.Match(line);
            if (m.Success)
            {
                yield return new LogEntry
                {
                    Id = id++, LineNumber = lineNum, SourceFile = sourceFile, RawLine = line,
                    Level     = MapLevel(m.Groups["level"].Value[0]),
                    Message   = m.Groups["msg"].Value,
                    Category  = m.Groups["tag"].Value.Trim(),
                    ProcessId = m.Groups["pid"].Value.Trim(),
                };
                continue;
            }

            yield return new LogEntry
            {
                Id = id++, LineNumber = lineNum, SourceFile = sourceFile, RawLine = line,
                Message = line,
            };
        }
    }

    public static LogLevel MapLevel(char c) => c switch
    {
        'V' => LogLevel.Trace,
        'D' => LogLevel.Debug,
        'I' => LogLevel.Info,
        'W' => LogLevel.Warning,
        'E' => LogLevel.Error,
        'F' or 'S' => LogLevel.Critical,
        _ => LogLevel.Unknown
    };
}
