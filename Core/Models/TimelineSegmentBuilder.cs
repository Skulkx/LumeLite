using LumeLite.Core.Storage;

namespace LumeLite.Core.Models;

/// <summary>
/// Turns a filter pass's buckets into the segments the timeline draws.
/// <para>
/// A pure function rather than a step inside the view model: the mapping is four pairs of
/// interchangeable integers, so a swapped pair produces a perfectly plausible chart and is
/// invisible to every test that only counts rows. Here it can be pinned down directly.
/// </para>
/// </summary>
public static class TimelineSegmentBuilder
{
    /// <summary>
    /// Heights are ratios of the busiest bucket. Der fokussierte und der außerhalb der Auswahl
    /// liegende Anteil werden gegen dasselbe Maximum skaliert, damit sich alle Abschnitte
    /// eines Balkens sauber aufeinander stapeln.
    /// <para>
    /// Das Maximum zählt jeden Bucket in voller Höhe — gewählt plus ausgeschlossen. Nur so ist
    /// es von der Zeitauswahl unabhängig, und nur deshalb springt beim Selektieren kein Balken:
    /// das Diagramm bleibt stehen und dimmt außerhalb der Auswahl lediglich ab.
    /// </para>
    /// </summary>
    public static List<TimelineSegment> BuildSegments(IReadOnlyList<TimelineBucket> buckets)
    {
        var segments = new List<TimelineSegment>(buckets.Count);
        if (buckets.Count == 0) return segments;

        int maxCount = 0;
        foreach (var b in buckets)
        {
            int full = b.Count + b.OutsideCount;
            if (full > maxCount) maxCount = full;
        }

        for (int i = 0; i < buckets.Count; i++)
        {
            var b = buckets[i];
            segments.Add(new TimelineSegment
            {
                Index        = i,
                StartTime    = new DateTime(b.StartUtcTicks, DateTimeKind.Utc).ToLocalTime(),
                EndTime      = new DateTime(b.EndUtcTicks,   DateTimeKind.Utc).ToLocalTime(),
                Count        = b.Count,
                ErrorCount   = b.ErrorCount,
                WarningCount = b.WarningCount,
                HeightRatio  = maxCount > 0 ? (double)b.Count / maxCount : 0,

                FocusCount        = b.FocusCount,
                FocusErrorCount   = b.FocusError,
                FocusWarningCount = b.FocusWarning,
                FocusHeightRatio  = maxCount > 0 ? (double)b.FocusCount / maxCount : 0,

                OutsideCount        = b.OutsideCount,
                OutsideErrorCount   = b.OutsideError,
                OutsideWarningCount = b.OutsideWarning,
                OutsideHeightRatio  = maxCount > 0 ? (double)b.OutsideCount / maxCount : 0,
            });
        }

        return segments;
    }
}
