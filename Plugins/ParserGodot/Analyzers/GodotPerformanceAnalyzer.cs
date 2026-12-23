using System.Buffers.Text;
using System.Text;
using LumeLite.Core.Analyzers;
using LumeLite.Core.Interfaces;
using LumeLite.Core.Metrics;
using LumeLite.Core.Models;
using LumeLite.Core.Storage;
using LumeLite.Plugins.Parsers;

namespace LumeLite.Plugins.Analyzers;

/// <summary>
/// Reads the performance data Godot can write into its log: <c>--print-fps</c> /
/// <c>Project FPS</c> lines, <c>--gpu-profile</c> blocks and <c>--benchmark</c> /
/// <c>STARTUP BENCHMARK</c> reports. Findings are produced without timestamps; time-series
/// curves are built whenever the capture has timestamps (wrapper prefix) because Godot's own
/// log file carries none.
/// </summary>
public sealed class GodotPerformanceAnalyzer : GodotAnalyzerBase, IMetricProducer
{
    public override string Name => "Godot Performance";

    private const int MaxPassNames = 32;
    private const int MaxCurvePasses = 4;
    private const double LowFps = 30.0;
    private const double CriticalFps = 20.0;
    private const double FrameBudgetMs = 1000.0 / 60.0;
    private const double SlowGpuFrameMs = FrameBudgetMs * 2.0;

    private sealed class PassStats
    {
        public int Count;
        public double SumMs;
        public double MaxMs;
        public readonly List<(long Ticks, float Seconds)> Samples = new();
    }

    private sealed class SourceMetrics
    {
        public required string FilePath { get; init; }
        public required string FileName { get; init; }

        public int FpsCount;
        public double FpsSum;
        public int FpsMin = int.MaxValue;
        public double WorstMspf;
        public int LowFpsCount;
        public int CriticalFpsCount;
        public readonly List<long> LowFpsIds = new();
        public readonly List<long> FpsIds = new();
        public readonly List<(long Ticks, float Value)> FpsSamples = new();
        public readonly List<(long Ticks, float Value)> FrameTimeSamples = new();

        public int GpuCount;
        public double GpuSumMs;
        public double GpuMaxMs;
        public readonly List<long> GpuIds = new();
        public readonly List<(long Ticks, float Value)> GpuTotalSamples = new();
        public readonly Dictionary<string, PassStats> Passes = new(StringComparer.Ordinal);

        public int BenchmarkCount;
        public double BenchmarkSumSeconds;
        public double BenchmarkMaxSeconds;
        public readonly List<long> BenchmarkIds = new();
        public readonly Dictionary<string, (double Sum, double Max)> BenchmarkPhases =
            new(StringComparer.Ordinal);
    }

    private readonly Dictionary<string, SourceMetrics> _sources = new(StringComparer.Ordinal);
    private readonly List<MetricSource> _curves = new();
    private readonly List<AnalysisResult> _findings = new();

    public IEnumerable<MetricSource> Curves => _curves;

    public override void OnRecord(in LogRecord rec, ReadOnlySpan<byte> raw,
                                  ReadOnlySpan<byte> message, LogScanContext ctx, int orderIndex)
    {
        if (!IsGodot(ctx, orderIndex)) return;

        var first = GodotLogSyntax.Content(GodotLogSyntax.FirstLine(raw));
        if (first.StartsWith("Project FPS:"u8) || first.StartsWith("Editor FPS:"u8))
        {
            ParseFps(rec, first, ctx, orderIndex);
            return;
        }
        if (first.StartsWith("GPU PROFILE ("u8))
        {
            ParseGpuProfile(rec, raw, first, ctx, orderIndex);
            return;
        }
        if (first.StartsWith("STARTUP BENCHMARK:"u8) || first.StartsWith("BENCHMARK:"u8))
            ParseBenchmark(rec, raw, first, ctx, orderIndex);
    }

    private SourceMetrics SourceFor(LogScanContext ctx, int orderIndex)
    {
        var slice = ctx.SliceAt(orderIndex);
        if (!_sources.TryGetValue(slice.FilePath, out var metrics))
        {
            metrics = new SourceMetrics
            {
                FilePath = slice.FilePath,
                FileName = Path.GetFileName(slice.FilePath),
            };
            _sources[slice.FilePath] = metrics;
        }
        return metrics;
    }

