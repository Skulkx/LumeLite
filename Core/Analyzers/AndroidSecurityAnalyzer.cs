using LumeLite.Core.Models;
using LumeLite.Core.Storage;

namespace LumeLite.Core.Analyzers;

/// <summary>
/// Verweigerte Berechtigungen und Funkschnittstellen.
/// <para>
/// Bluetooth ist hier kein Beiwerk: <c>LogcatParser</c> trägt seit jeher den Zweck „diagnosing
/// Bluetooth HID device issues from the Android side" in seiner Beschreibung
/// (<c>Core/Parsers/LogcatParser.cs:10</c>).
/// </para>
/// </summary>
public sealed class AndroidSecurityAnalyzer : AndroidAnalyzerBase
{
    public override string Name => "Android-Security und Funk";

    private readonly SignalCounter _denial    = new("Verweigerte Berechtigung", "Permission Denial");
    private readonly SignalCounter _exception = new("SecurityException", "SecurityException");
    private readonly SignalCounter _bluetooth = new("Bluetooth-Aktivitaet");
    private readonly SignalCounter _wifi      = new("WLAN-Aktivitaet");

    public override void OnRecord(in LogRecord rec, ReadOnlySpan<byte> raw,
                                  ReadOnlySpan<byte> message, LogScanContext ctx, int orderIndex)
    {
        if (!IsAndroid(ctx, orderIndex)) return;
        long id = ctx.RowRefAt(orderIndex);

        if (_denial.TryHit(raw))    _denial.Record(in rec, id);
        if (_exception.TryHit(raw)) _exception.Record(in rec, id);

        // Ueber den Tag, nicht ueber die Zeile: "Bluetooth" steht in unzaehligen Meldungen
        // fremder Dienste, die mit dem Stack nichts zu tun haben.
        if (TagStartsWith(ctx, orderIndex, in rec, "bt_") ||
            TagIs(ctx, orderIndex, in rec, "BtGatt") ||
            TagIs(ctx, orderIndex, in rec, "BluetoothAdapter"))
            _bluetooth.Record(in rec, id);

        if (TagIs(ctx, orderIndex, in rec, "WifiService") ||
            TagIs(ctx, orderIndex, in rec, "wpa_supplicant") ||
            TagStartsWith(ctx, orderIndex, in rec, "SemWifi"))
            _wifi.Record(in rec, id);
    }

    public override IEnumerable<AnalysisResult> Finish()
    {
        if (_denial.Any)
            yield return Finding("Verweigerte Berechtigung",
                "Das System hat Zugriffe abgewiesen, weil die aufrufende App die noetige " +
                "Berechtigung nicht hatte.",
                "Die Meldung nennt Aufrufer und Ziel; fehlende Berechtigung im Manifest pruefen.",
                LogLevel.Warning, _denial);

        if (_exception.Any)
            yield return Finding("SecurityException",
                "Eine App ist an einer Sicherheitspruefung gescheitert.",
                "Stacktrace in den Folgezeilen auswerten.",
                LogLevel.Warning, _exception);

        if (_bluetooth.Any)
            yield return Finding("Bluetooth-Aktivitaet",
                "Zeilen aus dem Bluetooth-Stack. Fuer sich kein Fehler — der Einstieg, wenn eine " +
                "Verbindung zu einem Geraet untersucht werden soll.",
                "Zustandswechsel und Abbrueche stehen in den verlinkten Zeilen.",
                LogLevel.Info, _bluetooth);

        if (_wifi.Any)
            yield return Finding("WLAN-Aktivitaet",
                "Zeilen der WLAN-Dienste. Fuer sich kein Fehler.",
                "Verbindungsverluste und Zustandswechsel stehen in den verlinkten Zeilen.",
                LogLevel.Info, _wifi);
    }
}
