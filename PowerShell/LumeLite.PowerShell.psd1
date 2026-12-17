@{
    RootModule           = 'LumeLite.PowerShell.dll'
    ModuleVersion        = '1.0.0'
    GUID                 = 'b1f7c0de-6c2b-4ef1-9b57-3f1a2d4c8e91'
    Author               = 'LumeLite'
    CompanyName          = 'LumeLite'
    Description          = 'Read, filter, analyze and export log files with LumeLite Core.'
    PowerShellVersion    = '7.6'
    CompatiblePSEditions = @('Core')
    FormatsToProcess     = @('LumeLite.PowerShell.ps1xml')
    CmdletsToExport      = @(
        'Open-LogFile',
        'Get-LogEntries',
        'Search-Log',
        'Get-LogStatistics',
        'Export-Log',
        'Get-LogSource',
        'Close-LogFile',
        'Get-LogAnalysis',
        'Get-LogTimeline',
        'Get-LogParser',
        'Get-LogPlugin'
    )
    FunctionsToExport    = @()
    VariablesToExport    = @()
    AliasesToExport      = @()
    PrivateData          = @{
        PSData = @{
            Tags = @('Log', 'Logs', 'Analysis')
        }
    }
}
