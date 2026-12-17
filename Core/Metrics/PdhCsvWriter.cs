using System.Globalization;
using System.Text;

namespace LumeLite.Core.Metrics;

/// <summary>
/// Writes a source as PDH-CSV, the format <see cref="PdhCsvMetricReader"/> reads.
/// <para>
/// This is what closes the circle between the two ways to performance data: what the record
/// switch produced can be reopened later through the ordinary file dialog, or handed to
/// somebody else who only has PerfMon.
/// </para>
/// </summary>
public static class PdhCsvWriter
{
    private const string TimestampFormat = "MM/dd/yyyy HH:mm:ss.fff";

    // Mirrors PdhCsvMetricReader.IsMegabyteCounter / BytesPerMegabyte. "Available MBytes" is
    // kept in the in-memory series as bytes (WindowsCounterSource.MegabytesToBytes, same reason
    // the reader scales a file's raw megabytes up), but PDH itself reports the counter in
    // megabytes. Writing the in-memory byte value straight out would make the reader's own
    // megabyte-to-byte scaling apply a second time on the way back in - "8.29 GB" would reload
    // as "8494.00 TB". Dividing back down here is what makes the round trip exact.
    private const float BytesPerMegabyte = 1024f * 1024f;

    private static bool IsMegabyteCounter(string counter)
        => counter.Contains("MBytes", StringComparison.OrdinalIgnoreCase);

    public static void Write(MetricSource source, string path, TimeSpan? offsetToUtc = null)
    {
        var offset = offsetToUtc ?? TimeSpan.Zero;

        using var writer = new StreamWriter(path, append: false, new UTF8Encoding(false));

        var series = source.Series;
        var scale  = new float[series.Count];
        for (int c = 0; c < series.Count; c++)
            scale[c] = IsMegabyteCounter(series[c].Name) ? 1f / BytesPerMegabyte : 1f;

        // The header carries the offset that turns the written local time into UTC. Writing UTC
        // straight out means an offset of zero, which is both honest and unambiguous.
        var header = new StringBuilder();
        header.Append($"\"(PDH-CSV 4.0) (UTC)({(int)offset.TotalMinutes})\"");
        foreach (var s in series)
        {
            string instance = string.IsNullOrEmpty(s.Instance) ? "" : $"({s.Instance})";
            header.Append($",\"\\\\{Environment.MachineName}\\Metrics{instance}\\{s.Name}\"");
        }
        writer.WriteLine(header.ToString());

        foreach (long instant in AllInstants(series))
        {
            var row = new StringBuilder();
            row.Append($"\"{new DateTime(instant, DateTimeKind.Utc).Subtract(offset).ToString(TimestampFormat, CultureInfo.InvariantCulture)}\"");

            for (int c = 0; c < series.Count; c++)
            {
                // An empty field is a gap. Writing 0 would be a claim the recording never made.
                row.Append(TryValueAt(series[c], instant, out float value)
                    ? $",\"{(value * scale[c]).ToString("R", CultureInfo.InvariantCulture)}\""
                    : ",\"\"");
            }

            writer.WriteLine(row.ToString());
        }
    }

    /// <summary>Every instant any series recorded, ascending and without duplicates.</summary>
    private static IEnumerable<long> AllInstants(IReadOnlyList<MetricSeries> series)
    {
        var instants = new SortedSet<long>();

        foreach (var s in series)
            for (int i = 0; i < s.Count; i++) instants.Add(s.TickAt(i));

        return instants;
    }

    private static bool TryValueAt(MetricSeries series, long utcTicks, out float value)
    {
        // Sampling is regular, so the wanted instant is either present or the series had a gap
        // there; a linear probe over the window range is enough and stays exact.
        var (start, end) = series.WindowRange(utcTicks, utcTicks);

        for (int i = start; i < end; i++)
        {
            if (series.TickAt(i) != utcTicks) continue;
            value = series.ValueAt(i);
            return true;
        }

        value = 0f;
        return false;
    }
}
