using System.Globalization;
using System.Text.RegularExpressions;
using LumeLite.Core.Models;

namespace LumeLite.Core.Metrics;

/// <summary>
/// Reads Windows Performance Monitor's PDH-CSV export.
/// <para>
/// The recognition and the line splitting come from the former <c>PerfMonCsvParser</c>; what
/// changed is the destination. That parser flattened a row of counters into one text summary
/// — unusable for a curve, and never read by anyone.
/// </para>
/// </summary>
public sealed class PdhCsvMetricReader : IMetricReader
{
    private static readonly Regex OffsetPattern = new(@"\)\((-?\d+)\)", RegexOptions.Compiled);

    /// <summary>
    /// PerfMon writes the local time of the recording machine plus the offset that turns it
    /// into UTC. Reading the file on a machine in another zone must not shift the curves.
    /// </summary>
    private static readonly string[] TimestampFormats =
    [
        "MM/dd/yyyy HH:mm:ss.fff",
        "M/d/yyyy H:mm:ss.fff",
        "MM/dd/yyyy HH:mm:ss",
        "yyyy-MM-dd HH:mm:ss.fff",
    ];

    public static bool LooksLikePdh(string firstLine)
        => firstLine.StartsWith("\"(PDH-CSV", StringComparison.OrdinalIgnoreCase);

    public static TimeSpan OffsetFromHeader(string firstLine)
    {
        var m = OffsetPattern.Match(firstLine);
        return m.Success && int.TryParse(m.Groups[1].Value, NumberStyles.Integer,
                                         CultureInfo.InvariantCulture, out int minutes)
             ? TimeSpan.FromMinutes(minutes)
             : TimeSpan.Zero;
    }

    /// <summary>
    /// Splits <c>\\MACHINE\Object(Instance)\Counter</c>. The unit is derived from the counter
    /// name because PDH does not record one — and without a unit a byte count and a
    /// percentage would end up on the same scale.
    /// </summary>
    public static (string Counter, string Instance, MetricUnit Unit) ParseCounterPath(string header)
    {
        string path = header.Trim().Trim('"');

        int lastSlash = path.LastIndexOf('\\');
        string counter = lastSlash >= 0 ? path[(lastSlash + 1)..] : path;
        string objectPart = lastSlash >= 0 ? path[..lastSlash] : string.Empty;

        string instance = string.Empty;
        int open = objectPart.LastIndexOf('(');
        int close = objectPart.LastIndexOf(')');
        if (open >= 0 && close > open) instance = objectPart[(open + 1)..close];

        return (counter, instance, UnitOf(counter));
    }

    /// <summary>Raw value of an "MBytes" counter is already megabytes — <see cref="TryRead"/>
    /// scales it up to bytes so it can share <see cref="MetricUnit.Bytes"/> and its formatter
    /// with the counters PDH reports in actual bytes, instead of needing a unit of its own.</summary>
    private const float BytesPerMegabyte = 1024f * 1024f;

    private static bool IsMegabyteCounter(string counter)
        => counter.Contains("MBytes", StringComparison.OrdinalIgnoreCase);

    private static MetricUnit UnitOf(string counter)
    {
        if (counter.StartsWith("%", StringComparison.Ordinal) ||
            counter.Contains("Percentage", StringComparison.OrdinalIgnoreCase))
            return MetricUnit.Percent;

        if (counter.Contains("sec/", StringComparison.OrdinalIgnoreCase) ||
            counter.EndsWith(" Time", StringComparison.OrdinalIgnoreCase) && counter.Contains("Latency", StringComparison.OrdinalIgnoreCase))
            return MetricUnit.Seconds;

        if (counter.Contains("Bytes/sec", StringComparison.OrdinalIgnoreCase))
            return MetricUnit.BytesPerSecond;

        // Checked ahead of the plain "Bytes" test below — "MBytes" contains "Bytes" as a
        // substring, so that test would otherwise always win first and this branch would
        // never run at all, scale or no scale.
        if (IsMegabyteCounter(counter))
            return MetricUnit.Bytes;

        if (counter.Contains("Bytes", StringComparison.OrdinalIgnoreCase) ||
            counter.Contains("Usage", StringComparison.OrdinalIgnoreCase) && counter.Contains("Dedicated", StringComparison.OrdinalIgnoreCase))
            return MetricUnit.Bytes;

        return MetricUnit.Count;
    }

