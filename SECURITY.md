# Security and Trust Boundaries

LumeLite is a local Windows log viewer. It runs with the privileges of
the signed-in user, requires no elevation and makes no network
connections. The application is designed to safely open **untrusted
log files** without file contents executing code, blocking the
UI, or causing damage when exported files are opened in other
programs.

## Threat Model

| Input / Role | Trust Level | Expected Behavior |
|---|---|---|
| Log files (text, JSON, CSV, EVTX, CMTrace, Logcat, …) | untrusted | Parsers must not crash on corrupt, binary, oversized or mutated input; malformed lines are kept as raw lines/Unknown or skipped |
| PerfMon/PDH CSV and `.blg` files | untrusted | Size/format checks, invoking only the system `relog.exe` with an argument list and timeout, temporary files are cleaned up |
| Search, filter and highlight patterns | untrusted | finite regex timeouts (250 ms) prevent catastrophic backtracking; invalid patterns or timeouts are reported visibly or skipped for the run |
| Session files (`session.json`, `tui-session.json`) | local, error-prone configuration | size limit 4 MiB, JSON depth 64; corrupt, oversized or deeply nested files result in an empty session |
| Plugins under `plugins/<Name>/<Name>.dll` | **user's executable code** | Plugins are deliberately loaded without signature/sandbox; they enjoy the user's trust. Only unpack from a trusted source into the program folder |
| Exported files (CSV/TXT/HTML) | leave the application | HTML is fully encoded, CSV cells with formula-leading characters are neutralized, TXT remains raw plain text |

Not part of the threat model is an attacker who already has write permissions
on program, user profile or temp directories and could thereby directly
replace the application or its plugin DLLs.

## Measures Taken

- **Memory and input limits:** Text files are read read-only via
  memory-mapped file; files over 32 GB per individual file are rejected.
  Every offset/length specification is checked before access (including on live `Remap`),
  block lengths are limited to 1 GB, and `GetSpan`/`GetString` check offsets and
  the mapping state. UTF-16 conversions land in temp files and are removed on
  close.
- **Parser and analyzer robustness:** Deterministic xUnit fuzz tests exercise all
  parsers and analyzers with empty, truncated, binary, deeply nested and
  randomly mutated inputs. Bugs found in the process (UTF-8 offset calculation in the
  legacy adapter, JSON arrays in JSON parsers) have been fixed and are covered by
  regression tests.
- **Regex safety:** User-defined regular expressions in search, highlights
  and PowerShell run with a 250 ms match timeout. Timeouts yield no matches and
  a message; highlight rules are skipped for the remainder of the run.
- **Process invocations:** `.blg` files are converted exclusively via the absolute
  system path `%SystemRoot%\System32\relog.exe`. Arguments are passed via
  `ProcessStartInfo.ArgumentList`, not as a concatenated command-line
  string. The process has a time limit and is terminated on overrun along with
  its process tree.
- **Exports:** HTML exports encode metadata and all cell values with
  `WebUtility.HtmlEncode`. CSV neutralizes cells that — even after leading
  whitespace — begin with `=`, `+`, `-`, `@`, tab or line break, with a
  leading apostrophe and quotes commas, double quotes, and CR/LF. TXT is
  output raw and is not intended for execution by third-party programs.
- **Sessions:** Oversized, extremely nested or syntactically corrupt session
  files are discarded instead of exhausting memory or crashing the
  application.
- **Dependencies and CI:** NuGet packages are pinned via `packages.lock.json`,
  `NuGetAudit` is enabled, Dependabot monitors NuGet and GitHub Actions. All
  actions are pinned to commit SHAs; workflows use `permissions: {}` and
  minimal job permissions, checkout with `persist-credentials: false`. Release builds
  run with `-warnaserror`; the release workflow attests artifacts and
  publishes `SHA256SUMS.txt`.
- **Secret hygiene:** The public tree and history contain no private
  planning documents and no credentials. A TruffleHog run found only a
  Firebase client key from an Android device dump in a test fixture; it
  was replaced by a placeholder and the history was cleaned before
  publication. Real device dumps (`samples/real-*.log`) are gitignored.
  A subsequent Betterleaks run over the Git history reported
  0 findings.

## What Customers Can Expect

- **No telemetry, no cloud, no network calls** at runtime.
- **No elevation required:** The app runs with normal user rights.
- **Defense against malicious log content:** Malformed input, catastrophic regexes,
  HTML/CSV injection and manipulated session files are caught or neutralized
  insofar as they affect the application itself.
- **Traceable limits:** Large text files up to 32 GB per individual file are
  supported; EVTX is read via the Windows EventLog API and is less suitable for huge
  binary files. The complete format matrix is in
  [`docs/PARSERS.md`](docs/PARSERS.md).
- **Transparent residual risks:** Plugins are intentionally powerful local code
  and not a sandbox. Anyone who runs third-party plugins trusts their vendor.

## Deliberate Residual Risks

| Residual Risk | Assessment |
|---|---|
| Plugins execute arbitrary code with user privileges | Design decision; there is no signature verification or sandbox. Only use trusted plugins. |
| Temp files after a hard crash | UTF-16 transcodings or `relog` CSV can remain in `%TEMP%`; they are only removed on normal exit/Dispose. |
| EVTX via Windows `EventLogReader` | Permissions and error behavior depend on the Windows event log system; corrupt files are reported as load errors. |
| Logs contain personal/third-party data | The log viewer deliberately displays and exports log contents unchanged (except CSV formula protection/HTML encoding). Responsibility for sharing and retention lies with the user. |
| Additional convenience features such as clipboard export | Copied contents leave the app into the local user's clipboard. |
| Local attacker with write permissions on the program/temp/AppData directory | Outside the threat model; equal rights mean control over the program and configuration. |

## Reporting Vulnerabilities

After publication on GitHub, please use **Private Vulnerability Reporting**
(Repository → Security → Report a vulnerability), not a public issue. Please
include details on version, operating system, reproduction steps and the
affected file/format. Until publication, reports go directly through the
repository owner.

## Verification

The security measures are covered by automated tests:

```pwsh
dotnet build LumeLite.slnx -c Release -warnaserror
dotnet test Tests/LumeLite.Tests.csproj --filter "Category!=Performance"
dotnet test Tests.Tui/LumeLite.TuiTests.csproj
```

The tests cover, among other things, regex timeouts (`Tests/Services/RegexSafetyTests.cs`),
CSV/HTML exports (`Tests/Services/ExportServiceStreamingTests.cs`),
`relog` invocations (`Tests/Metrics/BlgConverterTests.cs`), mapping limits
(`Tests/Storage/MappedLogFileTests.cs`), parser/analyzer fuzzing
(`Tests/Parsers/ParserRobustnessTests.cs`) and session limits
(`Tests/Services/SessionHardeningTests.cs`).
