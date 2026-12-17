using System.Text;
using LumeLite.Core.Models;
using LumeLite.Core.Storage;

namespace LumeLite.Core.Analyzers;

/// <summary>
/// Ruckler, blockierende Aufrufe und Speicherdruck.
/// <para>
/// Der Ruckler-Zähler liest die Framezahl aus der Meldung aus, statt nur zu zählen: zwanzig
/// Aussetzer von zwei Frames sind etwas anderes als ein einzelner von 149.
/// </para>
/// </summary>
public sealed class AndroidPerformanceAnalyzer : AndroidAnalyzerBase
{
    public override string Name => "Android-Performance";

    private static readonly AsciiPattern SkippedMarker = new(Encoding.UTF8.GetBytes("Skipped "));
    private static readonly AsciiPattern FramesMarker  = new(Encoding.UTF8.GetBytes(" frames"));
    private static readonly AsciiPattern TimingMarker  = new(Encoding.UTF8.GetBytes(": +"));

    private readonly SignalCounter _jank      = new("Ruckler beim Zeichnen", "Skipped ");
    private readonly SignalCounter _slow      = new("Blockierende Aufrufe",
                                                    "Slow operation", "Slow dispatch", "Slow delivery");
    private readonly SignalCounter _strict    = new("StrictMode-Verstoesse", "StrictMode policy violation");
    private readonly SignalCounter _gc        = new("GC-Druck", "GC freed");
    private readonly SignalCounter _trim      = new("Speicherwarnungen", "onTrimMemory");
    private readonly SignalCounter _coldStart = new("Kaltstarts", "Displayed ");

    private int _worstJank;

    /// <summary>Nur zur Umrechnung in Millisekunden für den Beschreibungstext.</summary>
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
    /// Die Zahl hinter „Skipped ". Byteweise, ohne Zwischenstring — die Meldung kommt in einem
    /// Log mit Millionen Zeilen vor. Gibt 0 zurück, wenn dort keine plausible Zahl steht.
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
            yield return Finding("Ruckler beim Zeichnen",
                $"Schlimmster Aussetzer {_worstJank} Frames, rund " +
                $"{_worstJank * 1000 / AssumedFramesPerSecond} ms ohne neues Bild.",
                "Arbeit aus dem Hauptthread nehmen; Layout- und Bitmap-Kosten pruefen.",
                LogLevel.Warning, _jank);

        if (_slow.Any)
            yield return Finding("Blockierende Aufrufe",
                "Das System hat Aufrufe gemeldet, die deutlich zu lange gedauert haben.",
                "Die genannten Operationen in den Zeilen selbst zeigen, welcher Dienst wartet.",
                LogLevel.Warning, _slow);

        if (_strict.Any)
            yield return Finding("StrictMode-Verstoesse",
                "Zugriffe auf Datentraeger oder Netz im Hauptthread.",
                "Diese Zugriffe in einen Hintergrundthread verlagern.",
                LogLevel.Info, _strict);

        if (_gc.Any)
            yield return Finding("GC-Druck",
                "Haeufige Garbage Collections deuten auf hohe Allokationsraten.",
                "Allokationen in Schleifen und beim Zeichnen vermeiden.",
                LogLevel.Info, _gc);

        if (_trim.Any)
            yield return Finding("Speicherwarnungen",
                "Das System hat Apps aufgefordert, Speicher freizugeben.",
                "Caches auf onTrimMemory reagieren lassen.",
                LogLevel.Info, _trim);

        if (_coldStart.Any)
            yield return Finding("Kaltstarts",
                "Startzeiten, die das System selbst gemessen hat.",
                "Die Zeiten stehen in den verlinkten Zeilen; Ausreisser lohnen einen Blick.",
                LogLevel.Info, _coldStart);
    }
}
