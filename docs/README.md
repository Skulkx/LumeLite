# Documentation

This page is the entry point to the repository documentation and the template for
the GitHub wiki:

- [Getting started](#getting-started) – opening logs, workspace, filtering/searching, details
- [Parser plugins and capabilities](PARSERS.md) – tabular overview of all
  formats, detection, memory path, suitability for large files and analyzer coverage
- [Architecture](ARCHITECTURE.md) – data path, record store, components,
  interfaces and quality guardrails
- [Operations and development](OPERATIONS.md) – building, testing, starting, plugins,
  sessions and troubleshooting
- [Security and trust boundaries](../SECURITY.md) – security posture,
  measures, deliberate residual risks and reporting channels
- [TUI manual](../TUI/README.md) – keys, mouse, filters and session of the TUI
- [PowerShell module](../PowerShell/README.md) – cmdlets for loading, filtering, analysis and export

## Getting started

### 1. Opening log files

![LumeLite start screen with performance hint](assets/screenshots/wpf-start.png)

On startup, the empty workspace appears. Open one or more log files
by dragging them anywhere into the window, choosing **Open files…** or **+ Add files…**
or loading the included sample files with **Try the sample logs →**
(CMTrace, Android Logcat, JSON Lines and Universal Text). The format is detected
automatically per file.

The start screen also points out the memory design: Via
memory-mapped files, parallel indexing and 40-byte records, around
30 million entries need about 1.2 GB of memory; text files are supported up to 32 GB per
individual file.

### 2. Reading the workspace

![WPF workspace with sample logs in the dark theme](assets/screenshots/wpf-workspace-dark.png)

![WPF workspace with sample logs in the light theme](assets/screenshots/wpf-workspace-light.png)

- **Left (LOG SOURCES):** all opened sources with source color, error/
  warning counters and visibility switch. Below them, detected
  PERFORMANCE LOGS appear (e.g. battery/sensor metrics from Android Logcat).
- **Center (log):** all sources on a shared, chronologically
  sorted timeline; the color bars on the left edge show the originating source.
- **Right (analysis):** analysis packages such as known error patterns, repeated
  messages and Android evaluations, filterable by Critical/Warning. Via the
  tabs you switch to statistics and highlight rules.
- **Bottom (timeline & metrics):** timeline with zoom, fit and time range selection
  as well as overlaid metric curves; the status line shows the number of sources, entries and
  visible rows.
- **Theme:** Via the **Dark**/**Light** button in the toolbar you switch
  between dark and light theme.

### 3. Filtering and searching

![Filter and search in the WPF workspace](assets/screenshots/wpf-filter-search.png)

- **Text filter:** Type into the **Filter logs…** field, e.g. `timeout`. The list
  is limited to matching lines (here 501 of 74,519 entries), the
  status line and the timeline show the filtered range.
- **Level filter:** Via **Severity: All ▾** error/warning presets
  can be selected; the individual level chips appear after opening.
- **Search:** **Find** or `Ctrl+F` opens the search bar. Matches are navigated
  forward/backward and counted as `1 / 501`. With **Regex**,
  regular expressions apply.
- **Focus sources:** Clicking a source or `F` fades other sources
  dimmed out without closing them.

### 4. Viewing details and neighbors

![Detail view with selected error](assets/screenshots/wpf-detail.png)

Clicking a log line opens the detail panel at the bottom. **Parsed Fields** shows the
parsed fields (time, level, category, source, thread/PID, message); **Raw
Line** shows the unchanged original line. In the header of the details,
actions such as **Copy**, **Bookmark**, **Filter** and jumping to the previous/
next error are available.

![Neighbor lines in the time window ±30 s](assets/screenshots/wpf-detail-neighbors.png)

The **Neighbors ±30 s** tab shows all entries of all sources in the vicinity of the
selected point in time (here 147 entries) and makes cause and effect visible across
file boundaries. Via the **Export** menu item, the
current views can be output as CSV, TXT or HTML.

The terminal interface is deliberately not duplicated as an image; keyboard, mouse
and display are documented in the [TUI manual](../TUI/README.md).

## GitHub Wiki

The files in `docs/` are the **single source of truth** and are versioned in the
repository. The GitHub wiki is a thin portal: Its home page links to these repository
pages instead of duplicating content. This way the wiki and repository cannot
diverge; changes are always committed here first and then linked in the wiki.
Content from `docs/superpowers/` and
`docs/PROJECT_SPEC.md` are internal planning documents and not part of the
public documentation.
