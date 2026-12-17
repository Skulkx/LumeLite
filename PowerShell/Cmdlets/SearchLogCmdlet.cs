using System.Management.Automation;
using System.Text.RegularExpressions;
using LumeLite.Core.Models;
using LumeLite.Core.Services;
using LumeLite.PowerShell.Infrastructure;

namespace LumeLite.PowerShell.Cmdlets;

/// <summary>
/// Searches Message and RawLine of entries. With pipeline input it searches those entries;
/// without pipeline input it streams all entries from the loaded store.
/// </summary>
[Cmdlet(VerbsCommon.Search, "Log")]
[OutputType(typeof(LogEntry))]
public class SearchLogCmdlet : PSCmdlet
{
    [Parameter(ValueFromPipeline = true)]
    public LogEntry[]? InputObject { get; set; }

    [Parameter(Mandatory = true, Position = 0)]
    public string Pattern { get; set; } = string.Empty;

    [Parameter]
    public SwitchParameter UseRegex { get; set; }

    private Regex? _rx;
    private bool _patternFailed;
    private bool _storeSearched;

    protected override void BeginProcessing()
    {
        if (!UseRegex.IsPresent) return;
        try
        {
            _rx = new Regex(Pattern, RegexOptions.IgnoreCase, RegexTimeout.Default);
        }
        catch (Exception ex)
        {
            WriteError(new ErrorRecord(ex, "InvalidRegex", ErrorCategory.InvalidArgument, Pattern));
            _patternFailed = true;
        }
    }

    protected override void ProcessRecord()
    {
        if (_patternFailed) return;

        if (InputObject is not null)
        {
            try
            {
                foreach (LogEntry entry in InputObject)
                {
                    if (IsMatch(entry)) WriteObject(entry);
                }
            }
            catch (RegexMatchTimeoutException ex)
            {
                WriteError(new ErrorRecord(ex, "RegexTimeout", ErrorCategory.OperationTimeout, Pattern));
                _patternFailed = true;
            }
            return;
        }

        if (MyInvocation.ExpectingInput || _storeSearched) return;
        _storeSearched = true;

        LogService logService = ServiceLocator.GetLogService();
        if (!LogQuery.EnsureLoaded(this, logService)) return;

        try
        {
            foreach (LogEntry entry in logService.Store.MaterializeAll())
            {
                if (IsMatch(entry)) WriteObject(entry);
            }
        }
        catch (RegexMatchTimeoutException ex)
        {
            WriteError(new ErrorRecord(ex, "RegexTimeout", ErrorCategory.OperationTimeout, Pattern));
        }
    }

    private bool IsMatch(LogEntry entry)
    {
        if (_rx is not null)
            return _rx.IsMatch(entry.Message) || _rx.IsMatch(entry.RawLine);

        return entry.Message.Contains(Pattern, StringComparison.OrdinalIgnoreCase)
               || entry.RawLine.Contains(Pattern, StringComparison.OrdinalIgnoreCase);
    }
}
