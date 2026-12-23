# Parser Plugins: Formats, Detection and Capabilities

The log parsers are loaded as optional plugin assemblies from
`plugins/<Name>/<Name>.dll`. Without the Universal Text fallback,
a file fails with a clear error message if no other parser matches.

## Overview

| Plugin assembly | Parser | Formats / typical sources | Extensions | Detection | Priority | Path | Large files | General analyzers | Android analyzers |
|---|---|---|---|---|---|---|---|---|---|
| `ParserWindowsLogs` | Windows Event Log (EVTX) | Windows event logs (`.evtx`) | `.evtx` | extension only (`RequiresFilePath`) | 1000 | Binary path via `EventLogReader`, then UTF-8 buffer | ❌ | ✅ | ❌ |
| `ParserCsv` | ETW CSV (tracerpt) | ETW/xperf/WPR traces from `tracerpt` | `.csv`, `.log` | Header `EventName,Type,TID,Clock-Time` | 950 | Legacy adapter | ✅ | ✅ | ❌ |
| `ParserJson` | Docker/Kubernetes JSON | Docker container/Kubernetes pod logs | `.json`, `.log` | JSON object with `log`, `stream`, `time` | 900 | Legacy adapter | ✅ | ✅ | ❌ |
| `ParserJson` | JSON Lines | Serilog, Bunyan, Winston, generic JSONL/ndjson | `.json`, `.jsonl`, `.ndjson`, `.log` | JSON object per line | 850 | Legacy adapter | ✅ | ✅ | ❌ |
| `ParserWeb` | W3C Extended | IIS, FTP, SMTP server logs | `.log`, `.txt`, `.w3c` | W3C header/format | 800 | Legacy adapter | ✅ | ✅ | ❌ |
| `ParserWeb` | Apache/Nginx Combined | Apache/Nginx access logs (CLF) | `.log`, `.access`, `.txt` | Combined log format | 750 | Legacy adapter | ✅ | ✅ | ❌ |
| `ParserWeb` | Log4j/Log4net/NLog | Standard layouts of Log4j, Log4net, NLog | `.log`, `.txt`, `.out` | strict layout pattern | 700 | Legacy adapter | ✅ | ✅ | ❌ |
| `ParserCsv` | CSV Auto-Detect | generic CSV with automatic column detection | `.csv` | header with time/level/message columns | 650 | Legacy adapter | ✅ | ✅ | ❌ |
| `ParserLogcat` | Android Logcat | Android Logcat (`threadtime` and `brief`) | `.log`, `.txt`, `.logcat` | Threadtime/brief line pattern | 600 | Span/record path | ✅ | ✅ | ✅ |
| `ParserGodot` | Godot Engine | Godot 3.x/4.x logs (errors, stack traces, metrics, benchmarks) | `.log`, `.txt`, `.out` | `Godot Engine v` banner, Godot error+`at:` pair, FPS/GPU/benchmark lines | 560 | Span/record path | ✅ | ✅ | ❌ |
| `ParserWindowsLogs` | SQL Server Error Log | Microsoft SQL Server `ERRORLOG` | `.log`, `.txt`, no extension | SQL ERRORLOG line pattern | 550 | Legacy adapter | ✅ | ✅ | ❌ |
| `ParserCmTrace` | CMTrace | Microsoft ConfigMgr / SCCM CMTrace | `.log`, `.lo_` | `<![LOG[…]]LOG]!>` structure, multiline | 500 | Span/record path | ✅ | ✅ | ❌ |
| `ParserLinuxLogs` | Syslog | Linux/Unix syslog | `.log`, no extension | Syslog line pattern | 450 | Legacy adapter | ✅ | ✅ | ❌ |
| `ParserLinuxLogs` | Journald | systemd-journald/`journalctl` output | `.log`, `.journal`, `.txt` | Journald line pattern | 400 | Legacy adapter | ✅ | ✅ | ❌ |
| `ParserWindowsLogs` | Windows Event Log | Windows event log text/CSV export | `.txt`, `.csv`, `.log` | Event log text line or CSV header | 350 | Legacy adapter | ✅ | ✅ | ❌ |
| `ParserUniversalText` | Universal Text | generic text fallback for arbitrary logs | `.log`, `.txt`, `.out` | fallback when no specific parser matches | 0 | Span/record path | ✅ | ✅ | ❌ |

✅ = supported, ❌ = not supported.

Notes on the table:

