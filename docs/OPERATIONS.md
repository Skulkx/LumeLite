# Operations, Development and Troubleshooting

## Prerequisites

- Windows 10/11 (win-x64)
- .NET SDK 10 for building; to run the release ZIPs, the .NET 10 Runtime
  (for WPF the .NET 10 Desktop Runtime)
- Optional: Windows Terminal for the TUI, Nerd Font for symbol display
- Optional: `relog.exe` from Windows for `.blg` metric sources (included in the
  system directory)

## Starting

- **WPF:** Start `LumeLite.exe` and drag files into it or open them via
  "Open files…". File paths can also be passed as command-line
  arguments. User guide: [Install WPF](https://github.com/Skulkx/LumeLite/wiki/Install-WPF).
- **TUI:** `dotnet run --project TUI -- <file>...` or the release artifact
  `LumeLite-<version>-tui-win-x64.zip`. The TUI has its own
  key help (`F1`/`?`); the user manual is the wiki page
  [TUI Guide](https://github.com/Skulkx/LumeLite/wiki/TUI-Guide). Developer notes
  are in [`TUI/README.md`](../TUI/README.md).
- **PowerShell:** Requires PowerShell 7.6+ (module targets .NET 10). Unpack the release artifact
  `LumeLite-<version>-powershell-win-x64.zip` (it includes the module and all parser plugins) and
  import its manifest, or use the local build output during development. Load files before
  querying, e.g.
  `Import-Module .\LumeLite.PowerShell\LumeLite.PowerShell.psd1`,
  `Open-LogFile .\app.log`, then
  `Get-LogEntries -Level Error -Pattern timeout | Export-Log -Path .\out.csv -Format Csv`.
  The module uses the same Core composition and parser plugin loader as WPF/TUI, so all
  15 parsers and all analyzer factories are available. The user manual is the wiki page
  [PowerShell Guide](https://github.com/Skulkx/LumeLite/wiki/PowerShell-Guide) with the
  [cmdlet reference](https://github.com/Skulkx/LumeLite/wiki/PowerShell-Cmdlet-Reference);
  developer notes are in [`PowerShell/README.md`](../PowerShell/README.md).
  `Open-LogFile` loads into the session store and outputs `LogSource` summaries; entries are
  streamed lazily by `Get-LogEntries` / `Search-Log`. `Close-LogFile` releases sources.

## Building and testing

```pwsh
dotnet restore LumeLite.slnx --locked-mode
dotnet restore Tests/LumeLite.Tests.csproj --locked-mode
dotnet restore Tests.Tui/LumeLite.TuiTests.csproj --locked-mode

dotnet build LumeLite.slnx -c Release --no-restore -warnaserror
dotnet build Tests/LumeLite.Tests.csproj -c Release --no-restore -warnaserror
dotnet build Tests.Tui/LumeLite.TuiTests.csproj -c Release --no-restore -warnaserror

dotnet test Tests/LumeLite.Tests.csproj --filter "Category!=Performance"
dotnet test Tests.Tui/LumeLite.TuiTests.csproj
# Optional, writes up to 800 MB temp files:
dotnet test Tests/LumeLite.Tests.csproj --filter "Category=Performance"
```

The first WPF build creates the synthetic sample logs as needed via
`samples/generate-samples.ps1` (three text formats plus Android Logcat). The
generated files are gitignored; real device dumps such as
`samples/real-S20fe-logcat.log` also remain exclusively local.

## Plugins and release artifacts

- Parser plugins are located under `Plugins/Parser*`; the build copies them to
  `plugins/<AssemblyName>/<AssemblyName>.dll` next to the exe.
- Release ZIPs: `LumeLite-<version>-wpf-win-x64.zip`,
  `LumeLite-<version>-tui-win-x64.zip`, `LumeLite-<version>-powershell-win-x64.zip` and per
  plugin `<AssemblyName>-<version>-win-x64.zip`. The release pipeline publishes only
  after tag `vX.Y.Z` and checks build, tests, ZIP contents and SHA256SUMS.
- The PowerShell ZIP contains the module with all parser plugins under `plugins/`; WPF and TUI
  need the desired parser plugin ZIPs unpacked into their application folder.
- Without `ParserUniversalText`, unknown text files fail with a clear
  message; for a fallback this plugin must be unpacked.
- **Plugins are executable code:** Only unpack into the
  program folder from a trustworthy source.

## Sessions, paths and temp files

- WPF: `%APPDATA%\LumeLite\session.json`
- TUI: `%APPDATA%\LumeLite\tui-session.json`
- Large sessions over 4 MiB or with too deep JSON nesting are treated as
  empty and do not prevent startup.
- Temp files: UTF-16 transcodings and `relog` CSV outputs are located in
  `%TEMP%` (`mlv2-*.u8`, `mlv2-relog-*.csv`) and are cleaned up when the source is closed
  or on exit. After a hard crash they may remain.
- Exports overwrite the target file; CSV neutralizes cells that start with `=`, `+`, `-`,
  `@`, tab or line break with a leading apostrophe.

## Troubleshooting

| Symptom | Cause / Solution |
|---|---|
| File rejected as too large when opening | The message says the file is over 32 GB and individual files above 32 GB are not supported; the 35-bit record offset limit does not allow a larger single file. |
| Unknown text format | `ParserUniversalText` is missing in the `plugins` folder or the format is not claimed by any loaded parser. |
| `relog.exe` not found / conversion failed | Check Windows system tools/`relog.exe` in the system directory; `.blg` hints are displayed as source. |
| Plugin is not loaded | Check folder structure `plugins/<Name>/<Name>.dll`; faulty plugins generate a status message and the rest continues to start. |
| EVTX file cannot be opened | Missing permission or corrupted file; Windows `EventLogReader` reports the error on load. |
| TUI shows replacement symbols | Set a Nerd Font in the terminal; the text labels remain readable. |
| Huge log file loads slowly | Prefer span path (CMTrace, Logcat, Universal Text); legacy formats work but generate more allocations. |

Security-relevant notes, residual risks and reporting channels are in
[`SECURITY.md`](../SECURITY.md).
