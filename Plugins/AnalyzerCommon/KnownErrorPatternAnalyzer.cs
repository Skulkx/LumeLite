// Ported from the legacy viewer 1.44; auf Record-Ebene gehoben in Etappe 2 (2026-08-11).

using System.Text;
using System.Text.RegularExpressions;
using LumeLite.Core.Interfaces;
using LumeLite.Core.Models;
using LumeLite.Core.Storage;

namespace LumeLite.Plugins.Analyzers;

/// <summary>
/// Erkennt bekannte Fehlermuster und schlägt Behebungen vor.
/// <para>
/// Statt zehn Regex-Muster über zwei Felder aller Einträge laufen zu lassen, prüft ein
/// Byte-Vorfilter je Muster, ob überhaupt eines seiner Literale in der Rohzeile steht; erst
/// dann entscheidet die kompilierte Regex auf dem dekodierten String.
/// </para>
/// <para>
/// <b>Regel für die Literale:</b> Jede Alternative eines Musters muss von mindestens einem
/// Literal abgedeckt sein, und ein Literal darf nur aus Zeichen bestehen, die in dieser
/// Alternative unausweichlich und zusammenhängend vorkommen. Alles, was ein <c>\s</c>, ein
/// <c>?</c> oder eine Gruppe überspannt, scheidet aus — <c>timed?\s*out</c> trifft auch
/// „time  out", deshalb steht dort nur „time". Der Vorfilter darf zu viel durchlassen, aber
/// niemals einen Treffer verschlucken; <c>EveryAlternativeSurvivesTheByteFilter</c> nagelt das fest.
/// </para>
/// </summary>
public sealed class KnownErrorPatternAnalyzer : IGenericRecordAnalyzer
{
    public string Name => "Known Error Patterns";

    private sealed record KnownPattern(
        string Name, string[] Literals, Regex Pattern,
        string Description, string SuggestedFix, LogLevel Severity)
    {
        public AsciiPattern[] Needles { get; } =
            Literals.Select(l => new AsciiPattern(Encoding.UTF8.GetBytes(l))).ToArray();
    }

    private static readonly List<KnownPattern> KnownPatterns =
    [
        new("Out of Memory",
            ["memory"],
            new Regex(@"out\s+of\s+memory|OutOfMemoryException|cannot\s+allocate\s+memory", RegexOptions.IgnoreCase | RegexOptions.Compiled),
            "Memory exhaustion detected",
            "Check heap usage, increase JVM/process memory limits, look for memory leaks. Tools: Task Manager, dotMemory, Valgrind.",
            LogLevel.Critical),

        new("Disk Full",
            ["space", "disk", "enospc"],
            new Regex(@"no\s+space\s+left|disk\s+full|ENOSPC|not\s+enough\s+disk\s+space", RegexOptions.IgnoreCase | RegexOptions.Compiled),
            "Disk space exhaustion",
            "Free up disk space. Check largest directories with 'du -sh /*'. Consider log rotation (logrotate). Expand volume if needed.",
            LogLevel.Critical),

        new("Connection Refused",
            ["refused", "peer"],
            new Regex(@"connection\s+refused|ECONNREFUSED|Connection\s+reset\s+by\s+peer", RegexOptions.IgnoreCase | RegexOptions.Compiled),
            "Network connection rejected",
            "Verify the target service is running. Check firewall rules. Confirm correct hostname/port in configuration.",
            LogLevel.Error),

        new("Authentication Failure",
            ["fail", "credentials", "denied", "password"],
            new Regex(@"authentication\s+fail|invalid\s+credentials|access\s+denied|logon\s+failure|incorrect\s+password", RegexOptions.IgnoreCase | RegexOptions.Compiled),
            "Authentication or authorization failure",
            "Check credentials/certificates. Verify user account is not locked. Review permissions and ACLs.",
            LogLevel.Warning),

        // Nur "time": timed?\s*out deckt auch "time  out" und "time\tout" ab, ein laengeres
        // Literal wuerde genau diese Schreibweisen verschlucken.
        new("Timeout",
            ["time"],
            new Regex(@"timed?\s*out|timeout|operation\s+timed?\s+out|request\s+timeout", RegexOptions.IgnoreCase | RegexOptions.Compiled),
            "Operation timeout detected",
            "Check network latency and service response times. Increase timeout thresholds if appropriate. Investigate underlying service performance.",
            LogLevel.Warning),

        new("NullPointerException",
            ["null", "object"],
            new Regex(@"NullPointerException|NullReferenceException|null\s+pointer|object\s+reference\s+not\s+set", RegexOptions.IgnoreCase | RegexOptions.Compiled),
            "Null reference/pointer exception",
            "A variable was used before being initialized. Enable crash dumps and review stack traces. Add null checks in calling code.",
            LogLevel.Error),

        new("SSL/TLS Error",
            ["ssl", "tls", "cert"],
            new Regex(@"SSL\s+error|TLS\s+handshake|certificate\s+verify\s+fail|self[\s-]signed\s+cert|SSL_ERROR", RegexOptions.IgnoreCase | RegexOptions.Compiled),
            "SSL/TLS certificate or handshake failure",
            "Check certificate validity and expiry date. Ensure CA chain is trusted. Verify TLS version compatibility between client and server.",
            LogLevel.Error),

        new("Database Connection",
            ["database", "sql"],
            new Regex(@"cannot\s+connect\s+to\s+(the\s+)?database|database\s+connection\s+fail|SQL\s+Server\s+does\s+not\s+exist|unable\s+to\s+open\s+database", RegexOptions.IgnoreCase | RegexOptions.Compiled),
            "Database connectivity failure",
            "Verify database server is running. Check connection string. Confirm network connectivity to DB host. Review SQL Server/MySQL/PostgreSQL error logs.",
            LogLevel.Error),

        new("Permission Denied",
            ["denied", "eperm", "eacces", "privileges"],
            new Regex(@"permission\s+denied|access\s+is\s+denied|EPERM|EACCES|insufficient\s+privileges", RegexOptions.IgnoreCase | RegexOptions.Compiled),
            "File system or resource permission denied",
            "Check file/directory permissions (ls -la / icacls). Run process with appropriate user context. Review SELinux/AppArmor policies.",
            LogLevel.Error),

        new("Crash / Segfault",
            ["segmentation", "sigsegv", "dumped", "fatal", "crash"],
            new Regex(@"segmentation\s+fault|SIGSEGV|core\s+dumped|fatal\s+signal|process\s+crash", RegexOptions.IgnoreCase | RegexOptions.Compiled),
            "Process crash or segmentation fault",
            "Collect core dump for analysis (gdb). Check for buffer overflows or memory corruption. Update to latest stable version.",
            LogLevel.Critical),
    ];

