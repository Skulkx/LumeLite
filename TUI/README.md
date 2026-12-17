# LumeLite TUI

Interactive full-screen interface based on Terminal.Gui 2.6. It shows open files
on the left, the log in the center, statistics on the right and the timeline below.

## Prerequisites

- Windows with Windows Terminal (recommended) or classic console
- .NET 10 runtime for the TUI
- A Nerd Font in the terminal for the symbols. Without a Nerd Font the labels remain readable,
  but the symbols appear as replacement characters.

The TUI loads its log parsers as plugins from `plugins/<Name>/<Name>.dll` next to the
executable. The build copies the bundled parser plugins there automatically;
the release ZIPs contain the parser plugins separately.

## Starting

```pwsh
dotnet run --project TUI -- C:\logs\app.log C:\logs\api.log
```

Without a file argument the empty workspace starts. `O` or `F10` → „Open files …“ opens
the file dialog. Further files can be added at any time.

## Empty State

With no file open, the first steps appear directly in the log; each of these lines is
clickable:

- `No entries yet.`
- `O  Open files` — file dialog
- `Load sample logs` — loads `sample-*` (`.log` and `.json`) from the `samples` folder next to
  the executable; if it is missing, the TUI searches upward to the repo root. If no
  matching files are present, the status line reports this instead of crashing
- `Recently opened:` — the last five files of the TUI, newest at the top; a click loads the file
- `F10 opens the menu.`

Via keyboard, `↑` / `↓` in the empty log move the selection across all actions
(`O Open files`, `Load sample logs` and the entries under `Recently opened`); `Enter`
executes the highlighted action. In the empty sources area, when focused, `Open files`
is highlighted and opened with `Enter` or `O`.

„Recently opened“ is stored in a separate TUI session file
(`%APPDATA%\LumeLite\tui-session.json`); the WPF `session.json` remains untouched.
Deleted paths disappear from the list when opening, and the status line states the reason.

## Source Focus

`F` in the sources area sets the focus to the selected source. The header then shows the
clickable chip `source: <Name> ×`, and the lines of the other sources are only dimmed in the
log — no line disappears. `Esc` (sources, log, statistics; in the timeline only after an
open time selection and before an active time filter), a click on the chip or `F10` → `Filter`
→ „Clear source focus“ release the focus again. In the other areas, `f` still opens the text
filter. In the timeline, the share of the focused source remains fully opaque at the bottom;
the other sources and the rest of a time selection recede dimmed without losing their level
colors.

## Loading

While a file is being indexed, it immediately appears as a card in the sources panel: file
name, percentage and progress bar — or `Loading …` as long as the total size is still
unknown. After success or error the card disappears and the real source appears.

## Keys

| Area | Key | Effect |
|---|---|---|
| General | `Tab` / `Shift+Tab` | Switch area |
| General | `Alt+1` … `Alt+4` | Sources, log, statistics, timeline |
| General | `F10` | Menu |
| General | `F1` or `?` | Help |
| General | `O` | Open or add files |
| General | `M` | Release mouse for text selection / re-enable |
| General | `Ctrl+Q` | Quit |
| Empty state | `↑` / `↓`, `Enter` | Select and execute action in the log |
| Empty state | `Enter` | Open the highlighted `Open files` in the sources area |
| Sources | `↑` / `↓` | Select source |
| Sources | `Space` | Show/hide source |
| Sources | `Enter` | Show only this source / show all |
| Sources | `F` | Set or clear source focus |
| Sources | `L` | Toggle file live mode (read new lines) |
| Sources | `Del` | Close source |
| Sources | `Esc` | Clear source focus |
| Log | `↑` / `↓`, `PgUp` / `PgDn` | Move by line or page |
| Log | `Home` / `End`, `G` | Start or end; `G` jumps to the end and enables auto-scroll |
| Log | `Enter` | Full line in the detail view |
| Log | `/` | Search in the filtered lines |
| Log | `n` / `N` | Next / previous match |
| Log | `f` | Edit text filter; `!` at the beginning excludes |
| Log | `Esc` | Clear source focus, otherwise delete search |
| Statistics | `↑` / `↓` | Select level |
| Statistics | `Space` / `Enter` | Show/hide selected level |
| Statistics | `PgUp` / `PgDn` | Scroll statistics |
| Statistics | `Esc` | Clear source focus |
| Timeline | `←` / `→` | Move time cursor and jump to the time |
| Timeline | `Shift+←` / `Shift+→` | Select time range |
| Timeline | `Enter` | Apply time range as filter |
| Timeline | `Esc` | Discard selection, otherwise source focus, otherwise delete time filter |

## Mouse

- A click focuses an area and selects a line or source.
- Clicking a source's visibility or live symbol toggles it.
- Clicking the focus chip in the header clears the source focus.
- Clicking a line of the empty state opens files, loads the sample logs or opens
  a recently opened file.
- Clicking a level in the statistics shows or hides it.
- Clicking `×` at the top right in the menu, detail and help windows closes the window.
- Clicking in the timeline jumps to the time; `Shift`+click selects a range.
- Double-clicking a log line opens the detail view.
- The mouse wheel scrolls in the area under the pointer.
- Labeled commands in the footer are clickable.

As long as the application processes mouse events, a normal click does not select terminal text.
In Windows Terminal this still works with `Shift`+drag. Alternatively, `M` turns off mouse
reporting so that normal terminal selection works; `M` turns it back on. When the mouse is
released, this can also be reached via `F10` → „Help“.

## Filtering and Live Behavior

Text filter, level, sources and time range work together in a single `FilterEngine` pass.
The statistics describe all loaded entries; the filtered count is shown separately next to
them. File live mode (`L` per source) reads newly appended lines in batches. Independently of
this, auto-scroll controls the log panel: scrolling up pauses it; the status line shows the
number of new entries, and `G` (or a click on the hint) jumps to the end and re-enables
auto-scroll.

## Tests

```pwsh
dotnet test Tests.Tui/LumeLite.TuiTests.csproj
```

The tests cover the window-free workspace as well as the real Terminal.Gui application via
the ANSI test driver, including keyboard, mouse and various window sizes.