    private void ParseFps(in LogRecord rec, ReadOnlySpan<byte> first,
                          LogScanContext ctx, int orderIndex)
    {
        int colon = first.IndexOf((byte)':');
        int i = colon + 1;
        SkipSpaces(first, ref i);
        if (!Utf8Parser.TryParse(first[i..], out int fps, out int consumed) || fps <= 0) return;
        i += consumed;

        double mspf = 1000.0 / fps;
        SkipSpaces(first, ref i);
        if (i < first.Length && first[i] == (byte)'(')
        {
            i++;
            SkipSpaces(first, ref i);
            if (Utf8Parser.TryParse(first[i..], out double parsed, out consumed) &&
                double.IsFinite(parsed) && parsed > 0)
            {
                mspf = parsed;
                i += consumed;
            }
        }

        var metrics = SourceFor(ctx, orderIndex);
        long id = ctx.RowRefAt(orderIndex);

        metrics.FpsCount++;
        metrics.FpsSum += fps;
        if (fps < metrics.FpsMin) metrics.FpsMin = fps;
        if (mspf > metrics.WorstMspf) metrics.WorstMspf = mspf;
        if (metrics.FpsIds.Count < 50) metrics.FpsIds.Add(id);

        if (fps < LowFps)
        {
            metrics.LowFpsCount++;
            if (metrics.LowFpsIds.Count < 50) metrics.LowFpsIds.Add(id);
            if (fps < CriticalFps) metrics.CriticalFpsCount++;
        }

        if (rec.HasTimestamp)
        {
            metrics.FpsSamples.Add((rec.TimestampUtcTicks, fps));
            metrics.FrameTimeSamples.Add((rec.TimestampUtcTicks, (float)mspf));
        }
    }

    private void ParseGpuProfile(in LogRecord rec, ReadOnlySpan<byte> raw, ReadOnlySpan<byte> first,
                                 LogScanContext ctx, int orderIndex)
    {
        int totalAt = first.IndexOf("total "u8);
        if (totalAt < 0) return;
        int i = totalAt + 6;
        SkipSpaces(first, ref i);
        if (!Utf8Parser.TryParse(first[i..], out double totalMs, out _) ||
            !double.IsFinite(totalMs) || totalMs < 0) return;

        var metrics = SourceFor(ctx, orderIndex);
        long id = ctx.RowRefAt(orderIndex);
        metrics.GpuCount++;
        metrics.GpuSumMs += totalMs;
        if (totalMs > metrics.GpuMaxMs) metrics.GpuMaxMs = totalMs;
        if (metrics.GpuIds.Count < 50) metrics.GpuIds.Add(id);
        if (rec.HasTimestamp)
            metrics.GpuTotalSamples.Add((rec.TimestampUtcTicks, (float)(totalMs / 1000.0)));

        int nl = raw.IndexOf((byte)'\n');
        if (nl < 0) return;
        int pos = nl + 1;
        while (pos < raw.Length)
        {
            var line = ReadLine(raw, ref pos);
            var content = GodotLogSyntax.Content(line);
            int start = 0, end = content.Length;
            while (start < end && (content[start] == (byte)' ' || content[start] == (byte)'\t')) start++;
            while (end > start && (content[end - 1] == (byte)' ' || content[end - 1] == (byte)'\t')) end--;
            if (start >= end || content[start] != (byte)'-') continue;
            var item = content[start..end];
            int colon = FindValueColon(item);
            if (colon <= 1) continue;

            var nameBytes = Trim(item[1..colon]);
            if (nameBytes.IsEmpty) continue;
            string name = Encoding.UTF8.GetString(nameBytes);

            int valueAt = colon + 1;
            SkipSpaces(item, ref valueAt);
            if (!Utf8Parser.TryParse(item[valueAt..], out double ms, out _) ||
                !double.IsFinite(ms) || ms < 0) continue;

            if (!metrics.Passes.TryGetValue(name, out var stats))
            {
                if (metrics.Passes.Count >= MaxPassNames) continue;
                stats = new PassStats();
                metrics.Passes[name] = stats;
            }
            stats.Count++;
            stats.SumMs += ms;
            if (ms > stats.MaxMs) stats.MaxMs = ms;
            if (rec.HasTimestamp)
                stats.Samples.Add((rec.TimestampUtcTicks, (float)(ms / 1000.0)));
        }
    }

