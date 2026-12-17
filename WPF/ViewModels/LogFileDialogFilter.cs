using LumeLite.Core.Interfaces;

namespace LumeLite.WPF.ViewModels;

/// <summary>
/// Builds the filter list for the WPF open-file dialog from the parsers that are actually
/// loaded. Parser plugins are optional, so filters for absent formats must not be offered.
/// Metric sources are built into WPF and stay available even without any parser plugin.
/// </summary>
public static class LogFileDialogFilter
{
    private static readonly string[] MetricExtensions = [".csv", ".blg"];

    public static string Build(IEnumerable<ILogParser> parsers)
    {
        var parserFilters = new List<(string Label, List<string> Extensions)>();
        var allExtensions = new List<string>();
        var seenAll = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddAll(IEnumerable<string> extensions)
        {
            foreach (string ext in extensions)
                if (seenAll.Add(ext)) allExtensions.Add(ext);
        }

        AddAll(MetricExtensions);

        foreach (ILogParser parser in parsers)
        {
            List<string> extensions = NormalizeExtensions(parser.SupportedExtensions);
            if (extensions.Count == 0) continue;

            AddAll(extensions);
            string pattern = string.Join(";", extensions.Select(e => "*" + e));
            string extensionList = string.Join(", ", extensions.Select(e => "*" + e));
            parserFilters.Add(($"{parser.Name} ({extensionList})", extensions));
        }

        var entries = new List<string>();
        if (parserFilters.Count > 0)
        {
            string allPattern = string.Join(";", allExtensions.Select(e => "*" + e));
            entries.Add($"All Supported Log Files|{allPattern}");
            entries.Add("Performance Logs (*.csv, *.blg)|*.csv;*.blg");
            foreach ((string label, List<string> extensions) in parserFilters)
                entries.Add($"{label}|{string.Join(";", extensions.Select(e => "*" + e))}");
            entries.Add("All Files (*.*)|*.*");
        }
        else
        {
            // Without parser plugins no log format is selectable, so do not hide non-metric
            // files behind the metric filter that would otherwise be the first entry.
            entries.Add("All Files (*.*)|*.*");
            entries.Add("Performance Logs (*.csv, *.blg)|*.csv;*.blg");
        }

        return string.Join("|", entries);
    }

    private static List<string> NormalizeExtensions(IEnumerable<string> extensions)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string raw in extensions)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            string ext = raw.StartsWith('.') ? raw.ToLowerInvariant() : "." + raw.ToLowerInvariant();
            if (seen.Add(ext)) result.Add(ext);
        }
        return result;
    }
}
