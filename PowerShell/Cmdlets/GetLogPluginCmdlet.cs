using System.Management.Automation;
using LumeLite.PowerShell.Infrastructure;

namespace LumeLite.PowerShell.Cmdlets;

[Cmdlet(VerbsCommon.Get, "LogPlugin")]
[OutputType(typeof(LoadedPluginInfo))]
public class GetLogPluginCmdlet : PSCmdlet
{
    protected override void EndProcessing()
    {
        foreach (LoadedPluginInfo plugin in ServiceLocator.GetPlugins()) WriteObject(plugin);
        foreach (string status in ServiceLocator.PluginStatusMessages) WriteWarning(status);
    }
}
