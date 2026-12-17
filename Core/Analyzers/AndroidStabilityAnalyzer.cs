using System.Text;
using LumeLite.Core.Models;
using LumeLite.Core.Storage;

namespace LumeLite.Core.Analyzers;

/// <summary>
/// Abstürze, Hänger und weggeräumte Prozesse.
/// <para>
/// Jedes Signal wird über die <b>Meldungsform</b> erkannt, nicht über den Tag und nicht über ein
/// Stichwort. Der Grund steht in den Regressionstests: Android-Dienste tragen Problemwörter im
/// Namen (<c>PackageWatchdog</c>, <c>NativeTombstoneManagerService</c>, <c>TimedProcessReaper</c>),
/// und Samsung protokolliert einen Watchdog-Heartbeat auf Level <c>E</c>. Ein tag- oder
/// stichwortbasierter Zähler meldet einem kerngesunden Gerät Dutzende Ereignisse — und
/// untergräbt damit genau das Vertrauen, das dieses Panel herstellen soll.
/// </para>
/// </summary>
public sealed class AndroidStabilityAnalyzer : AndroidAnalyzerBase
{
    public override string Name => "Android-Stabilitaet";

    private readonly SignalCounter _anr       = new("ANR (App reagiert nicht)", "ANR in ");
    private readonly SignalCounter _javaCrash = new("Java-Absturz", "FATAL EXCEPTION");
    private readonly SignalCounter _signal    = new("Nativer Absturz", "SIGSEGV", "SIGABRT", "SIGBUS");
    private readonly SignalCounter _tombstone = new("Tombstone geschrieben");
    private readonly SignalCounter _watchdog  = new("Watchdog schlaegt zu",
                                                    "WATCHDOG KILLING", "Blocked in handler on");
    private readonly SignalCounter _died      = new("Prozesse beendet", "has died");
    private readonly SignalCounter _lmk       = new("Speicherkiller aktiv", "Killing '");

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
            yield return Finding("ANR (App reagiert nicht)",
                "Eine App hat den Hauptthread zu lange blockiert und wurde vom System gemeldet.",
                "Den zugehoerigen Stacktrace und die CPU-Auslastung in den Folgezeilen lesen; " +
                "lange Arbeiten gehoeren aus dem Hauptthread heraus.",
                LogLevel.Critical, _anr);

        if (_javaCrash.Any)
            yield return Finding("Java-Absturz",
                "Eine nicht behandelte Ausnahme hat einen Prozess beendet.",
                "Den Stacktrace in den Folgezeilen auswerten.",
                LogLevel.Critical, _javaCrash);

        if (_signal.Any)
            yield return Finding("Nativer Absturz",
                "Ein Prozess ist durch ein Signal gestorben (Speicherzugriffsfehler oder Abbruch).",
                "Tombstone aus /data/tombstones auswerten; auf Bibliotheksversionen achten.",
                LogLevel.Critical, _signal);

        if (_tombstone.Any)
            yield return Finding("Tombstone geschrieben",
                "Das System hat einen Absturzbericht abgelegt.",
                "Datei aus /data/tombstones ziehen und symbolisieren.",
                LogLevel.Critical, _tombstone);

        if (_watchdog.Any)
            yield return Finding("Watchdog schlaegt zu",
                "Der system_server-Watchdog hat einen blockierten Handler gemeldet oder einen " +
                "Prozess beendet — ein ernster Haenger im Systemdienst.",
                "Die Handler-Namen in der Meldung zeigen, welcher Dienst haengt.",
                LogLevel.Critical, _watchdog);

        if (_lmk.Any)
            yield return Finding("Speicherkiller aktiv",
                "Der Low-Memory-Killer hat Prozesse beendet, um Speicher freizugeben.",
                "Speicherdruck pruefen; betroffene Apps starten danach neu.",
                LogLevel.Warning, _lmk);

        if (_died.Any)
            yield return Finding("Prozesse beendet",
                "Hintergrundprozesse wurden vom System weggeraeumt. Auf Android ist das der " +
                "Normalfall und fuer sich kein Fehler.",
                "Nur nachgehen, wenn eine App betroffen ist, die im Vordergrund bleiben sollte.",
                LogLevel.Info, _died);
    }
}
