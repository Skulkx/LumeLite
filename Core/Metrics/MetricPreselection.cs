namespace LumeLite.Core.Metrics;

/// <summary>
/// Picks which curves a freshly opened file starts with.
/// <para>
/// A PDH file can carry forty counters, and opening with forty curves is the same as opening
/// with none. The patterns are ranked by what a performance log is usually opened for, and
/// only when none of them matches does the file's own order decide.
/// </para>
/// </summary>
public static class MetricPreselection
{
    private static readonly string[] Patterns =
    [
        // Der Akku-Analyzer liefert vier Serien; ohne diesen Eintrag entschiede die
        // Reihenfolge, welche drei davon beim Oeffnen sichtbar sind.
        "Battery Level",
        "% Processor Time",
        "Available MBytes",
        "Committed Bytes",
        "GPU Utilization",
        "% Usage",
    ];

    public static IReadOnlyList<int> Choose(IReadOnlyList<MetricSeries> series, int max = 3)
    {
        var chosen = new List<int>();

        foreach (string pattern in Patterns)
        {
            if (chosen.Count == max) break;

            for (int i = 0; i < series.Count; i++)
            {
                if (chosen.Contains(i)) continue;
                if (!series[i].Name.Contains(pattern, StringComparison.OrdinalIgnoreCase)) continue;

                chosen.Add(i);
                break;
            }
        }

        for (int i = 0; i < series.Count && chosen.Count < max; i++)
            if (!chosen.Contains(i)) chosen.Add(i);

        return chosen;
    }
}
