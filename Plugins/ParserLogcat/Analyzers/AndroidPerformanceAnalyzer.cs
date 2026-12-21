using System.Text;
using LumeLite.Core.Analyzers;
using LumeLite.Core.Models;
using LumeLite.Core.Storage;

namespace LumeLite.Plugins.Analyzers;

/// <summary>
/// Ruckler, blockierende Aufrufe und Speicherdruck.
/// <para>
/// Der Ruckler-Z├ñhler liest die Framezahl aus der Meldung aus, statt nur zu z├ñhlen: zwanzig
/// Aussetzer von zwei Frames sind etwas anderes als ein einzelner von 149.
/// </para>
/// </summary>
public sealed class AndroidPerformanceAnalyzer : AndroidAnalyzerBase
{
    public override string Name => "Android Performance";

    private static readonly AsciiPattern SkippedMarker = new(Encoding.UTF8.GetBytes("Skipped "));
    private static readonly AsciiPattern FramesMarker  = new(Encoding.UTF8.GetBytes(" frames"));
    private static readonly AsciiPattern TimingMarker  = new(Encoding.UTF8.GetBytes(": +"));

    private readonly SignalCounter _jank      = new("Rendering Jank", "Skipped ");
    private readonly SignalCounter _slow      = new("Blocking Calls",
                                                    "Slow operation", "Slow dispatch", "Slow delivery");
    private readonly SignalCounter _strict    = new("StrictMode Violations", "StrictMode policy violation");
    private readonly SignalCounter _gc        = new("GC Pressure", "GC freed");
    private readonly SignalCounter _trim      = new("Memory Warnings", "onTrimMemory");
    private readonly SignalCounter _coldStart = new("Cold Starts", "Displayed ");

    private int _worstJank;

    /// <summary>Nur zur Umrechnung in Millisekunden f├╝r den Beschreibungstext.</summary>
    private const int AssumedFramesPerSecond = 60;

    public override void OnRecord(in LogRecord rec, ReadOnlySpan<byte> raw,
                                  ReadOnlySpan<byte> message, LogScanContext ctx, int orderIndex)
    {
        if (!IsAndroid(ctx, orderIndex)) return;
        long id = ctx.RowRefAt(orderIndex);

        if (_jank.TryHit(raw) && FramesMarker.ContainsIn(raw))
        {
            int frames = ParseSkippedFrames(raw);
            if (frames > 0)
            {
                if (frames > _worstJank) _worstJank = frames;
                _jank.Record(in rec, id);
            }
        }

        if (_slow.TryHit(raw))   _slow.Record(in rec, id);
        if (_strict.TryHit(raw)) _strict.Record(in rec, id);
        if (_gc.TryHit(raw))     _gc.Record(in rec, id);
        if (_trim.TryHit(raw))   _trim.Record(in rec, id);

        // "Displayed" allein steht auch in gewoehnlichen Fenstermeldungen; erst die Zeitangabe
        // ": +237ms" macht daraus eine Startmessung.
        if (_coldStart.TryHit(raw) && TimingMarker.ContainsIn(raw))
            _coldStart.Record(in rec, id);
    }

    /// <summary>
    /// Die Zahl hinter ÔÇ×Skipped ". Byteweise, ohne Zwischenstring ÔÇö die Meldung kommt in einem
    /// Log mit Millionen Zeilen vor. Gibt 0 zur├╝ck, wenn dort keine plausible Zahl steht.
    /// </summary>
    private static int ParseSkippedFrames(ReadOnlySpan<byte> raw)
    {
        int at = SkippedMarker.IndexIn(raw);
        if (at < 0) return 0;

        int i = at + SkippedMarker.Lower.Length;
        int value = 0, digits = 0;
        while (i < raw.Length && raw[i] >= (byte)'0' && raw[i] <= (byte)'9')
        {
            value = value * 10 + (raw[i] - (byte)'0');
            i++; digits++;
            if (digits > 7) return 0;      // unplausibel, lieber nichts melden
        }
        return digits == 0 ? 0 : value;
    }

    public override IEnumerable<AnalysisResult> Finish()
    {
        if (_jank.Any)
            yield return Finding("Rendering Jank",
                $"Worst stutter: {_worstJank} frames, about " +
                $"{_worstJank * 1000 / AssumedFramesPerSecond} ms without a new frame.",
                "Move work off the main thread; check layout and bitmap costs.",
                LogLevel.Warning, _jank);

        if (_slow.Any)
            yield return Finding("Blocking Calls",
                "The system reported calls that took far too long.",
                "The operation names in the linked lines show which service is waiting.",
                LogLevel.Warning, _slow);

        if (_strict.Any)
            yield return Finding("StrictMode Violations",
                "Disk or network access on the main thread.",
                "Move these accesses to a background thread.",
                LogLevel.Info, _strict);

        if (_gc.Any)
            yield return Finding("GC Pressure",
                "Frequent garbage collections indicate high allocation rates.",
                "Avoid allocations in loops and while drawing.",
                LogLevel.Info, _gc);

        if (_trim.Any)
            yield return Finding("Memory Warnings",
                "The system asked apps to release memory.",
                "Make caches respond to onTrimMemory.",
                LogLevel.Info, _trim);

        if (_coldStart.Any)
            yield return Finding("Cold Starts",
                "Launch times measured by the system itself.",
                "The times are in the linked lines; outliers are worth a look.",
                LogLevel.Info, _coldStart);
    }
}
