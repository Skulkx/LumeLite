using System.Text;
using LumeLite.Core.Analyzers;
using LumeLite.Core.Models;
using LumeLite.Core.Storage;

namespace LumeLite.Plugins.Analyzers;

/// <summary>
/// Abst├╝rze, H├ñnger und wegger├ñumte Prozesse.
/// <para>
/// Jedes Signal wird ├╝ber die <b>Meldungsform</b> erkannt, nicht ├╝ber den Tag und nicht ├╝ber ein
/// Stichwort. Der Grund steht in den Regressionstests: Android-Dienste tragen Problemw├Ârter im
/// Namen (<c>PackageWatchdog</c>, <c>NativeTombstoneManagerService</c>, <c>TimedProcessReaper</c>),
/// und Samsung protokolliert einen Watchdog-Heartbeat auf Level <c>E</c>. Ein tag- oder
/// stichwortbasierter Z├ñhler meldet einem kerngesunden Ger├ñt Dutzende Ereignisse ÔÇö und
/// untergr├ñbt damit genau das Vertrauen, das dieses Panel herstellen soll.
/// </para>
/// </summary>
public sealed class AndroidStabilityAnalyzer : AndroidAnalyzerBase
{
    public override string Name => "Android Stability";

    private readonly SignalCounter _anr       = new("ANR (App Not Responding)", "ANR in ");
    private readonly SignalCounter _javaCrash = new("Java Crash", "FATAL EXCEPTION");
    private readonly SignalCounter _signal    = new("Native Crash", "SIGSEGV", "SIGABRT", "SIGBUS");
    private readonly SignalCounter _tombstone = new("Tombstone Written");
    private readonly SignalCounter _watchdog  = new("Watchdog Triggered",
                                                    "WATCHDOG KILLING", "Blocked in handler on");
    private readonly SignalCounter _died      = new("Processes Terminated", "has died");
    private readonly SignalCounter _lmk       = new("Low-Memory Killer Active", "Killing '");

    private static readonly AsciiPattern SignalWord = new(Encoding.UTF8.GetBytes("signal "));
    private static readonly AsciiPattern PidMarker  = new(Encoding.UTF8.GetBytes("(pid "));

    public override void OnRecord(in LogRecord rec, ReadOnlySpan<byte> raw,
                                  ReadOnlySpan<byte> message, LogScanContext ctx, int orderIndex)
    {
        if (!IsAndroid(ctx, orderIndex)) return;
        long id = ctx.RowRefAt(orderIndex);

        if (_anr.TryHit(raw) && TagIs(ctx, orderIndex, in rec, "ActivityManager"))
            _anr.Record(in rec, id);

        if (_javaCrash.TryHit(raw))
            _javaCrash.Record(in rec, id);

        // Tag DEBUG plus "signal N (SIGxxx)": der Signalname allein steht auch in
        // Konfigurationsmeldungen, die keinen Absturz belegen.
        if (_signal.TryHit(raw) && SignalWord.ContainsIn(raw) && TagIs(ctx, orderIndex, in rec, "DEBUG"))
            _signal.Record(in rec, id);

        if (TagIs(ctx, orderIndex, in rec, "tombstoned"))
            _tombstone.Record(in rec, id);

        if (_watchdog.TryHit(raw))
            _watchdog.Record(in rec, id);

        if (_died.TryHit(raw) && PidMarker.ContainsIn(raw))
            _died.Record(in rec, id);

        if (_lmk.TryHit(raw) && TagIs(ctx, orderIndex, in rec, "lmkd"))
            _lmk.Record(in rec, id);
    }

    public override IEnumerable<AnalysisResult> Finish()
    {
        if (_anr.Any)
            yield return Finding("ANR (App Not Responding)",
                "An app blocked the main thread for too long and was reported by the system.",
                "Read the associated stack trace and CPU usage in the following lines; " +
                "move long-running work off the main thread.",
                LogLevel.Critical, _anr);

        if (_javaCrash.Any)
            yield return Finding("Java Crash",
                "An unhandled exception ended a process.",
                "Review the stack trace in the following lines.",
                LogLevel.Critical, _javaCrash);

        if (_signal.Any)
            yield return Finding("Native Crash",
                "A process died from a signal (memory access fault or abort).",
                "Inspect the tombstone in /data/tombstones; check library versions.",
                LogLevel.Critical, _signal);

        if (_tombstone.Any)
            yield return Finding("Tombstone Written",
                "The system saved a crash report.",
                "Pull the file from /data/tombstones and symbolicate it.",
                LogLevel.Critical, _tombstone);

        if (_watchdog.Any)
            yield return Finding("Watchdog Triggered",
                "The system_server watchdog reported a blocked handler or killed a process ÔÇö " +
                "a serious hang in a system service.",
                "The handler names in the message show which service is hanging.",
                LogLevel.Critical, _watchdog);

        if (_lmk.Any)
            yield return Finding("Low-Memory Killer Active",
                "The low-memory killer terminated processes to free memory.",
                "Check memory pressure; affected apps restart afterwards.",
                LogLevel.Warning, _lmk);

        if (_died.Any)
            yield return Finding("Processes Terminated",
                "Background processes were cleaned up by the system. On Android this is " +
                "normal and not an error by itself.",
                "Only investigate if the affected app was supposed to stay in the foreground.",
                LogLevel.Info, _died);
    }
}
