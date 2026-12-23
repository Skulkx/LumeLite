# LumeLite

**LumeLite – Your spotlight on errors.**

> **Built for huge files:** Memory-mapped files, parallel indexing and
> 40-byte records – 30 million entries need around 1.2 GB of memory; text files
> are supported up to 32 GB per individual file.

A fast Windows log viewer for large files and many sources at once:
multiple logs are merged onto a shared timeline, filtered,
searched and analyzed. In addition to the main application, there is an
interactive terminal interface (TUI), as well as PowerShell cmdlets.

This project was realized as a hobby project with AI support, but a human with 20 years of experience in administration and software development always takes the final look.
For years in IT administration, I was frustrated by how rudimentary and slow many log viewers are. Especially when you want to trace errors in connection with Microsoft Configuration Manager or Intune. It was important to me to create a tool that has short load times, acts in a memory-efficient way and offers a visual quick overview. One look at the LumeLite timeline and you immediately see where errors occur.
During development, attention was also paid to IT security. Details can be found in [`SECURITY.md`](SECURITY.md).

The project is still at the beginning. But that will change.

![WPF workspace with sample logs in the dark theme](docs/assets/screenshots/wpf-workspace-dark.png)

**User guide:** [LumeLite wiki](https://github.com/Skulkx/LumeLite/wiki) – quick start,
step-by-step installation for WPF, TUI and PowerShell, feature guides with screenshots,
plugin installation, troubleshooting and developer quickstarts. More screenshots,
including the light theme, are in the [workspace tour](https://github.com/Skulkx/LumeLite/wiki/Workspace-Tour).

## Features

- shared, chronologically sorted view of multiple log files with source colors
- memory-efficient processing via memory-mapped files and a compact
  record store (text files up to 32 GB; 30 million entries ≈ 1.2 GB)
- text filter, level filter, severity popover, search and highlight rules
- timeline with zoom, fit, time range selection and filter chips
- detail view with fields, raw line, neighbors ±30 s and header actions
- source focus, visibility per source and live mode per file
- analysis packages (known error patterns, repeated messages, log profile and
  Android-specific evaluations) with grouping by source
- export to CSV, TXT and HTML (including filter/source header)
- plugins under `plugins/<Name>/<Name>.dll`: the log parsers (one parser plugin
  per format family) and the optional PerfCounterRecorder

### Supported formats

EVTX, ETW-CSV, Docker-JSON, JSON Lines, W3C Extended Log, Combined Log Format,
Log4Net, CSV auto-detection, Android Logcat, Godot Engine, SQL Server ERRORLOG,
CMTrace, Syslog, Journald, Windows Event Log (text) and a universal text fallback.
PDH-CSV and `.blg` are recognized as metric sources.

The parsers are loaded as plugins. The nine parser plugins at a glance:

| Plugin | Parser | Large files | General analyzers | Android analyzers |
|---|---|---|---|---|
| `ParserCmTrace` | CMTrace | ✅ | ✅ | ❌ |
| `ParserCsv` | ETW-CSV, CSV auto-detection | ✅ | ✅ | ❌ |
| `ParserGodot` | Godot Engine (errors, stack traces, FPS/GPU/benchmarks) | ✅ | ✅ | ❌ |
| `ParserJson` | Docker-JSON, JSON Lines | ✅ | ✅ | ❌ |
| `ParserLinuxLogs` | Syslog, Journald | ✅ | ✅ | ❌ |
| `ParserLogcat` | Android Logcat | ✅ | ✅ | ✅ |
| `ParserUniversalText` | Universal Text (fallback) | ✅ | ✅ | ❌ |
| `ParserWeb` | W3C Extended Log, Combined Log Format, Log4Net | ✅ | ✅ | ❌ |
| `ParserWindowsLogs` | EVTX | ❌ | ✅ | ❌ |
| `ParserWindowsLogs` | SQL Server ERRORLOG, Windows Event Log (text) | ✅ | ✅ | ❌ |

Godot Engine brings its own analyzers (`Godot Script`, `Godot Runtime`,
`Godot Performance`) in `ParserGodot`; they evaluate only Godot Engine sources and cover
script/shader errors, crashes, resource leaks, missing resources and FPS/GPU/benchmark metrics.

✅ = supported, ❌ = not supported. Large files: text formats are supported up to 32 GB
per individual file; EVTX is read via the Windows API and is not designed for
huge binary files. The complete table with detection, priorities,
extensions, memory path and analyzer coverage is in
[`docs/PARSERS.md`](docs/PARSERS.md).

Without `ParserUniversalText`, files for which no loaded parser plugin matches
fail with a clear error message.

## Prerequisites

- Windows
- to build: .NET SDK 10
- to run the framework-dependent release ZIPs: .NET 10 Runtime (win-x64),
  for WPF the .NET 10 Desktop Runtime
- for the PowerShell module: PowerShell 7.6 or newer

## Releases

The release artifacts are framework-dependent and are packaged separately:

- `LumeLite-<version>-wpf-win-x64.zip`
- `LumeLite-<version>-tui-win-x64.zip`
- `LumeLite-<version>-powershell-win-x64.zip`
- `<Plugin>-<version>-win-x64.zip`, e.g. `PerfCounterRecorder-<version>-win-x64.zip`
  or `ParserUniversalText-<version>-win-x64.zip`; each plugin project under `Plugins/`
  is packaged individually

The WPF and TUI ZIPs contain only the respective application (plus a `samples` folder with
generated sample logs). The required plugin ZIPs are unpacked into the
application folder as needed; they create `plugins/<Name>/`. For the parsers, the
desired parser plugins are unpacked individually, at least `ParserUniversalText` for the
fallback. Each plugin can be updated independently.

The PowerShell ZIP contains the binary module (`LumeLite.PowerShell.psd1`, `.dll`, `.ps1xml`
and its private dependencies), the module README and all parser plugins under `plugins/`, so
it works in PowerShell 7.6+ without separately unpacking parser plugins. Per-plugin ZIPs can
still update individual parsers inside the module folder.

For local builds (without `-p:IncludeParserPlugins=false`), WPF, TUI and the PowerShell
module build the parser plugins too and copy them automatically into their output folder.

## Building and testing

```pwsh
dotnet restore LumeLite.slnx --locked-mode
dotnet restore Tests/LumeLite.Tests.csproj --locked-mode
dotnet restore Tests.Tui/LumeLite.TuiTests.csproj --locked-mode

dotnet build LumeLite.slnx -c Release --no-restore -warnaserror
dotnet build Tests/LumeLite.Tests.csproj -c Release --no-restore -warnaserror
dotnet build Tests.Tui/LumeLite.TuiTests.csproj -c Release --no-restore -warnaserror

dotnet test Tests/LumeLite.Tests.csproj -c Release --no-build --filter "Category!=Performance"
dotnet test Tests.Tui/LumeLite.TuiTests.csproj -c Release --no-build
```

The performance tests under `Tests/Performance/` write up to several hundred
MB of temporary files and are therefore started separately with
`--filter "Category=Performance"`.

### Commit messages

Commit messages follow the Conventional Commits format and are written in
English. The repository ships a `commit-msg` hook that validates both the
subject format and the language. Enable it once per clone:

```pwsh
git config core.hooksPath .githooks
```

## Security and trust boundaries

- **Log files, PerfMon/BLG files, session files and search/highlight patterns**
  are treated as untrusted input: parsers and regexes have
  finite timeouts, sessions have a size limit, CSV exports neutralize
  formula cells and HTML exports encode all content.
- **Plugins under `plugins/<Name>/<Name>.dll` are executable code** and enjoy
  the user's trust. The app deliberately loads them without a signature or sandbox;
  only unpack plugins from a trustworthy source into the program folder.
- The application runs with normal user rights, sends no telemetry and
  establishes no network connections.
- Threat model, measures taken, customer trust and residual risks are
  described in detail in [`SECURITY.md`](SECURITY.md).

## Documentation

The **[LumeLite wiki](https://github.com/Skulkx/LumeLite/wiki)** is the public user
documentation: introduction and quick start, installation of WPF, TUI and PowerShell,
feature guides, plugin installation, formats, shortcuts, troubleshooting and developer
quickstarts for parser and recording plugins. Its source lives in the separate wiki repository
at `https://github.com/Skulkx/LumeLite.wiki.git`.

Technical reference for contributors stays in this repository:

- [`docs/PARSERS.md`](docs/PARSERS.md) – parser plugins, formats, detection, large
  files, analyzers and maintenance
- [`docs/ARCHITECTURE.md`](docs/ARCHITECTURE.md) – data path, memory model and
  components
- [`docs/OPERATIONS.md`](docs/OPERATIONS.md) – building, testing, starting, plugins,
  sessions and troubleshooting
- [`docs/README.md`](docs/README.md) – documentation index and wiki source pointer
- [`SECURITY.md`](SECURITY.md) – security posture and trust boundaries

## Architecture

- `Core/` contains the parser contract, the memory-mapped store, the
  filter/statistics path and the analyzers.
- `Plugins/Parser*` contain the parsers as separate plugin assemblies;
  `build/ParserPlugins.targets` integrates them into WPF and TUI builds.
- `WPF/` is the primary desktop interface.
- `TUI/` is the Terminal.Gui interface; developer notes and the link to the wiki
  user guide are in [`TUI/README.md`](TUI/README.md).
- `Plugins/` contains optional plugin assemblies (parsers and PerfCounterRecorder).
- `PowerShell/` contains the PowerShell 7.6 binary module (`LumeLite.PowerShell.psd1`);
  developer notes and the links to the wiki guides are in
  [`PowerShell/README.md`](PowerShell/README.md).

The data path is designed for large files: files are mapped, indexed in blocks
in parallel and kept as fixed records; the visible rows are
only materialized when drawing.

## License

LumeLite is licensed under the **Apache License 2.0 with the "Commons Clause" License
Condition v1.0** (source-available, not an OSI open source license) – see
[`LICENSE`](LICENSE).

In short: use, modification and free redistribution are permitted, including
for companies and in commercial environments. Prohibited is the sale of
LumeLite itself or of products and services whose value is substantially derived from the
functionality of LumeLite (e.g. renamed forks, paid hosting or
paid support substantially for LumeLite). The license text is authoritative.
