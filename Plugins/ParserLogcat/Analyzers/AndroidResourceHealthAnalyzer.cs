using LumeLite.Core.Analyzers;
using LumeLite.Core.Models;
using LumeLite.Core.Storage;

namespace LumeLite.Plugins.Analyzers;

/// <summary>
/// Arbeitsspeicher, Speichermedium und Grafik.
/// <para>
/// <b>Ehrlichkeitsvorbehalt (Spec 6.6):</b> Das Referenzger├ñt ist gesund ÔÇö der ROM- und
/// Dateisystemzweig schl├ñgt dort nirgends an. Das ist das korrekte Verhalten, heisst aber, dass
/// dieser Teil ausschliesslich gegen synthetische Fixtures gepr├╝ft ist. Befunde sind deshalb als
/// <b>Indikator</b> formuliert, nicht als Diagnose: ÔÇ×Speichermedium pruefen" statt ÔÇ×Speicher
/// defekt". Bleibt ein Bereich ohne Treffer, meldet der Analyzer dazu nichts ÔÇö Schweigen heisst
/// unauff├ñllig.
/// </para>
/// <para>
/// Der Tag <c>Adreno</c> allein ist <b>kein</b> Signal: 430 solcher Zeilen im Referenzdump sind
/// Treiber-Geschw├ñtz ├╝ber die Build-Konfiguration. Erst eine Fehlermeldung z├ñhlt.
/// </para>
/// </summary>
public sealed class AndroidResourceHealthAnalyzer : AndroidAnalyzerBase
{
    public override string Name => "Android Resources";

    private readonly SignalCounter _ram = new("Low Memory",
        "OutOfMemoryError", "onLowMemory");

    private readonly SignalCounter _storage = new("Storage Media Alert",
        "EXT4-fs error", "F2FS-fs error", "I/O error", "blk_update_request",
        "ENOSPC", "SQLITE_CORRUPT", "remount-ro");

    private readonly SignalCounter _gpu = new("Graphics Problem",
        "GPU HANG", "gpu fault", "EGL_BAD");

    public override void OnRecord(in LogRecord rec, ReadOnlySpan<byte> raw,
                                  ReadOnlySpan<byte> message, LogScanContext ctx, int orderIndex)
    {
        if (!IsAndroid(ctx, orderIndex)) return;
        long id = ctx.RowRefAt(orderIndex);

        if (_ram.TryHit(raw))     _ram.Record(in rec, id);
        if (_storage.TryHit(raw)) _storage.Record(in rec, id);
        if (_gpu.TryHit(raw))     _gpu.Record(in rec, id);

        // Tag kswapd hat keine feste Meldungsform, ist aber fuer sich schon ein Zeichen von
        // Speicherdruck ÔÇö der Kernel-Thread laeuft nur, wenn Seiten ausgelagert werden.
        if (TagIs(ctx, orderIndex, in rec, "kswapd")) _ram.Record(in rec, id);
    }

    public override IEnumerable<AnalysisResult> Finish()
    {
        if (_ram.Any)
            yield return Finding("Low Memory",
                "The system or an app has reached its memory limit.",
                "Check the memory usage of the processes involved; large bitmaps and " +
                "caches are the most common cause.",
                LogLevel.Warning, _ram);

        if (_storage.Any)
            yield return Finding("Storage Media Alert",
                "The kernel reported errors accessing the storage device.",
                "Check the storage device: SMART values or vendor diagnostics, " +
                "and whether enough free space is available.",
                LogLevel.Critical, _storage);

        if (_gpu.Any)
            yield return Finding("Graphics Problem",
                "The graphics driver reported a hang or an invalid state.",
                "Check the driver version and the affected app; often reproducible through " +
                "a specific screen.",
                LogLevel.Warning, _gpu);
    }
}
