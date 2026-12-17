using System.Management.Automation;
using LumeLite.Core.Models;
using LumeLite.Core.Services;
using LumeLite.Core.Storage;

namespace LumeLite.PowerShell.Infrastructure;

/// <summary>
/// Shared translation of PowerShell filter parameters into Core filter primitives. The store
/// path uses <see cref="FilterSpec"/> + <see cref="FilterEngine"/>; the pipeline path filters
/// already materialised <see cref="LogEntry"/> objects with the same semantics.
/// </summary>
internal static class LogQuery
{
    public static uint LevelMask(IEnumerable<LogLevel>? levels)
    {
        if (levels is null) return FilterSpec.AllLevels;
        uint mask = 0;
        foreach (LogLevel level in levels) mask |= 1u << (int)level;
        return mask == 0 ? FilterSpec.AllLevels : mask;
    }

    public static long ToUtcTicks(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => value.Ticks,
        DateTimeKind.Local => value.ToUniversalTime().Ticks,
        _ => DateTime.SpecifyKind(value, DateTimeKind.Local).ToUniversalTime().Ticks,
    };

    public static TimeRange? BuildTimeRange(DateTime? after, DateTime? before, out string? error)
    {
        error = null;
        if (!after.HasValue && !before.HasValue) return null;

        long start = after.HasValue ? ToUtcTicks(after.Value) : 0;
        long end = before.HasValue ? ToUtcTicks(before.Value) : DateTime.MaxValue.Ticks;
        if (end < start)
        {
            error = "-Before must not be earlier than -After.";
            return null;
        }
        return new TimeRange(start, end);
    }

    public static (string? Text, bool Negate) ParseTextFilter(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return (null, false);
        bool negate = raw.StartsWith('!');
        string body = negate ? raw[1..] : raw;
        return string.IsNullOrWhiteSpace(body) ? (null, false) : (body, negate);
    }

    public static bool MatchesEntry(LogEntry entry, IReadOnlyCollection<LogLevel>? levels,
        string? pattern, TimeRange? timeRange, string[]? sourcePatterns)
    {
        if (levels is { Count: > 0 } && !levels.Contains(entry.Level)) return false;

        if (timeRange is TimeRange range && entry.Timestamp.HasValue)
        {
            long ticks = ToUtcTicks(entry.Timestamp.Value);
            if (ticks < range.StartUtcTicks || ticks > range.EndUtcTicks) return false;
        }

        var (text, negate) = ParseTextFilter(pattern);
        if (text is not null)
        {
            bool hit = entry.RawLine.Contains(text, StringComparison.OrdinalIgnoreCase)
                       || entry.Message.Contains(text, StringComparison.OrdinalIgnoreCase)
                       || (entry.Category?.Contains(text, StringComparison.OrdinalIgnoreCase) ?? false);
            if (hit == negate) return false;
        }

        if (sourcePatterns is { Length: > 0 } && !SourceMatches(entry.SourceFile, sourcePatterns))
            return false;
        return true;
    }

    public static bool SourceMatches(string filePath, string[] patterns)
    {
        string fileName = Path.GetFileName(filePath);
        foreach (string raw in patterns)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            if (string.Equals(raw, filePath, StringComparison.OrdinalIgnoreCase)
                || string.Equals(raw, fileName, StringComparison.OrdinalIgnoreCase)) return true;

            if (!WildcardPattern.ContainsWildcardCharacters(raw))
            {
                string candidate;
                try { candidate = Path.GetFullPath(raw); }
                catch { candidate = raw; }
                if (string.Equals(candidate, filePath, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(Path.GetFileName(candidate), fileName, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            else
            {
                var wildcard = new WildcardPattern(raw, WildcardOptions.IgnoreCase);
                if (wildcard.IsMatch(filePath) || wildcard.IsMatch(fileName)) return true;
            }
        }
        return false;
    }

    public static bool MatchesName(string value, string[] patterns)
    {
        foreach (string raw in patterns)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            if (string.Equals(raw, value, StringComparison.OrdinalIgnoreCase)) return true;
            if (!WildcardPattern.ContainsWildcardCharacters(raw))
            {
                if (value.Contains(raw, StringComparison.OrdinalIgnoreCase)) return true;
            }
            else if (new WildcardPattern(raw, WildcardOptions.IgnoreCase).IsMatch(value))
            {
                return true;
            }
        }
        return false;
    }

    public static bool EnsureLoaded(PSCmdlet cmdlet, LogService logService)
    {
        if (logService.GetSources().Count > 0) return true;
        cmdlet.WriteError(new ErrorRecord(
            new InvalidOperationException("No log files are loaded. Use Open-LogFile first."),
            "NoSources", ErrorCategory.ObjectNotFound, null));
        return false;
    }
}

/// <summary>One cached store query: a <see cref="FilterSpec"/> plus optional source selection.</summary>
public sealed class StoreQuery
{
    public StoreQuery(LogStore store, FilterSpec spec, HashSet<int>? allowedSlices)
    {
        Store = store;
        Spec = spec;
        AllowedSlices = allowedSlices;
    }

    public LogStore Store { get; }
    public FilterSpec Spec { get; }
    public HashSet<int>? AllowedSlices { get; }

    public FilterResult Execute() => FilterEngine.Apply(Store, Spec);

    public int[] SelectIndices(FilterResult result)
    {
        if (AllowedSlices is null) return result.Indices;

        var selected = new List<int>(result.Count);
        foreach (int orderIndex in result.Indices)
        {
            if (AllowedSlices.Contains(Store.SliceAt(orderIndex).SliceIndex))
                selected.Add(orderIndex);
        }
        return selected.ToArray();
    }

    public IEnumerable<LogEntry> Enumerate(int[] orderIndices)
    {
        foreach (int orderIndex in orderIndices)
            yield return Store.MaterializeAt(orderIndex);
    }
}