    private void ParseBenchmark(in LogRecord rec, ReadOnlySpan<byte> raw, ReadOnlySpan<byte> first,
                                LogScanContext ctx, int orderIndex)
    {
        var phases = new List<(string Name, double Seconds)>();
        string? context = null;

        int nl = raw.IndexOf((byte)'\n');
        int pos = nl < 0 ? raw.Length : nl + 1;
        while (pos < raw.Length)
        {
            var line = ReadLine(raw, ref pos);
            var content = GodotLogSyntax.Content(line);
            content = Trim(content);
            if (content.IsEmpty) continue;

            if (content[0] == (byte)'[' && content[^1] == (byte)']')
            {
                context = Encoding.UTF8.GetString(content[1..^1]).Trim();
                continue;
            }
            if (content[0] != (byte)'-') continue;

            int colon = FindValueColon(content);
            if (colon <= 1) continue;
            var nameBytes = Trim(content[1..colon]);
            if (nameBytes.IsEmpty) continue;

            int valueAt = colon + 1;
            SkipSpaces(content, ref valueAt);
            if (!Utf8Parser.TryParse(content[valueAt..], out double value, out int consumed) ||
                !double.IsFinite(value) || value < 0) continue;
            valueAt += consumed;
            SkipSpaces(content, ref valueAt);
            var unit = content[valueAt..];
            double seconds;
            if (unit.StartsWith("msec"u8) || unit.StartsWith("ms"u8)) seconds = value / 1000.0;
            else if (unit.StartsWith("sec"u8) || unit.StartsWith("s"u8)) seconds = value;
            else continue;

            string name = Encoding.UTF8.GetString(nameBytes);
            if (!string.IsNullOrEmpty(context) && !IsTotalPhase(name))
                name = $"{context} / {name}";
            phases.Add((name, seconds));
        }

        if (phases.Count == 0) return;

        double total = 0;
        bool hasTotal = false;
        foreach (var (name, seconds) in phases)
        {
            if (!IsTotalPhase(name)) continue;
            total = seconds;
            hasTotal = true;
        }
        if (!hasTotal)
            foreach (var (_, seconds) in phases) total += seconds;

        var metrics = SourceFor(ctx, orderIndex);
        long id = ctx.RowRefAt(orderIndex);
        metrics.BenchmarkCount++;
        metrics.BenchmarkSumSeconds += total;
        if (total > metrics.BenchmarkMaxSeconds) metrics.BenchmarkMaxSeconds = total;
        if (metrics.BenchmarkIds.Count < 50) metrics.BenchmarkIds.Add(id);

        foreach (var (name, seconds) in phases)
        {
            if (IsTotalPhase(name)) continue;
            if (metrics.BenchmarkPhases.TryGetValue(name, out var existing))
                metrics.BenchmarkPhases[name] = (existing.Sum + seconds, Math.Max(existing.Max, seconds));
            else if (metrics.BenchmarkPhases.Count < MaxPassNames)
                metrics.BenchmarkPhases[name] = (seconds, seconds);
        }
    }

    private static bool IsTotalPhase(string name)
        => name.Equals("total", StringComparison.OrdinalIgnoreCase) ||
           name.Equals("total_time", StringComparison.OrdinalIgnoreCase) ||
           name.EndsWith(" / total", StringComparison.OrdinalIgnoreCase) ||
           name.EndsWith(" / total_time", StringComparison.OrdinalIgnoreCase) ||
           name.EndsWith(": total_time", StringComparison.OrdinalIgnoreCase);

    private static int FindValueColon(ReadOnlySpan<byte> line)
    {
        for (int i = 0; i < line.Length; i++)
        {
            if (line[i] != (byte)':') continue;
            int p = i + 1;
            while (p < line.Length && (line[p] == (byte)' ' || line[p] == (byte)'\t')) p++;
            if (p >= line.Length) continue;
            byte b = line[p];
            if (b == (byte)'-' || b == (byte)'+' || GodotLogSyntax.IsDigit(b)) return i;
        }
        return -1;
    }

    private static void SkipSpaces(ReadOnlySpan<byte> s, ref int i)
    {
        while (i < s.Length && (s[i] == (byte)' ' || s[i] == (byte)'\t')) i++;
    }

    private static ReadOnlySpan<byte> Trim(ReadOnlySpan<byte> s)
    {
        int a = 0, b = s.Length;
        while (a < b && (s[a] == (byte)' ' || s[a] == (byte)'\t')) a++;
        while (b > a && (s[b - 1] == (byte)' ' || s[b - 1] == (byte)'\t')) b--;
        return s[a..b];
    }