    public bool CanRead(string path)
    {
        try
        {
            if (!File.Exists(path)) return false;
            using var r = new StreamReader(path);
            string? first = r.ReadLine();
            return first is not null && LooksLikePdh(first);
        }
        catch (IOException)                  { return false; }
        catch (UnauthorizedAccessException)  { return false; }
    }

    public MetricSource? TryRead(string path, out string? error)
    {
        error = null;
        string name = Path.GetFileName(path);

        try
        {
            using var reader = new StreamReader(path);

            string? headerLine = reader.ReadLine();
            if (headerLine is null || !LooksLikePdh(headerLine))
            {
                error = $"{name} is not a PDH performance log.";
                return null;
            }

            var offset  = OffsetFromHeader(headerLine);
            var headers = CsvLine.Split(headerLine);
            if (headers.Length < 2)
            {
                error = $"{name} carries no counter columns.";
                return null;
            }

            // Read the data lines once into memory rather than streaming straight into the
            // series: MetricSeries allocates its full capacity up front, so the row count
            // must be known before any series is created. Sizing every series to a fixed
            // worst case instead would turn a 40-counter file into gigabytes on open,
            // regardless of whether it holds 50 rows or five million.
            var dataLines = new List<string>();
            string? line;
            while ((line = reader.ReadLine()) != null) dataLines.Add(line);

            int usableRows = 0;
            foreach (var candidate in dataLines)
            {
                if (string.IsNullOrWhiteSpace(candidate)) continue;
                var parts = CsvLine.Split(candidate);
                if (parts.Length < 2) continue;
                if (!TryParseTimestamp(parts[0], offset, out _)) continue;
                usableRows++;
            }

            int columns  = headers.Length - 1;
            int capacity = Math.Max(1, usableRows);
            var source   = new MetricSource(path, name, "#4FC3F7");
            var series   = new MetricSeries[columns];
            var scale    = new float[columns];
            for (int c = 0; c < columns; c++)
            {
                var (counterName, instance, unit) = ParseCounterPath(headers[c + 1]);
                series[c] = new MetricSeries(counterName, instance, unit, capacity);
                scale[c]  = IsMegabyteCounter(counterName) ? BytesPerMegabyte : 1f;
                source.Add(series[c]);
            }

            int rows = 0;
            foreach (var dataLine in dataLines)
            {
                if (string.IsNullOrWhiteSpace(dataLine)) continue;

                var parts = CsvLine.Split(dataLine);
                if (parts.Length < 2) continue;

                if (!TryParseTimestamp(parts[0], offset, out long utcTicks)) continue;
                rows++;

                int last = Math.Min(columns, parts.Length - 1);
                for (int c = 0; c < last; c++)
                {
                    // An empty field, a lone space or "n/a" means the counter had nothing to
                    // report. Writing 0 would be a claim the file does not make.
                    if (!float.TryParse(parts[c + 1].Trim(), NumberStyles.Float,
                                        CultureInfo.InvariantCulture, out float value)) continue;
                    series[c].Append(utcTicks, value * scale[c]);
                }
            }

            if (rows == 0)
            {
                error = $"{name} holds no usable row.";
                return null;
            }

            return source;
        }
        catch (IOException ex)                 { error = $"{name} could not be read: {ex.Message}"; return null; }
        catch (UnauthorizedAccessException ex) { error = $"{name} could not be read: {ex.Message}"; return null; }
        catch (ArgumentException ex)           { error = $"{name} could not be read: {ex.Message}"; return null; }
        catch (NotSupportedException ex)       { error = $"{name} could not be read: {ex.Message}"; return null; }
    }

    private static bool TryParseTimestamp(string field, TimeSpan offsetToUtc, out long utcTicks)
    {
        utcTicks = 0;
        string text = field.Trim().Trim('"');
        if (text.Length == 0) return false;

        if (!DateTime.TryParseExact(text, TimestampFormats, CultureInfo.InvariantCulture,
                                    DateTimeStyles.None, out var local) &&
            !DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out local))
            return false;

        utcTicks = local.Add(offsetToUtc).Ticks;
        return true;
    }
}
