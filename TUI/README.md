# LumeLite TUI (developer notes)

The user manual for the terminal interface lives in the wiki:

- [TUI Guide](https://github.com/Skulkx/LumeLite/wiki/TUI-Guide) – workspace, keys, mouse, filters, timeline, live mode and limitations
- [Install TUI](https://github.com/Skulkx/LumeLite/wiki/Install-TUI) – requirements and release setup
- [Keyboard and Mouse Reference](https://github.com/Skulkx/LumeLite/wiki/Reference-Keyboard-Shortcuts)

This file only keeps notes for working on the TUI code.

## Structure

- `TuiWorkspace.cs` holds the window-free workspace state and commands; `WorkspaceView*.cs` and
  `TuiApplication.cs` draw the Terminal.Gui 2.6 interface and dispatch input.
- The TUI uses the shared `LogService`, `FilterEngine`, statistics and parser plugins. Parser
  plugins are loaded with `Core/Plugins/PluginLoader.cs` from `plugins/<Name>/<Name>.dll` next to
  the executable. The TUI has no metric store and no plugin toolbar; the performance counter
  recorder plugin is WPF-only.
- Interface labels are currently German. `F1` or `?` opens the in-app key help, which is the
  quickest way to check the current bindings while developing.
- Only the last five recently opened files are stored in
  `%APPDATA%\LumeLite\tui-session.json`; open files and filter state are not restored. The WPF
  session file is never touched.

## Build and test

```pwsh
dotnet run --project TUI -- C:\logs\app.log C:\logs\api.log
dotnet test Tests.Tui/LumeLite.TuiTests.csproj
```

`Tests.Tui` tests the window-free workspace and drives the real Terminal.Gui application through
the ANSI test driver in `UiTestSession.cs`, including keyboard, mouse and several window sizes.
For a quick manual check against the bundled synthetic logs, run the TUI with files from
`samples/` (or the wiki's `assets/demo/`).
