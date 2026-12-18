# LumeLite PowerShell module (developer notes)

The user manual for the PowerShell module lives in the wiki:

- [PowerShell Guide](https://github.com/Skulkx/LumeLite/wiki/PowerShell-Guide) – loading, querying, analysis, export and practical recipes
- [PowerShell Cmdlet Reference](https://github.com/Skulkx/LumeLite/wiki/PowerShell-Cmdlet-Reference) – every cmdlet, parameter and shared filter option
- [Install PowerShell](https://github.com/Skulkx/LumeLite/wiki/Install-PowerShell) – requirements and release setup

This file only keeps notes for working on the module code.

## Module facts

- Binary PowerShell module for Windows, targeting `net10.0-windows`; requires PowerShell 7.6 or
  newer. Manifest: `LumeLite.PowerShell.psd1`; formatting metadata: `LumeLite.PowerShell.ps1xml`.
- Composed with `AddLogViewerCore` (analyzer factories, `LogService`, `SearchService`) and the
  shared `PluginLoader` in `Infrastructure/ServiceLocator.cs`. Parser plugins are loaded from
  `plugins/<Name>/<Name>.dll` next to `LumeLite.PowerShell.dll`; the release ZIP bundles all parser
  plugins. `Get-LogParser` and `Get-LogPlugin` expose the loaded plugins and load diagnostics.
- The module has no metric store and no plugin toolbar, so the WPF-only `PerfCounterRecorder`
  plugin fails to initialize there and is reported as a load warning. Parser plugins work in all
  three hosts.
- Plugin discovery is lazy and cached for the lifetime of the PowerShell process. After adding or
  replacing a plugin, start a fresh PowerShell session.

## Build and try it

```pwsh
dotnet build PowerShell/LumeLite.PowerShell.csproj -c Release
Import-Module .\PowerShell\bin\Release\net10.0-windows\LumeLite.PowerShell.psd1
Get-LogParser | Select-Object -First 5 Name, Priority
Get-LogPlugin
```

A local build copies the parser plugins into the module output via `build/ParserPlugins.targets`.
Cmdlet implementations live under `Cmdlets/`. There is no dedicated PowerShell test project; verify
changes through the module against the synthetic logs in `samples/` or the wiki's `assets/demo/`.
