using LumeLite.Core.Interfaces;
using LumeLite.Core.Models;

namespace LumeLite.Core.Storage;

/// <summary>
/// Der Store, gekapselt für lesende Auswertung. Er treibt EINEN Scan über die globale
/// Zeitordnung, den sich alle Analyzer und die Statistik teilen, und reicht durch, was ohne
/// Materialisierung verfügbar ist.
/// <para>
/// Die Reihenfolge ist bewusst die globale Ordnung (<see cref="LogStore.Order"/>) und nicht die
/// Slice-Reihenfolge: nur so treffen Messwerte aufsteigend ein, auch wenn ein Logcat-Dump
/// mehrere Puffer mit eigenen Zeitachsen hintereinanderhängt.
/// </para>
/// </summary>
public sealed class LogScanContext
{
    /// <summary>Wie oft der Abbruch geprüft wird. Je Eintrag wäre der Check teurer als der Scan.</summary>
    private const int CancellationCheckMask = 0x1FFF;

    private readonly LogStore _store;

    public LogScanContext(LogStore store) => _store = store;

    public LogStore Store => _store;

    public int TotalCount => _store.TotalCount;

    public LogFileSlice SliceAt(int orderIndex) => _store.SliceAt(orderIndex);

    /// <summary>Der gepackte <see cref="RowRef"/> — identisch mit <see cref="LogEntry.Id"/>.</summary>
    public long RowRefAt(int orderIndex) => _store.Order[orderIndex];

    public string RawString(int orderIndex)
    {
        long r = _store.Order[orderIndex];
        return _store.SliceAt(orderIndex).RawString(RowRef.Row(r));
    }

    /// <summary>
    /// Fällt auf den Overflow-Table zurück, wo <c>MessageBytes</c> leer bleibt — das ist der
    /// einzige Fall, in dem die Meldung kein zusammenhängender Ausschnitt der Rohbytes ist.
    /// </summary>
    public string MessageString(int orderIndex)
    {
        long r = _store.Order[orderIndex];
        return _store.SliceAt(orderIndex).MessageString(RowRef.Row(r));
    }

    public LogEntry Materialize(int orderIndex) => _store.MaterializeAt(orderIndex);

    /// <summary>
    /// Ob irgendein geladener Slice von diesem Parser stammt. Das Gating der formatgebundenen
    /// Analyzer hängt daran; <see cref="LogFileSlice.ParserName"/> gibt es dafür bereits.
    /// </summary>
    public bool HasFormat(string parserName)
    {
        foreach (var slice in _store.Slices)
            if (string.Equals(slice.ParserName, parserName, StringComparison.Ordinal)) return true;
        return false;
    }

    /// <summary>
    /// Ein Durchlauf für alle übergebenen Analyzer. Rohbytes und Meldungsbytes werden je Eintrag
    /// einmal aufgelöst und an alle weitergereicht.
    /// </summary>
    public void Run(IReadOnlyList<IRecordAnalyzer> analyzers, CancellationToken ct = default)
    {
        if (analyzers.Count == 0) return;

        int total = _store.TotalCount;
        for (int i = 0; i < total; i++)
        {
            if ((i & CancellationCheckMask) == 0) ct.ThrowIfCancellationRequested();

            ref readonly var rec = ref _store.RecordAt(i);
            var slice = _store.SliceAt(i);
            int row   = RowRef.Row(_store.Order[i]);

            var raw = slice.RawBytes(row);
            var msg = slice.MessageBytes(row);

            for (int a = 0; a < analyzers.Count; a++)
                analyzers[a].OnRecord(in rec, raw, msg, this, i);
        }
    }
}
