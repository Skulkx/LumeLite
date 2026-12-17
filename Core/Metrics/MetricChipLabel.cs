namespace LumeLite.Core.Metrics;

/// <summary>
/// Die Beschriftung eines Legenden-Chips: <c>Komponente·Kürzel</c>, etwa <c>HDD1·Read</c>.
/// <para>
/// Die Komponente steht vorn, weil sie beim Überfliegen die Frage beantwortet, um die es geht
/// („welche Platte?"); der Zähler dahinter präzisiert. <see cref="MetricSeries.DisplayName"/>
/// setzt es andersherum (<c>Disk Read Bytes/sec (HDD1)</c>) und bleibt unverändert — er ist die
/// vollständige Bezeichnung für Tooltip und Berichte.
/// </para>
/// <para>
/// Gekürzt wird über eine Tabelle der gängigen Windows-Zähler. Was nicht darin steht, wird nach
/// <see cref="MaxCounterChars"/> abgeschnitten. Der Aufrufer zeigt den vollen Namen im Tooltip;
/// die Kürzung verschiebt Information, sie vernichtet keine.
/// </para>
/// </summary>
public static class MetricChipLabel
{
    public const int MaxCounterChars = 14;

    /// <summary>Instanzen, die keine Komponente benennen, sondern die Summe über alle.</summary>
    private static readonly string[] AggregateInstances = ["_Total", "Total", "*"];

    /// <summary>
    /// Bekannte Zähler: Kürzel <b>und</b> Bereich in einem Eintrag.
    /// <para>
    /// Der Bereich steht bewusst hier und wird nicht aus dem Namen erraten: „% Interrupt Time"
    /// ist ein Prozessorzähler, trägt das Wort „Processor" aber nicht. Wer den Bereich per
    /// Teilstring sucht, lässt genau diese Zähler ohne Komponente stehen.
    /// </para>
    /// </summary>
    private static readonly Dictionary<string, (string? Area, string Short)> KnownCounters =
        new(StringComparer.OrdinalIgnoreCase)
    {
        ["% Processor Time"]         = ("CPU",  "%Proc"),
        ["% Interrupt Time"]         = ("CPU",  "%Int"),
        ["% User Time"]              = ("CPU",  "%User"),
        ["% Privileged Time"]        = ("CPU",  "%Priv"),
        ["% Idle Time"]              = ("CPU",  "%Idle"),
        ["Available MBytes"]         = ("RAM",  "Avail"),
        ["Committed Bytes"]          = ("RAM",  "Commit"),
        ["% Committed Bytes In Use"] = ("RAM",  "%Commit"),
        ["Disk Read Bytes/sec"]      = ("Disk", "Read"),
        ["Disk Write Bytes/sec"]     = ("Disk", "Write"),
        ["Avg. Disk Queue Length"]   = ("Disk", "Queue"),
        ["% Disk Time"]              = ("Disk", "%Disk"),
        ["Bytes Total/sec"]          = ("Net",  "Net"),
        ["GPU Utilization"]          = ("GPU",  "GPU"),
        ["% Usage"]                  = ("GPU",  "%Use"),
    };

    /// <summary>
    /// Rückfall für Zähler, die nicht in <see cref="KnownCounters"/> stehen. Die Reihenfolge
    /// zählt: der erste Treffer gewinnt.
    /// </summary>
    private static readonly (string Needle, string Area)[] CounterAreas =
    [
        ("Processor", "CPU"),
        ("Disk",      "Disk"),
        ("GPU",       "GPU"),
        ("Network",   "Net"),
        ("MBytes",    "RAM"),
        ("Committed", "RAM"),
        ("Memory",    "RAM"),
    ];

    public static string For(string counterName, string instance)
    {
        if (string.IsNullOrWhiteSpace(counterName)) return string.Empty;

        string  counter = Shorten(counterName);
        string? area    = Component(counterName, instance);

        return area is null ? counter : $"{area}·{counter}";
    }

    private static string? Component(string counterName, string instance)
    {
        // Eine echte Instanz nennt die Komponente selbst — "HDD1" ist genauer als "Disk".
        if (!string.IsNullOrWhiteSpace(instance) &&
            !AggregateInstances.Contains(instance, StringComparer.OrdinalIgnoreCase))
            return instance;

        if (KnownCounters.TryGetValue(counterName.Trim(), out var known)) return known.Area;

        foreach (var (needle, area) in CounterAreas)
            if (counterName.Contains(needle, StringComparison.OrdinalIgnoreCase)) return area;

        return null;
    }

    private static string Shorten(string counterName)
    {
        string trimmed = counterName.Trim();
        if (KnownCounters.TryGetValue(trimmed, out var known)) return known.Short;

        return trimmed.Length <= MaxCounterChars ? trimmed : trimmed[..MaxCounterChars] + "…";
    }
}