    private static ReadOnlySpan<byte> ReadLine(ReadOnlySpan<byte> raw, ref int pos)
    {
        int nl = raw[pos..].IndexOf((byte)'\n');
        int end = nl < 0 ? raw.Length : pos + nl;
        int next = nl < 0 ? raw.Length : end + 1;
        int trim = end > pos && raw[end - 1] == (byte)'\r' ? end - 1 : end;
        var line = raw[pos..trim];
        pos = next;
        return line;
    }

    public override IEnumerable<AnalysisResult> Finish()
    {
        _findings.Clear();
        if (_sources.Count > 0)
        {
            BuildFpsFinding();
            BuildGpuFinding();
            BuildBenchmarkFinding();
            BuildCurves();
        }
        return _findings;
    }

    private void BuildFpsFinding()
    {
        int count = 0, min = int.MaxValue, low = 0, critical = 0;
        double sum = 0, worst = 0;
        var ids = new List<long>();
        foreach (var m in _sources.Values)
        {
            if (m.FpsCount == 0) continue;
            count += m.FpsCount;
            min = Math.Min(min, m.FpsMin);
            low += m.LowFpsCount;
            critical += m.CriticalFpsCount;
            sum += m.FpsSum;
            worst = Math.Max(worst, m.WorstMspf);
            var sourceIds = m.LowFpsCount > 0 ? m.LowFpsIds : m.FpsIds;
            foreach (long id in sourceIds)
                if (ids.Count < 50) ids.Add(id);
        }
        if (count == 0) return;

        double average = sum / count;
        string description = FormattableString.Invariant(
            $"{count} FPS samples: average {average:0.0} FPS, minimum {min} FPS, worst frame time {worst:0.00} ms.");
        if (low > 0)
            description += critical > 0
                ? $" {low} sample(s) below 30 FPS, {critical} below 20 FPS."
                : $" {low} sample(s) below 30 FPS.";

        bool lowSeverity = low > 0;
        string title = lowSeverity
            ? FormattableString.Invariant($"Low Frame Rate ({low}x below 30 FPS)")
            : FormattableString.Invariant($"Frame Rate ({average:0.0} FPS avg)");
        _findings.Add(new AnalysisResult
        {
            AnalyzerName = Name,
            Title = title,
            Description = description,
            SuggestedFix = lowSeverity
                ? "Profile scripts, physics and draw calls; reduce per-frame allocations and expensive shaders until frames stay above 30 FPS."
                : null,
            Severity = critical > 0 ? LogLevel.Critical : lowSeverity ? LogLevel.Warning : LogLevel.Info,
            RelatedEntryIds = ids,
        });
    }

    private void BuildGpuFinding()
    {
        int count = 0;
        double sum = 0, max = 0;
        var ids = new List<long>();
        var passSums = new Dictionary<string, (double Sum, double Max, int Count)>(StringComparer.Ordinal);
        foreach (var m in _sources.Values)
        {
            if (m.GpuCount == 0) continue;
            count += m.GpuCount;
            sum += m.GpuSumMs;
            max = Math.Max(max, m.GpuMaxMs);
            foreach (long id in m.GpuIds)
                if (ids.Count < 50) ids.Add(id);
            foreach (var (name, stats) in m.Passes)
            {
                if (passSums.TryGetValue(name, out var existing))
                    passSums[name] = (existing.Sum + stats.SumMs, Math.Max(existing.Max, stats.MaxMs), existing.Count + stats.Count);
                else if (passSums.Count < MaxPassNames * 2)
                    passSums[name] = (stats.SumMs, stats.MaxMs, stats.Count);
            }
        }
        if (count == 0) return;

        (string Name, double AvgMs, double MaxMs)? top = null;
        foreach (var (name, p) in passSums)
        {
            double avg = p.Count == 0 ? 0 : p.Sum / p.Count;
            if (top is null || avg > top.Value.AvgMs || (Math.Abs(avg - top.Value.AvgMs) < 0.0001 && p.Max > top.Value.MaxMs))
                top = (name, avg, p.Max);
        }

        double averageMs = sum / count;
        string description = FormattableString.Invariant(
            $"{count} GPU profiles: average {averageMs:0.00} ms, worst {max:0.00} ms per frame.");
        if (top is { } pass)
            description += FormattableString.Invariant(
                $" Largest pass: {pass.Name} ({pass.AvgMs:0.00} ms avg, {pass.MaxMs:0.00} ms peak).");

        bool slow = averageMs > FrameBudgetMs || max > SlowGpuFrameMs;
        _findings.Add(new AnalysisResult
        {
            AnalyzerName = Name,
            Title = slow
                ? FormattableString.Invariant($"High GPU Frame Time ({averageMs:0.0} ms avg)")
                : FormattableString.Invariant($"GPU Profile ({averageMs:0.0} ms avg)"),
            Description = description,
            SuggestedFix = slow
                ? "Reduce draw calls and the cost of the dominant render pass (shadows, glow, transparency or post-processing)."
                : null,
            Severity = slow ? LogLevel.Warning : LogLevel.Info,
            RelatedEntryIds = ids,
        });
    }

