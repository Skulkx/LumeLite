using System.Management.Automation;
using LumeLite.Core.Interfaces;
using LumeLite.Core.Services;
using LumeLite.PowerShell.Infrastructure;

namespace LumeLite.PowerShell.Cmdlets;

[Cmdlet(VerbsCommon.Get, "LogParser")]
[OutputType(typeof(ILogParser))]
public class GetLogParserCmdlet : PSCmdlet
{
    [Parameter(Position = 0)]
    public string[]? Name { get; set; }

    protected override void ProcessRecord()
    {
        IParserRegistry registry = ServiceLocator.GetParserRegistry();
        foreach (ILogParser parser in registry.Parsers)
        {
            if (Name is { Length: > 0 } && !LogQuery.MatchesName(parser.Name, Name)) continue;
            WriteObject(parser);
        }
    }
}
