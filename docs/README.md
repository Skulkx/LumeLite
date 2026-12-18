# Documentation

The public documentation is the **[LumeLite wiki](https://github.com/Skulkx/LumeLite/wiki)**:

- [Introduction and Quick Start](https://github.com/Skulkx/LumeLite/wiki/Introduction-and-Quick-Start)
  – what LumeLite does and a five-minute tour
- [Install WPF](https://github.com/Skulkx/LumeLite/wiki/Install-WPF),
  [Install TUI](https://github.com/Skulkx/LumeLite/wiki/Install-TUI),
  [Install PowerShell](https://github.com/Skulkx/LumeLite/wiki/Install-PowerShell) and
  [Install Plugins](https://github.com/Skulkx/LumeLite/wiki/Install-Plugins) – step-by-step setup
- the WPF feature guides, the TUI guide and the PowerShell guide – every day-to-day task with
  screenshots and reference tables
- [Supported Formats](https://github.com/Skulkx/LumeLite/wiki/Supported-Formats),
  [Troubleshooting](https://github.com/Skulkx/LumeLite/wiki/Troubleshooting) and
  [Security and Privacy](https://github.com/Skulkx/LumeLite/wiki/Security-and-Privacy)
- the developer quickstarts for [parser plugins](https://github.com/Skulkx/LumeLite/wiki/Build-a-Parser-Plugin)
  and [recording plugins](https://github.com/Skulkx/LumeLite/wiki/Build-a-Recording-Plugin)

## Wiki source

The user documentation is maintained in its own git repository and published as the GitHub
wiki. The wiki source repository is `https://github.com/Skulkx/LumeLite.wiki.git` (clone it with
git; it is not a normal browsable repository). It contains the Markdown pages, the screenshots
under `assets/screenshots/`, synthetic demo logs under `assets/demo/` and the capture helpers
under `_tools/`. Edit the wiki repository directly; this `docs/` folder no longer duplicates the
user manual.

## Technical reference in this repository

These pages stay in the main repository for contributors and maintainers:

- [PARSERS.md](PARSERS.md) – parser plugins, formats, detection priorities, large-file
  suitability, analyzer coverage and maintenance
- [ARCHITECTURE.md](ARCHITECTURE.md) – data path, memory model, components and interfaces
- [OPERATIONS.md](OPERATIONS.md) – building, testing, starting, release artifacts, plugins,
  sessions and troubleshooting
- [TUI/README.md](../TUI/README.md) and [PowerShell/README.md](../PowerShell/README.md) – short
  developer notes with links to the wiki user guides
- [SECURITY.md](../SECURITY.md) – security posture, measures, trust boundaries and reporting
- [AGENTS.md](../AGENTS.md) – repository conventions for contributors and coding agents

`PROJECT_SPEC.md` and the files under `docs/superpowers/` are internal planning history and are
not part of the public documentation.
