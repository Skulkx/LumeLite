# Architecture

LumeLite is a local Windows application for large log files: WPF is the
primary interface, TUI an interactive terminal interface, PowerShell a thin
binding to the same Core. The data path is designed for few copies and a low
memory footprint.

## Data path

1. **Open file:** `MappedLogFile` checks the size (maximum 32 GB per file),
   detects UTF-8/UTF-16/BOM and maps text files read-only via a
   memory-mapped file. UTF-16 is transcoded once to UTF-8 into a temp file;
   invalid UTF-8 falls back to Latin-1.
2. **Index:** `SliceIndexer` splits the bytes into blocks at record boundaries (maximum
   1 GB per block) and parses them in parallel. Span parsers (`CmTrace`, `Logcat`,
   `Universal Text`, `Godot`) read directly from the byte span and allocate no string per
   line; legacy parsers are attached via `LegacyParserAdapter`.
3. **Record storage:** `LogFileSlice` holds a fixed 40-byte record per entry
   (`LogRecord`, verified by `RecordIsExactly40Bytes`) with offsets into the
   mapped file, level, timestamp, line number and interned string IDs. The
   file offset is 35 bits wide (`RawPosition`): the lower 32 bits are in
   `RawOffset`, the upper three bits in the upper three bits of `Flags`. `LogStore`
   holds the global chronological order across all sources.
4. **Filter and display:** `FilterEngine` computes the
   filtered rows, timeline buckets and scrollbar density in one pass. `VirtualizedEntryList`
   materialises only the visible `LogEntry` rows.
5. **Analyze and export:** Analyzers run on the record level via `LogScanContext`;
   `LogService.RunAnalysis` runs all registered analyzers in one scan and then drops generic
   pattern or repetition findings (`IGenericRecordAnalyzer`) whose linked entries are all
   already covered by a format/domain analyzer (`ISpecificRecordAnalyzer`); uncovered generic
   findings stay visible. `ExportService` streams CSV/TXT/HTML directly from the enumeration
   source without fully materialising the hit list.

## Components

| Area | Responsibility |
|---|---|
| `Core/Storage` | Memory-mapped file, block indexing, 40-byte records, global store, filter engine, time grid |
| `Core/Services` | File/source management, search, highlights, sessions, export, statistics, filter and parser registry |
| `Core/Analyzers` | Shared analyzer support (`SignalCounter`, `AnalyzerFinding`, `GenericFindingSuppressor`); concrete analyzers live in the plugin assemblies |
| `Plugins/AnalyzerCommon` | Format-neutral analyzers (`Known Error Patterns`, `Repeated Message Detection`, `Log Profile`) |
| `Plugins/ParserCmTrace` | CMTrace parser plus ConfigMgr task sequence/content/policy and Intune app/script/content/agent analyzers |
| `Plugins/ParserLogcat` | Logcat parser plus the Android analyzer packages (`Stability`, `Performance`, `Security and Radio`, `Resources`, `Battery`) |
| `Plugins/ParserGodot` | Godot Engine parser plus the format-bound analyzers (`Script`, `Runtime`, `Performance`) and FPS/GPU/benchmark metric curves |
| `Core/Metrics` | PDH-CSV and BLG metric sources, downsampling, series, storage and playback |
| `Core/Plugins` | Plugin contract (`ILogViewerPlugin`, `IPluginHost`, toolbar items) and collectible `AssemblyLoadContext` loaders |
| `Plugins/Parser*` | Nine parser plugin assemblies with the 16 log parsers; automatically deployed to `plugins/<Name>/`; format-specific analyzers live in the matching parser plugin |
| `Plugins/...PerfCounterRecorder` | Optional plugin for live recording of Windows performance counters |
| `WPF` | MVVM interface, panels, timeline, detail/analysis view, settings and theme switching |
| `TUI` | Windowless workspace (`TuiWorkspace`) and Terminal.Gui view with log, source, statistics, timeline and analysis panes |
| `PowerShell` | Module `LumeLite.PowerShell` with cmdlets `Open-LogFile`, `Get-LogSource`, `Close-LogFile`, `Get-LogEntries`, `Search-Log`, `Get-LogStatistics`, `Get-LogAnalysis`, `Get-LogTimeline`, `Export-Log`, `Get-LogParser`, `Get-LogPlugin` on the same Core composition and plugin loader |

## Plugins

- Parser plugins are loaded at startup from `plugins/<Name>/<Name>.dll` (WPF, TUI
  and PowerShell; `build/ParserPlugins.targets` copies them into every host's output).
- Each plugin gets its own collectible `AssemblyLoadContext`; Core and
  contract assemblies come from the default context so that `ILogViewerPlugin`
  remains type-identical.
- A missing or defective plugin does not prevent startup: The affected
  feature is missing, the rest of the application continues to run. Details on trust boundaries
  are in [`SECURITY.md`](../SECURITY.md); the format overview is in
  [`PARSERS.md`](PARSERS.md).

## Surfaces and state

- **WPF:** `MainViewModel` holds session, filter, search, analysis and
  panel state; code-behind (e.g. `MainWindow.xaml.cs`) wires window and
  layout events without duplicating domain logic. `PanelLayoutViewModel`
  manages docked and collapsed panels.
- **TUI:** `TuiWorkspace` contains the windowless state, `WorkspaceView`
  draws and dispatches input. The TUI shows analysis results in a right-column pane
  (`F2` switches between Statistics and Analysis): findings can be severity-filtered (`T`),
  opened in a detail overlay (`Enter`) and jumped to their first visible related entry (`J`).
  The TUI uses the same Core services and
  parser plugins as WPF, but has its own session file
  (`%APPDATA%\LumeLite\tui-session.json`).
- **Sessions:** Settings, recently opened files, bookmarks and
  highlight rules are stored in `%APPDATA%\LumeLite\session.json` (WPF).
  Errors during loading/saving are deliberately caught so that a corrupt local
  session does not block the application.
- **Threading:** `LogService` is concurrent; UI-adjacent services (bookmarks, search,
  highlights) are served by the UI thread. Analyzers are stateful per run
  and are created as factories.

## Quality and security guardrails

- The record is deliberately exactly 40 bytes; additional fields do not belong in
  `LogRecord`.
- `FilterEngine.Apply` remains a single pass over the filtered rows.
- `LogRecord.TimestampUtcTicks` stores UTC with `NoTimestamp` as sentinel;
  local wall clock is converted once per parser.
- External inputs (logs, sessions, regex patterns) are handled with finite timeouts,
  size limits and encoded exports; the complete overview is in
  [`SECURITY.md`](../SECURITY.md).
