using LumeLite.Core.Models;
using LumeLite.Core.Storage;

namespace LumeLite.Core.Analyzers;

/// <summary>
/// Arbeitsspeicher, Speichermedium und Grafik.
/// <para>
/// <b>Ehrlichkeitsvorbehalt (Spec 6.6):</b> Das Referenzgerät ist gesund — der ROM- und
/// Dateisystemzweig schlägt dort nirgends an. Das ist das korrekte Verhalten, heisst aber, dass
/// dieser Teil ausschliesslich gegen synthetische Fixtures geprüft ist. Befunde sind deshalb als
/// <b>Indikator</b> formuliert, nicht als Diagnose: „Speichermedium pruefen" statt „Speicher
/// defekt". Bleibt ein Bereich ohne Treffer, meldet der Analyzer dazu nichts — Schweigen heisst
/// unauffällig.
/// </para>
/// <para>
/// Der Tag <c>Adreno</c> allein ist <b>kein</b> Signal: 430 solcher Zeilen im Referenzdump sind
/// Treiber-Geschwätz über die Build-Konfiguration. Erst eine Fehlermeldung zählt.
/// </para>
/// </summary>
public sealed class AndroidResourceHealthAnalyzer : AndroidAnalyzerBase
{
    public override string Name => "Android-Ressourcen";

    private readonly SignalCounter _ram = new("Arbeitsspeicher knapp",
        "OutOfMemoryError", "onLowMemory");

    private readonly SignalCounter _storage = new("Speichermedium auffaellig",
        "EXT4-fs error", "F2FS-fs error", "I/O error", "blk_update_request",
        "ENOSPC", "SQLITE_CORRUPT", "remount-ro");

    private readonly SignalCounter _gpu = new("Grafik gestoert",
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
        // Speicherdruck — der Kernel-Thread laeuft nur, wenn Seiten ausgelagert werden.
        if (TagIs(ctx, orderIndex, in rec, "kswapd")) _ram.Record(in rec, id);
    }

    public override IEnumerable<AnalysisResult> Finish()
    {
        if (_ram.Any)
            yield return Finding("Arbeitsspeicher knapp",
                "Das System oder eine App ist an die Speichergrenze gestossen.",
                "Speicherverbrauch der beteiligten Prozesse pruefen; grosse Bitmaps und " +
                "Caches sind die haeufigste Ursache.",
                LogLevel.Warning, _ram);

        if (_storage.Any)
            yield return Finding("Speichermedium auffaellig",
                "Der Kernel hat Fehler beim Zugriff auf den Datentraeger gemeldet.",
                "Speichermedium pruefen: SMART-Werte beziehungsweise Herstellerdiagnose, " +
                "und ob genuegend freier Platz vorhanden ist.",
                LogLevel.Critical, _storage);

        if (_gpu.Any)
            yield return Finding("Grafik gestoert",
                "Der Grafiktreiber hat einen Haenger oder einen ungueltigen Zustand gemeldet.",
                "Treiberversion und die betroffene App pruefen; haeufig reproduzierbar ueber " +
                "eine bestimmte Oberflaeche.",
                LogLevel.Warning, _gpu);
    }
}