- **Priority:** Higher values are checked first; ties are broken alphabetically
  by name. A parser only matches if the extension is supported and
  `CanParse` accepts the first non-empty lines (for EVTX the extension is sufficient).
- **Empty extension** means: The parser can also claim files without a file
  extension.
- **Span/record path:** Implements `ISpanLogParser` and works directly on the
  bytes of the memory mapping; no separate string is allocated per line.
- **Legacy adapter:** Uses the same storage/record path but decodes each
  line into a string before it is converted into a `LogRecord`. For very large
  files this still works but causes more allocations than the span
  path.
- **Large files:** Text formats are memory-mapped via `MappedLogFile` and indexed in
  blocks in parallel; up to 32 GB per individual file is supported (35-bit
  offsets in `LogRecord`, upper three bits in `Flags`). EVTX is read via the Windows API
  and materialized before reading; it is not designed for huge binary
  files.
- **General analyzers:** The three general analyzers are `Known Error Patterns`,
  `Repeated Message Detection` and `Log Profile` (the latter format-neutral). They live in the
  separate plugin `Plugins/AnalyzerCommon` and are loaded through `AddRecordAnalyzer`, so they
  run across all loaded sources and are available for every format. `Known Error Patterns` and
  `Repeated Message Detection` are generic analyzers (`IGenericRecordAnalyzer`): when every
  entry linked by such a finding is already linked by a specific analyzer finding
  (`ISpecificRecordAnalyzer`, including the CMTrace and Android analyzers), the generic
  duplicate is dropped in `LogService.RunAnalysis`; findings with uncovered entries remain.
- **Android analyzers:** The five Android packages (`Android Stability`,
  `Android Performance`, `Android Security and Radio`, `Android Resources`,
  `Android Battery`) ship in the `ParserLogcat` plugin and evaluate exclusively entries from
  sources whose parser is exactly `Android Logcat`; in mixed sessions they ignore the other
  sources. WPF, TUI and PowerShell register the same analyzer factories through the shared
  plugin loader and therefore expose the same analyzer set.
- **CMTrace analyzers:** analyzers in `Plugins/ParserCmTrace/Analyzers` derive from
  `CmTraceAnalyzerBase` and only evaluate slices whose parser is exactly `CMTrace`.
  `CmTraceLogClassifier` classifies the source path into task sequence (`smsts*.log`),
  ConfigMgr client (`CCM\Logs`) and Intune Management Extension logs; ambiguous names such as
  `AppEnforce.log` are resolved by directory. `ExitCodeDiagnosis` decodes process exit codes and
  HRESULTs (MSI, Win32, WinINet, crash/NTSTATUS and Intune `0x87D1041C`) and extracts explicitly
  named `exit code`/`error code` tokens from messages. Four analyzers run on CMTrace slices:
  `Task Sequence Failures` (one finding per failed smsts.log with last action, first error and
  decoded exit code), `Content Delivery` (distribution point/content, access, network, hash,
  disk, cancelled transfer and generic download failures grouped per cause with content IDs and
  source hosts), `Policy and Location Services` (boundary groups, distribution points,
  management point, policy retrieval and certificate/TLS) and `Task Sequence Stalls` (gaps over
  the configurable threshold, default 5 minutes, top 3 per log, plus a log that ends on a
  pending reboot without continuation). Four Intune analyzers run on
  `IntuneManagementExtension` slices: `Intune App Results` (one finding per app: install failed
  or timed out, installed but not detected, detection failed, requirement not met; scripts run
  in app logs only), `Intune Script Errors` (detection/requirement script syntax/cmdlet errors,
  timeout, access denied, 32/64-bit context, non-zero exit), `Intune Content Delivery` (missing
  content, access denied, hash mismatch, network/proxy/TLS, Delivery Optimization fallback, disk
  space, generic `.intunewin` failures and retry loops from 3 retries; details include app ID,
  content ID, package name and source host) and `Intune Agent Health` (not enrolled, policy
  refresh failure, authentication/certificate, connectivity, clock skew, crash and a restart
  loop when the IME starts 3 times within an hour).
