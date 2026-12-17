# LumeLite PowerShell module

Binary PowerShell module for Windows on `LumeLite.Core`. It uses the same composition
(`AddLogViewerCore`: analyzer factories, `LogService`, `SearchService`) and the same
`PluginLoader` as WPF and TUI. The parser plugins are copied to `plugins/<Name>/` next to
`LumeLite.PowerShell.dll`; all 15 parsers and all general/Android analyzers are available.

Prerequisites: Windows, PowerShell 7.6 or newer (the module targets .NET 10).

## Loading

From the release ZIP (includes the module, dependencies and all parser plugins):

```pwsh
Expand-Archive .\LumeLite-1.0.0-powershell-win-x64.zip -DestinationPath .\LumeLite.PowerShell
Import-Module .\LumeLite.PowerShell\LumeLite.PowerShell.psd1
Get-LogParser   # loaded parsers from the bundled plugin folder
Get-LogPlugin   # loaded plugins and load diagnostics
```

From a local build:

```pwsh
Import-Module .\PowerShell\bin\Release\net10.0-windows\LumeLite.PowerShell.psd1
Get-LogParser
Get-LogPlugin
```

If the `plugins` folder is missing next to the module, `Get-LogParser` is empty and opening
files fails with a clear "Universal Text" fallback message. A local build and the release ZIP
create the folder via `build/ParserPlugins.targets`.

## Cmdlets

| Cmdlet | Purpose |
|---|---|
| `Open-LogFile` | Indexes files into the shared `LogStore` and outputs one `LogSource` per file. `-LiveMode` watches text files for appends. |
| `Get-LogSource` | Lists loaded sources (`-Path` accepts names or wildcards). |
| `Close-LogFile` | Removes sources and releases their mapped files (`-Path`, `-All`, `-PassThru`). |
| `Get-LogEntries` | Streams entries from the loaded store (one `FilterEngine` pass, lazy materialisation) or filters pipeline `LogEntry` objects. `-Color` renders ANSI-colored lines by level and highlights `-Pattern`/`-Highlight` matches (strings, not objects). |
| `Search-Log` | Searches `Message` and `RawLine` with a substring or `-UseRegex`, on the store or pipeline input. |
| `Get-LogStatistics` | Aggregated statistics; store mode runs `StatisticsService.Compute(LogScanContext, sources)` without materialising entries. |
| `Get-LogAnalysis` | Runs all record analyzers in one store scan (`LogService.RunAnalysis`). `-Analyzer` filters by name/wildcard. |
| `Get-LogTimeline` | Returns rendered timeline bars (plain text by default, ANSI colors with `-Color`; `-Width` sets bar width, `-Ascii` forces ASCII fill chars, `-AsObject` returns raw buckets). |
| `Export-Log` | Exports to CSV, TXT or HTML. Store mode applies filters and streams matching entries; header metadata is written. |
| `Get-LogParser` | Lists available parsers (name, description, extensions, priority). |
| `Get-LogPlugin` | Lists loaded plugins and reports load warnings. |

Shared filter parameters of `Get-LogEntries`, `Get-LogTimeline` and `Export-Log`:

- `-Level Error,Warning` — any listed level (omitted: all)
- `-Pattern 'timeout'` — case-insensitive substring; a leading `!` negates (`-Pattern '!debug'`)
- `-After`, `-Before` — inclusive local times; entries without timestamps pass
- `-Source 'app.log'`, `-Source '*.json'` — restrict to loaded sources by path, file name or wildcard

`Get-LogEntries -Color` colorizes lines by level (Critical bold red, Error red, Warning yellow,
Info cyan, Debug green, Trace gray, Unknown magenta). Positive `-Pattern` matches and additional
`-Highlight 'term1','term2'` substrings are highlighted in the message. Colored mode emits ANSI
strings for terminal display, not `LogEntry` objects; do not pipe it into `Export-Log`.
`Get-LogTimeline` always renders bars: plain bars without ANSI codes by default, colored bars
with `-Color`. Error, warning and normal segments use different fill densities (Unicode
`█▓▒░·` or ASCII `*xo+-` when the console encoding cannot represent the block glyphs or
`-Ascii` is set). Use `-AsObject` for the raw `LogTimelineBucket` objects.

## Examples

```pwsh
# Load files once; entries are only materialised when queried
Open-LogFile .\samples\sample-app-universal.log, .\samples\sample-service-jsonlines.json

# Filter on the store, stream matches into an export
Get-LogEntries -Level Error,Critical -Pattern 'timeout' -Source '*.json' |
    Export-Log -Path .\errors.csv -Format Csv

# Store-mode export (no pipeline buffering; streams matching entries with metadata header)
Export-Log -Path .\errors.html -Format Html -Level Error -After '2026-08-03 09:00:00'

# Statistics and analysis findings
Get-LogStatistics | Format-List
Get-LogAnalysis -Analyzer 'Known*' | Format-List Severity, AnalyzerName, Title

# Timeline bars in local time: plain by default, colored with -Color, raw buckets via -AsObject
Get-LogTimeline -BucketCount 48
Get-LogTimeline -BucketCount 48 -Color -Width 60
Get-LogTimeline -BucketCount 8 -Ascii
Get-LogTimeline -BucketCount 48 -AsObject | Format-Table

# Colored terminal output with level colors and highlighted matches
Get-LogEntries -Level Warning,Error -Color | Select-Object -First 20
Get-LogEntries -Level Error -Pattern timeout -Color -Highlight 'refused','retry' | Select-Object -First 20

# Pipeline mode still works for materialised entries
Open-LogFile .\app.log | Out-Null
Get-LogEntries | Select-Object -First 100 | Search-Log -Pattern 'refused'

Close-LogFile -All
```
