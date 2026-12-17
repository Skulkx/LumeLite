namespace LumeLite.Core.Metrics;

/// <summary>One pixel column of a curve. <paramref name="HasValue"/> false means a recording gap.</summary>
public readonly record struct MetricColumn(double X, float Min, float Max, float Avg, bool HasValue);

/// <summary>
/// Folds a series onto the pixel columns of the plot.
/// <para>
/// An eight-hour recording holds 28.800 samples and the plot is about 1.200 pixels wide, so
/// something has to give. Drawing only the average is the obvious reduction and the wrong
/// one — it swallows exactly what the recording was made to find, the one-second spike in
/// the hour-wide picture. Each column therefore keeps min, max and average: the band between
/// min and max shows the range, the line on the average shows the trend.
/// </para>
/// <para>
/// Pure and in Core so it can be checked without a window; the drawing side only turns these
/// columns into geometry.
/// </para>
/// </summary>
public static class MetricDownsampler
{
    public static List<MetricColumn> Reduce(MetricSeries series,
                                            long fromUtcTicks, long toUtcTicks,
                                            double left, double width,
                                            double gapFactor = 3.0)
    {
        var result = new List<MetricColumn>();
        if (series.Count == 0 || width < 1 || toUtcTicks <= fromUtcTicks) return result;

        var (start, end) = series.WindowRange(fromUtcTicks, toUtcTicks);
        if (end <= start) return result;

        long span     = toUtcTicks - fromUtcTicks;
        int  columns  = Math.Max(1, (int)width);
        long interval = series.EstimatedIntervalTicks;
        long gapTicks = interval > 0 ? (long)(interval * gapFactor) : long.MaxValue;

        // Fewer samples than columns: one column per sample, so nothing is merged and
        // nothing is invented. Above that the samples are bucketed by pixel.
        bool perSample = (end - start) <= columns;

        // The column being accumulated. `n == 0` means there is none yet.
        int    bucket = -1;
        double bucketX = 0;
        float  min = 0, max = 0;
        double sum = 0;
        int    n = 0;
        long   previousTicks = 0;

        for (int i = start; i < end; i++)
        {
            long  t = series.TickAt(i);
            float v = series.ValueAt(i);

            double x   = Math.Clamp(left + (t - fromUtcTicks) / (double)span * width, left, left + width);
            int    col = perSample ? i - start
                                   : (int)Math.Clamp((x - left) / width * columns, 0, columns - 1);

            bool gap = n > 0 && (t - previousTicks) > gapTicks;
            previousTicks = t;

            // Close the running column when the pixel changes, and always when a gap starts —
            // the samples on either side of a pause do not belong in one average.
            if (n > 0 && (col != bucket || gap))
            {
                result.Add(new MetricColumn(bucketX, min, max, (float)(sum / n), true));
                n = 0;
            }

            if (gap) result.Add(new MetricColumn(x, 0, 0, 0, false));

            if (n == 0)
            {
                bucket = col;
                bucketX = x;          // the first sample's position, so columns stay ordered
                min = max = v;
                sum = 0;
            }
            else
            {
                if (v < min) min = v;
                if (v > max) max = v;
            }

            sum += v;
            n++;
        }

        if (n > 0) result.Add(new MetricColumn(bucketX, min, max, (float)(sum / n), true));

        return result;
    }
}