- **Godot Engine analyzers:** `ParserGodot` ships three format-bound analyzers that evaluate
  only sources whose parser is exactly `Godot Engine`:
  `Godot Script` (GDScript parse errors, runtime script errors, shader errors and script
  warnings with extracted `res://` locations), `Godot Runtime` (crashes with C++/GDScript
  backtraces, object/RID leaks at exit, missing resources and other engine errors/warnings)
  and `Godot Performance` (FPS lines, GPU profile blocks and startup/`--benchmark` reports,
  including findings and optional curves). Godot logs carry no timestamps of their own;
  performance curves are built only when a wrapper prepends ISO timestamps, while findings
  always summarize the metrics.
- **PerfMon/BLG files** (PDH-CSV and `.blg`) are not log parser targets: They
  are recognized as metric sources and read via `PdhCsvMetricReader` or `relog.exe`
  respectively.

## Format families in detail

### CMTrace, Godot and Universal Text (span path)

- **CMTrace** processes multiline `<![LOG[…]]LOG]!>` entries as one record.
  `time`/`date` including time offset, `component`, `type`, `thread` and
  `file` are read; multiline messages stay together. The record boundary finder
  (`FindRecordBoundary`) prevents parallel blocks from cutting through an entry.
- **Android Logcat** reads `threadtime` (`MM-DD HH:mm:ss.mmm PID TID L Tag : Text`)
  and `brief` (`L/Tag(PID): Text`). Because the format omits the year, the parser derives
  it from the file modification time; `time`, `pid`, `tid`, `level` and `tag` end up in
  the fields, the message remains preserved as a byte span. The parser also accepts
  the buffer separators used by Samsung/Android as separate raw lines.
- **Godot Engine** reads `Godot Engine v…` banners, `ERROR:`/`WARNING:`/`SCRIPT ERROR:`/
  `SHADER ERROR:`/`USER ERROR:`/`USER WARNING:` diagnostics, indented `at: function
  (file:line)` lines and GDScript/C# backtraces. An error/warning with its
  continuation lines is one multiline record; crash blocks (`handle_crash: Program crashed
  with signal …` and their backtraces) as well as `GPU PROFILE (total …ms):` and
  `STARTUP BENCHMARK:`/`BENCHMARK:` blocks are grouped the same way. `Project FPS:` and
  `Editor FPS:` lines are kept as individual records. Optional wrapper timestamps
  (`YYYY-MM-DD HH:mm:ss[.fff][Z|±HH:MM]` or bracketed) are parsed to UTC for all lines.
- **Universal Text** is the fallback for unknown text formats. It detects common
  timestamp and level patterns in the line and returns an `Unknown` record with raw text
  for unrecognized lines instead of aborting.

### Web, JSON and CSV formats (legacy adapter)

- **W3C Extended**, **Apache/Nginx Combined**, **Log4net/Log4j/NLog**, **Syslog**,
  **Journald** and **SQL Server Error Log** detect their formats based on the first
  lines and extract time, level, category/source and message according to the usual
  layouts. Lines that do not match are preserved as raw text.
- **JSON Lines** detects objects with Serilog/Bunyan/Winston/generic
  time, level, message and category fields; invalid lines are
  skipped. **Docker/Kubernetes JSON** reads `log`, `stream` and `time`.
  Non-object JSON (e.g. arrays) is not considered a valid log line.
- **ETW CSV** expects the `tracerpt` header (`EventName,Type,TID,Clock-Time`),
  **CSV Auto-Detect** searches the header for time, level, message and
  source columns. Both use the shared CSV splitting; corrupted/incomplete
  lines are not treated as a crash.

### Windows Event Log and EVTX

- **Windows Event Log** processes the text/CSV export of Event Viewer.
- **EVTX** reads the binary file directly via `EventLogReader`. Errors due to missing
  permissions or corrupted files are reported as load errors, not as a
  crashing parser.

## Parser development and maintenance

- New parser plugin projects live under `Plugins/Parser*` and register their
  parsers in a public `ILogViewerPlugin` class with a parameterless
  constructor. Builds and releases automatically package each project separately.
- New high-volume formats should implement `ISpanLogParser` and
  override `FindRecordBoundary` for multiline entries; legacy parsers are attached
  via `LegacyParserAdapter`.
- New analyzers implement `IRecordAnalyzer` and are registered in the shared
  Core registration (`AddLogViewerCore`) as factories; a format-bound analyzer
  package checks `LogScanContext.HasFormat` or the parser
  name of the slice.
- The deterministic robustness tests
  (`Tests/Parsers/ParserRobustnessTests.cs`) test all parsers against empty,
  truncated, binary, deeply nested and randomly mutated inputs; the
  complete format cases are in the respective parser test classes.
