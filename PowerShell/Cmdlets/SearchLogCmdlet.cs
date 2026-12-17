using System.Management.Automation;
using System.Text.RegularExpressions;
using LumeLite.Core.Models;
using LumeLite.Core.Services;

namespace LumeLite.PowerShell.Cmdlets;

[Cmdlet(VerbsCommon.Search, "Log")]
[OutputType(typeof(LogEntry))]
public class SearchLogCmdlet : PSCmdlet
{
    [Parameter(ValueFromPipeline = true, Mandatory = true)]
    public LogEntry[]? InputObject { get; set; }

    [Parameter(Mandatory = true, Position = 0)]
    public string Pattern { get; set; } = string.Empty;

    [Parameter]
    public SwitchParameter UseRegex { get; set; }

    protected override void ProcessRecord()
    {
        if (InputObject == null) return;
        Regex? rx = null;
        if (UseRegex.IsPresent)
        {
            try { rx = new Regex(Pattern, RegexOptions.IgnoreCase, RegexTimeout.Default); }
            catch (Exception ex)
            {
                WriteError(new ErrorRecord(ex, "InvalidRegex", ErrorCategory.InvalidArgument, Pattern));
                return;
            }
        }

        try
        {
            foreach (var e in InputObject)
            {
                bool match = rx != null
                    ? rx.IsMatch(e.Message) || rx.IsMatch(e.RawLine)
                    : e.Message.Contains(Pattern, StringComparison.OrdinalIgnoreCase)
                      || e.RawLine.Contains(Pattern, StringComparison.OrdinalIgnoreCase);
                if (match) WriteObject(e);
            }
        }
        catch (RegexMatchTimeoutException ex)
        {
            WriteError(new ErrorRecord(ex, "RegexTimeout", ErrorCategory.OperationTimeout, Pattern));
        }
    }
}