    /// <summary>Wie viele Treffer je Befund verlinkt werden; gezählt wird ungedeckelt weiter.</summary>
    private const int MaxRelatedIds = 50;

    private sealed class Hits
    {
        public int Count;
        public bool HasFirst;
        public DateTime? FirstTimestamp;
        public int FirstLineNumber;
        public readonly List<long> Ids = new();
    }

    private readonly Hits[] _hits =
        Enumerable.Range(0, KnownPatterns.Count).Select(_ => new Hits()).ToArray();

    public void OnRecord(in LogRecord rec, ReadOnlySpan<byte> raw, ReadOnlySpan<byte> message,
                         LogScanContext ctx, int orderIndex)
    {
        bool overflow = ((LogRecordFlags)rec.Flags & LogRecordFlags.MsgInOverflow) != 0;

        string? rawText = null;
        string? msgText = null;

        for (int p = 0; p < KnownPatterns.Count; p++)
        {
            var kp = KnownPatterns[p];

            bool hit = false;
            if (ContainsAny(raw, kp.Needles))
            {
                rawText ??= ctx.RawString(orderIndex);
                hit = kp.Pattern.IsMatch(rawText);
            }

            // Nur wenn die Meldung KEIN Ausschnitt der Rohbytes ist, kann sie einen Treffer
            // tragen, den die Rohzeile nicht hat — sonst ist die Rohzeile die Obermenge.
            if (!hit && overflow)
            {
                msgText ??= ctx.MessageString(orderIndex);
                hit = kp.Pattern.IsMatch(msgText);
            }

            if (!hit) continue;

            var h = _hits[p];
            h.Count++;
            if (!h.HasFirst)
            {
                h.HasFirst = true;
                h.FirstTimestamp = rec.HasTimestamp
                    ? new DateTime(rec.TimestampUtcTicks, DateTimeKind.Utc).ToLocalTime()
                    : null;
                h.FirstLineNumber = rec.LineNumber;
            }
            if (h.Ids.Count < MaxRelatedIds) h.Ids.Add(ctx.RowRefAt(orderIndex));
        }
    }

    private static bool ContainsAny(ReadOnlySpan<byte> haystack, AsciiPattern[] needles)
    {
        for (int i = 0; i < needles.Length; i++)
            if (needles[i].ContainsIn(haystack)) return true;
        return false;
    }

    public IEnumerable<AnalysisResult> Finish()
    {
        for (int p = 0; p < KnownPatterns.Count; p++)
        {
            var h = _hits[p];
            if (h.Count == 0) continue;

            var kp = KnownPatterns[p];
            yield return new AnalysisResult
            {
                AnalyzerName = Name,
                Title        = $"{kp.Name} ({h.Count}x)",
                Description  = $"{kp.Description}. First occurrence: " +
                               (h.FirstTimestamp?.ToString("HH:mm:ss") ?? $"line {h.FirstLineNumber}"),
                SuggestedFix = kp.SuggestedFix,
                Severity     = kp.Severity,
                RelatedEntryIds = h.Ids,
            };
        }
    }
}
