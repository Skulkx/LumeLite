// Ported from the legacy viewer 1.44; auf Record-Ebene gehoben in Etappe 2 (2026-08-11).

using System.Text.RegularExpressions;
using LumeLite.Core.Interfaces;
using LumeLite.Core.Models;
using LumeLite.Core.Storage;

namespace LumeLite.Plugins.Analyzers;

/// <summary>
/// Findet Meldungen, die auffällig oft wiederkehren (Log-Stürme, Fehlerschleifen).
/// <para>
/// Die Normalisierung läuft weiterhin auf Strings, aber ausschliesslich auf Einträgen ab
/// Level Warning — also auf derselben Teilmenge, die eine Byte-Variante berührt hätte. Der
/// Gewinn dieser Etappe steckt darin, dass für die übrigen Einträge gar kein
/// <see cref="LogEntry"/> mehr entsteht. Die vier Ausdrücke sind jetzt statisch kompiliert
/// statt bei jedem Aufruf über den Regex-Cache zu gehen.
/// </para>
/// </summary>
public sealed class RepeatedMessageAnalyzer : IGenericRecordAnalyzer
{
    public string Name => "Repeated Message Detection";

    private const int    ThresholdCount   = 10;
    private const double ThresholdPercent = 0.05;
    private const int    WindowSeconds    = 60;
    private const int    BurstThreshold   = 20;
    private const int    MaxRelatedIds    = 50;

    private static readonly Regex GuidRegex = new(
        @"\b[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\b",
        RegexOptions.Compiled);
    private static readonly Regex NumberRegex      = new(@"\b\d+\b",           RegexOptions.Compiled);
    private static readonly Regex WindowsPathRegex = new(@"[a-zA-Z]:\\[^\s]+", RegexOptions.Compiled);
    private static readonly Regex UnixPathRegex    = new(@"/[^\s]+",           RegexOptions.Compiled);

    private sealed class Group
    {
        public int Count;
        public int FirstOrderIndex;
        public readonly List<long> Ids = new();
    }

    private readonly Dictionary<string, Group> _groups = new(StringComparer.Ordinal);

    /// <summary>Reihenfolge des ersten Auftretens — die Gleichstandsregel hängt daran.</summary>
    private readonly List<Group> _groupOrder = new();

    private readonly List<(long LocalTicks, long Id)> _timed = new();

    private int _total;
    private LogScanContext? _ctx;

    public void OnRecord(in LogRecord rec, ReadOnlySpan<byte> raw, ReadOnlySpan<byte> message,
                         LogScanContext ctx, int orderIndex)
    {
        _ctx = ctx;
        _total++;

        var level = (LogLevel)rec.Level;
        if (level is not (LogLevel.Error or LogLevel.Warning or LogLevel.Critical)) return;

        string key = NormalizeMessage(ctx.MessageString(orderIndex));
        if (!_groups.TryGetValue(key, out var g))
        {
            _groups[key] = g = new Group { FirstOrderIndex = orderIndex };
            _groupOrder.Add(g);
        }
        g.Count++;
        if (g.Ids.Count < MaxRelatedIds) g.Ids.Add(ctx.RowRefAt(orderIndex));

        if (rec.HasTimestamp)
            _timed.Add((new DateTime(rec.TimestampUtcTicks, DateTimeKind.Utc).ToLocalTime().Ticks,
                        ctx.RowRefAt(orderIndex)));
    }

    public IEnumerable<AnalysisResult> Finish()
    {
        if (_ctx is null || _groupOrder.Count == 0) yield break;

        // _groupOrder ist die Reihenfolge des ersten Auftretens; OrderByDescending ist stabil,
        // Gleichstand geht also an die zuerst gesehene Gruppe — wie beim alten GroupBy.
        var top = _groupOrder
            .Where(g => g.Count >= ThresholdCount || (double)g.Count / _total >= ThresholdPercent)
            .OrderByDescending(g => g.Count)
            .Take(5);

        foreach (var g in top)
        {
            var sample = _ctx.Materialize(g.FirstOrderIndex);
            yield return new AnalysisResult
            {
                AnalyzerName = Name,
                Title        = $"Repeated {sample.Level}: {Truncate(sample.Message, 60)} ({g.Count}x)",
                Description  = $"This message appears {g.Count} times ({(double)g.Count / _total:P1} of all entries). " +
                               "This may indicate a loop or recurring error condition.",
                SuggestedFix = "Investigate the root cause of this recurring message. " +
                               "Check if this is expected behavior or a feedback loop. " +
                               "Consider adding circuit-breaker logic or rate limiting to the logging.",
                Severity     = sample.Level,
                RelatedEntryIds = g.Ids,
            };
        }

        if (_timed.Count > BurstThreshold)
        {
            var burst = DetectBurst();
            if (burst != null) yield return burst;
        }
    }

    /// <summary>
    /// Erstes 60-Sekunden-Fenster mit mindestens 20 Fehlern. Zwei Zeiger statt des alten
    /// <c>Skip(i).TakeWhile(...)</c>: die Fenstergrenze wächst monoton mit i, der rechte Zeiger
    /// muss also nie zurück.
    /// </summary>
    private AnalysisResult? DetectBurst()
    {
        long window = TimeSpan.TicksPerSecond * WindowSeconds;
        int  j      = 0;

        for (int i = 0; i < _timed.Count - BurstThreshold; i++)
        {
            if (j < i) j = i;
            long end = _timed[i].LocalTicks + window;
            while (j < _timed.Count && _timed[j].LocalTicks <= end) j++;

            int inWindow = j - i;
            if (inWindow < BurstThreshold) continue;

            var start = new DateTime(_timed[i].LocalTicks);
            return new AnalysisResult
            {
                AnalyzerName = Name,
                Title        = $"Error burst: {inWindow} errors in {WindowSeconds}s",
                Description  = $"Error storm starting at {start:HH:mm:ss}. " +
                               $"{inWindow} errors within {WindowSeconds} seconds.",
                SuggestedFix = "Check what event triggered the error cascade at this timestamp. " +
                               "Review system events, deployments, or scheduled tasks around this time.",
                Severity     = LogLevel.Critical,
                RelatedEntryIds = _timed.GetRange(i, Math.Min(inWindow, MaxRelatedIds))
                                        .Select(t => t.Id).ToList(),
            };
        }
        return null;
    }

    private static string NormalizeMessage(string msg)
    {
        var normalized = GuidRegex.Replace(msg, "<GUID>");
        normalized = NumberRegex.Replace(normalized, "<N>");
        normalized = WindowsPathRegex.Replace(normalized, "<PATH>");
        normalized = UnixPathRegex.Replace(normalized, "<PATH>");
        return normalized.Trim().ToLowerInvariant();
    }

    private static string Truncate(string msg, int maxLen) =>
        msg.Length <= maxLen ? msg : msg[..maxLen] + "…";
}
