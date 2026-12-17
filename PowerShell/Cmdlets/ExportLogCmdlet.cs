using System.Management.Automation;
using LumeLite.Core.Models;
using LumeLite.Core.Services;
using LumeLite.Core.Storage;
using LumeLite.PowerShell.Infrastructure;

namespace LumeLite.PowerShell.Cmdlets;

[Cmdlet(VerbsData.Export, "Log")]
public class ExportLogCmdlet : StoreFilterCmdlet
{
    [Parameter(ValueFromPipeline = true)]
    public LogEntry[]? InputObject { get; set; }

    [Parameter(Mandatory = true)]
    public string Path { get; set; } = string.Empty;

    [Parameter]
    [ValidateSet("Csv", "Txt", "Html")]
    public string Format { get; set; } = "Txt";

    private readonly List<LogEntry> _buffered = new();
    private bool _storeModeHandled;

    protected override void ProcessRecord()
    {
        if (FilterFailed) return;

        if (InputObject is not null)
        {
            foreach (LogEntry entry in InputObject)
            {
                if (LogQuery.MatchesEntry(entry, Level, Pattern, FilterTimeRange, Source))
                    _buffered.Add(entry);
            }
            return;
        }

        if (MyInvocation.ExpectingInput || _storeModeHandled) return;
        _storeModeHandled = true;

        LogService logService = ServiceLocator.GetLogService();
        if (!LogQuery.EnsureLoaded(this, logService)) return;
        if (!TryBuildStoreQuery(logService, out StoreQuery query)) return;

        FilterResult result = query.Execute();
        int[] indices = query.SelectIndices(result);

        ExportMetadata metadata = new()
        {
            FilterText = Pattern,
            Severity = FormatSeverity(Level),
            TimeRange = FormatTimeRange(After, Before),
            Sources = SelectSourceNames(logService),
            ExportedCount = indices.Length,
            ShownCount = indices.Length,
            TotalCount = logService.Store.TotalCount,
            IsSelection = false,
        };

        ExportEntries(query.Enumerate(indices), metadata);
    }

    protected override void EndProcessing()
    {
        if (_storeModeHandled || FilterFailed) return;
        ExportEntries(_buffered, metadata: null);
    }

    private void ExportEntries(IEnumerable<LogEntry> entries, ExportMetadata? metadata)
    {
        try
        {
            string fullPath = SessionState.Path.GetUnresolvedProviderPathFromPSPath(Path);
            ExportFormat format = Format switch
            {
                "Csv"  => ExportFormat.Csv,
                "Html" => ExportFormat.Html,
                _      => ExportFormat.Txt
            };

            ExportService svc = ServiceLocator.GetExportService();
            svc.ExportAsync(entries, fullPath, format, metadata).GetAwaiter().GetResult();
            WriteVerbose($"Exported entries to {fullPath}");
        }
        catch (Exception ex)
        {
            WriteError(new ErrorRecord(ex, "ExportFailed", ErrorCategory.WriteError, Path));
        }
    }

    private static string FormatSeverity(LogLevel[]? levels)
        => levels is not { Length: > 0 } ? "All" : string.Join(", ", levels.Distinct());

    private static string FormatTimeRange(DateTime? after, DateTime? before)
    {
        if (!after.HasValue && !before.HasValue) return "All";
        string start = after?.ToString("yyyy-MM-dd HH:mm:ss") ?? "…";
        string end = before?.ToString("yyyy-MM-dd HH:mm:ss") ?? "…";
        return $"{start} – {end}";
    }

    private IReadOnlyList<string> SelectSourceNames(LogService logService)
        => logService.GetSources()
            .Where(source => Source is not { Length: > 0 } || LogQuery.SourceMatches(source.FilePath, Source))
            .Select(source => source.DisplayName)
            .ToList();
}