    private void BuildBenchmarkFinding()
    {
        int count = 0;
        double sum = 0, max = 0;
        var ids = new List<long>();
        var phases = new Dictionary<string, (double Sum, double Max)>(StringComparer.Ordinal);
        foreach (var m in _sources.Values)
        {
            if (m.BenchmarkCount == 0) continue;
            count += m.BenchmarkCount;
            sum += m.BenchmarkSumSeconds;
            max = Math.Max(max, m.BenchmarkMaxSeconds);
            foreach (long id in m.BenchmarkIds)
                if (ids.Count < 50) ids.Add(id);
            foreach (var (name, value) in m.BenchmarkPhases)
            {
                if (phases.TryGetValue(name, out var existing))
                    phases[name] = (existing.Sum + value.Sum, Math.Max(existing.Max, value.Max));
                else if (phases.Count < MaxPassNames * 2)
                    phases[name] = value;
            }
        }
        if (count == 0) return;

        (string Name, double Avg, double Max)? slowest = null;
        foreach (var (name, value) in phases)
        {
            double avg = value.Sum / count;
            if (slowest is null || avg > slowest.Value.Avg)
                slowest = (name, avg, value.Max);
        }

        double totalAvg = sum / count;
        string description = FormattableString.Invariant(
            $"{count} benchmark run(s): average total {totalAvg:0.000} s, worst {max:0.000} s.");
        if (slowest is { } phase)
            description += FormattableString.Invariant(
                $" Slowest phase: {phase.Name} ({phase.Avg:0.000} s avg, {phase.Max:0.000} s max).");

        bool slow = totalAvg > 10.0 || max > 10.0;
        _findings.Add(new AnalysisResult
        {
            AnalyzerName = Name,
            Title = FormattableString.Invariant($"Engine Benchmark ({totalAvg:0.000} s)"),
            Description = description,
            SuggestedFix = slow
                ? "Compare the slowest phase with a baseline and optimize the scene, import or editor startup work it measures."
                : null,
            Severity = slow ? LogLevel.Warning : LogLevel.Info,
            RelatedEntryIds = ids,
        });
    }

    private void BuildCurves()
    {
        _curves.Clear();
        foreach (var m in _sources.Values)
        {
            var source = new MetricSource(m.FilePath, $"{m.FileName} — Godot", "#FF4FC3B5");
            AddSeries(source, "FPS", MetricUnit.Count, m.FpsSamples);
            AddSeries(source, "Frame Time", MetricUnit.Seconds, m.FrameTimeSamples);
            AddSeries(source, "GPU Total", MetricUnit.Seconds, m.GpuTotalSamples);

            foreach (var pass in m.Passes
                         .Where(p => p.Value.Samples.Count > 0)
                         .OrderByDescending(p => p.Value.MaxMs)
                         .ThenBy(p => p.Key, StringComparer.Ordinal)
                         .Take(MaxCurvePasses))
                AddSeries(source, "GPU " + pass.Key, MetricUnit.Seconds, pass.Value.Samples);

            if (source.Series.Count > 0) _curves.Add(source);
        }
    }

    private static void AddSeries(MetricSource source, string name, MetricUnit unit,
                                  List<(long Ticks, float Value)> samples)
    {
        if (samples.Count == 0) return;
        var series = new MetricSeries(name, string.Empty, unit, samples.Count);
        foreach (var (ticks, value) in samples) series.Append(ticks, value);
        if (series.Count > 0) source.Add(series);
    }
}
