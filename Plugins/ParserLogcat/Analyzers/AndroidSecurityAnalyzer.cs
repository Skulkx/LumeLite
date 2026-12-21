using LumeLite.Core.Analyzers;
using LumeLite.Core.Models;
using LumeLite.Core.Storage;

namespace LumeLite.Plugins.Analyzers;

/// <summary>
/// Verweigerte Berechtigungen und Funkschnittstellen.
/// <para>
/// Bluetooth ist hier kein Beiwerk: <c>LogcatParser</c> tr├ñgt seit jeher den Zweck ÔÇ×diagnosing
/// Bluetooth HID device issues from the Android side" in seiner Beschreibung
/// (<c>Core/Parsers/LogcatParser.cs:10</c>).
/// </para>
/// </summary>
public sealed class AndroidSecurityAnalyzer : AndroidAnalyzerBase
{
    public override string Name => "Android Security and Radio";

    private readonly SignalCounter _denial    = new("Permission Denials", "Permission Denial");
    private readonly SignalCounter _exception = new("SecurityException", "SecurityException");
    private readonly SignalCounter _bluetooth = new("Bluetooth Activity");
    private readonly SignalCounter _wifi      = new("Wi-Fi Activity");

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
            yield return Finding("Permission Denials",
                "The system rejected access because the calling app did not have the " +
                "required permission.",
                "The message names caller and target; check the missing permission in the manifest.",
                LogLevel.Warning, _denial);

        if (_exception.Any)
            yield return Finding("SecurityException",
                "An app failed a security check.",
                "Review the stack trace in the following lines.",
                LogLevel.Warning, _exception);

        if (_bluetooth.Any)
            yield return Finding("Bluetooth Activity",
                "Lines from the Bluetooth stack. Not an error by itself ÔÇö a starting point when " +
                "investigating a connection to a device.",
                "State changes and disconnects are in the linked lines.",
                LogLevel.Info, _bluetooth);

        if (_wifi.Any)
            yield return Finding("Wi-Fi Activity",
                "Lines from the Wi-Fi services. Not an error by itself.",
                "Connection losses and state changes are in the linked lines.",
                LogLevel.Info, _wifi);
    }
}
