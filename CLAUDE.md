# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## What this is

陪伴时光 (English name: Peiban): a Windows-only family tool that records children's Roblox and YouTube usage across the computers of one home, enforces an optional per-computer YouTube daily limit, and shows a combined Chinese HTML report. All user-facing text (UI, reports, docs) is Simplified Chinese: keep it that way. Internal identifiers (data folder `FamilyUsageSync`, `FamilySync.exe`, mutexes, the native-messaging name `com.family_usage.sync`, the `RobloxGuardV2` data folder) keep their old names because installed computers depend on them.

No external toolchain: C# is compiled with the built-in .NET Framework 4 `csc.exe` (`%SystemRoot%\Microsoft.NET\Framework64\v4.0.30319\csc.exe`); the code must stay C# 5 / .NET Framework compatible. Do not introduce NuGet, dotnet SDK, or npm dependencies. Node is only used for tests and tools.

A family's own details (computer names, share path, which computer is the host) are not in this repository. If `CLAUDE.local.md` exists, it holds them for the family this checkout serves.

## Layout

```
src/          the program: C# sources, report.js / report.css, app.ico, help.html  -> build\FamilySync.exe
extension/    MV3 Chrome/Edge extension
scripts/      install scripts and the one click file, as they are deployed
installer/    the release installer (Setup.cs, Install-Package.ps1, 开始使用.txt)
tests/        report/ and extension/ JavaScript tests, Probe.cs, playwright.cjs, Test-Browser.ps1
docs/         user and release documentation (Chinese)
tools/        csfmt.cjs (C# formatter), Make-Icons.ps1, Package-Extension.ps1
Build.ps1  Test.ps1  Publish.ps1  Build-Release.ps1  VERSION
build/  dist/ outputs, not in git
```

The repository layout is not the deployed layout. `Publish.ps1` assembles `build\deploy`, the folder a family installs from, and copies it to the family's shared folder:

```
安装陪伴时光.cmd            the only file a person runs
使用说明.md
FamilySync\                 FamilySync.exe + everything in scripts\
YouTubeUsage\extension\     the extension
```

Installed computers know that layout (`scripts/Update-Files.txt`, the path allowlist in `Apply-Update.ps1`, `$PSScriptRoot`-relative paths in the scripts), so it must not change even when the repository does. The shared folder is readable from the LAN: it gets only the deploy files, never sources or family data. `Publish.ps1` copies and never moves (a moved file keeps its own ACL and other computers get "access denied"; if it happens, `icacls <file> /reset`).

## Components

- **Roblox monitor** — `src/Guard.cs`, compiled into `FamilySync.exe` and run as `--guard` on its own STA thread (`Supervisor.cs`; `/main:FamilySync` picks the entry point). Polls ~300 ms for unauthorized `RobloxPlayerBeta.exe`, kills it, shows a parent-password dialog, relaunches the original request, and logs sessions to `%LOCALAPPDATA%\RobloxGuardV2` (`sessions.csv/json`, `events.csv`). A new player process while an approved one runs, or within 15 s after it ended, is adopted as the same game (Roblox restarts its player when updating; event `launch_continued`). Roblox's tray mode, a player started with `--launch-to-tray` at logon and when a game window closes, is killed quietly with no prompt or session (event `tray_closed`). The `--serve` agent supervises the monitor: every 3 s, if no process holds the `Local\RobloxGuardV2` mutex, it starts `FamilySync.exe --guard --supervised` (at most 5 starts per 10 min). A parent who exits the monitor with the password writes `stopped-by-parent.txt`, which keeps it off until the agent restarts, the 陪伴时光 window restarts monitors, or setup runs. One parent password for the whole program: `%ProgramFiles%\FamilyUsageSync\password.txt` (`1` / base64 salt / base64 PBKDF2-600000 hash), with the pre-2.5 `%ProgramFiles%\RobloxGuardV2\password.txt` as a fallback. Modes after `--guard`: `--setup`, `--report`, `--test <file>`, `--supervised`. Deliberately does **not** use the IFEO/debugger approach. Roblox launch arguments can hold login tickets: never log or print them.
- **`extension/`** — MV3 extension (named 陪伴时光). `heartbeat.js` content script reports playback state every second and enforces the limit it gets back (10/2-minute warnings, overlay + pause when blocked); `worker.js` service worker uses `core.mjs` and `devices.mjs`, talks to FamilySync via **nativeMessaging**, and relays the limit state. Parents unlock on the extension's own `unlock.html`: the password is never typed into the YouTube page. `welcome.html` explains the desktop program when the native host is missing. The `key` in `manifest.json` pins the development extension ID; the IDs the desktop program accepts are listed once in `src/FamilySync.cs` (`ExtensionIds`) and written to the native-host manifest by `Setup.ps1` (see `docs/扩展上架.md`). The extension and the program are versioned separately and exchange a `protocol` number.
- **`src/`** — `FamilySync.cs` + `Pairing.cs` + `PairingUi.cs` + `Updater.cs` + `Panel.cs` (one `partial class FamilySync`), `BrowserMonitor.cs`, `VisiblePlayback.cs`, `UsageLimit.cs`. Roles:
  - LAN sync: the record host runs a TLS 1.2 server on TCP 48763 with a pinned cert fingerprint and per-peer random tokens; a client pushes full per-computer snapshots (a newer snapshot replaces the older, so resending never double-counts). Config/data in `%LOCALAPPDATA%\FamilyUsageSync`, binaries in `%ProgramFiles%\FamilyUsageSync`. Peers may run older versions, so the report must tolerate payloads without newer fields.
  - Native-messaging bridge (`observePlayback`, `publish`, `report`, `grantExtra`, `limitStatus`); the extension can never choose paths or commands.
  - Visible-playback timing: the extension supplies "is playing"; the desktop side uses UI Automation + screen-area sampling (no screenshots saved) to require about half the video area visible. The desktop recorder (`BrowserMonitor`) is the single authoritative YouTube clock.
  - Recorder persistence: `desktop-browser-state.json` and `desktop-youtube.json` are rewritten only when a session ends, at most every 30 s; every 3 s the small `desktop-browser-active.json` holds the running session. Once a day sessions older than the 90-day report window (`FamilySync.ReportDays`) move to `youtube-archive-YYYY-MM.json`.
  - Sync-loop cost: device snapshots are cached in memory; report rows are cached per device by a hash of the session records (`RecordsKey`: keep it in step with what `BuildRows` reads); CSV and the HTML shell are rewritten only when they change. Profile before adding per-cycle work: the loop runs every 15 s for weeks.
  - Health and coverage: each sync cycle records monitor-online intervals to `coverage.json` and warning first-seen times to `health-since.json`. Browser statuses containing 不完整 only count as warnings after persisting 30 s.
  - YouTube daily limit (`UsageLimit.cs`), per computer: settings `youtube-limit.json`, grants `youtube-limit-grants.json`, failures/lockout `youtube-limit-failures.json`, status `youtube-limit-status.json`. A missing or stale status means "unknown", which never blocks (fail open).
  - Report: `家庭使用记录.html` is a static shell; `report-data.js` (`usageReportUpdate({...rowsKey})`) is re-loaded by the open page every 15 s through a `<script>` tag (works on `file://`); the records go into `report-rows.js`, rewritten only when `rowsKey` changes. Only the last 90 days are reported (older calendar days read 已归档, never 0). `report.js`, `report.css`, `app.ico` and `help.html` are **embedded as resources**, so changing them needs a rebuild.
  - Family names (`family.json` in the data folder, `FamilySync.Family()`): the order of the family's computers, Roblox account aliases and their order. Never in the sources. A parent edits it on the record host; the host sends it with each sync answer and in `report-data.js` (`usageSetFamily`). Without the file everything works with plain names.
  - Pairing (`Pairing.cs`): the host window (`--add-computer`, no admin) makes a one-time 8-digit code (10 min, 5 wrong tries cancel, stored only as a salted hash in `pairing-codes.json`). A new computer (`--join <out>`) finds the host by UDP broadcast on 48764, reads the cert fingerprint, and both screens show a 6-digit check number HMAC(code, fingerprint) that the parent compares before the code is sent over TLS pinned to that fingerprint. Pairing files still work as a fallback (`scripts/Add-Computer.ps1`).
  - Host-pushed updates (`Updater.cs`, `Apply-Update.ps1`, `Update-Files.txt`): `Setup.ps1` on the host copies the files listed in `Update-Files.txt` plus the extension into `%ProgramFiles%\FamilyUsageSync\update` with `manifest.json` (id = SHA-256 over path:hash lines); each sync answer carries that manifest, but only once the parent has pushed that id from the 陪伴时光 window (`update-released.json`, `OfferedUpdate`). A client with a new id fetches all files, checks SHA-256, stages them, then runs the elevated task `FamilyUsageUpdate-<SID>` → `Apply-Update.ps1` (re-checks hashes and the path allowlist, copies to `C:\FamilyUsage`, runs `Setup.ps1 -Unattended`). Waits while Roblox runs; one try per hour per id. `Repair-Monitors.ps1` stays as a shim for clients older than 2.5.
  - The 陪伴时光 window (`--panel`, `Panel.cs`; the only desktop shortcut): this computer's YouTube and Roblox time today, ✓/✕ lines for sync, recorder and monitor, the family's computers with 本机 marked, an open pairing code as a "等待加入" row, "＋ 添加一台电脑", the update with the push button, 帮助, the version, and a red password-gated 停用 link that runs the installed `Setup.ps1 -Action Uninstall`. Opening it starts stopped monitors.
  - CLI modes: `--serve`, `--once`, `--report`, `--preview <dir>`, `--limits`, `--panel`, `--add-computer`, `--join <file>`, `--guard ...`, `--self-test <dir>`, `--browser-test <file>`.
- **`installer/`** — the distributable `Peiban-Setup-<ver>.exe` (`Setup.cs` embedding `payload.zip`, `Install-Package.ps1`). See `docs/发布准备.md` for what blocks a public release.

### Report logic (`src/report.js`)

Pure functions prefixed `usage*` are the core and are unit-tested by loading the file into a `vm` context: `usageClip`, `usageBlocks` (merge same-computer/same-app records with gaps under 60 s; split at midnight; different Roblox accounts are separate blocks), `usageDailyTotals`, `usageRange`, `usageAccount`, `usageCoverage`, `usageHealthHint`, `usageLimitText`. Invariants the tests enforce: block totals reconcile with daily totals; records spanning midnight are split by day; ranges use the viewing PC's local timezone; missing coverage is shown as unknown, never as zero. `usageStart()` holds the page state; `apply(data)` re-renders without losing filters or open panels.

## Build, test, publish

```powershell
.\Build.ps1            # -> build\FamilySync.exe (+ build\Probe.exe, a test helper)
.\Test.ps1             # builds, then every automated test; -Browser adds the headless Edge tests
.\Publish.ps1          # builds, assembles build\deploy, copies it to the shared folder (-Target or publish-target.txt)
.\Build-Release.ps1    # -> dist\Peiban-Setup-<VERSION>.exe + payload-manifest.json + SHA256.txt
```

The version is the root `VERSION` file (`2.5.0-beta.2` form). `Build.ps1` stamps it and the git commit into the exe (`FamilySync.AppVersion` / `AppCommit`, shown at the bottom of the 陪伴时光 window; the commit gets a `+` when the tree is dirty, so commit first and then build what you publish). `Build-Release.ps1` stages in `%TEMP%`, enforces an allowlist of **exactly 20 payload files** (throws otherwise) and rejects anything matching `password|pairing|config.json|.pfx|sessions|backup`; adding or removing a shipped file (including extension files) means updating both the copy list and that count. Building never installs or touches running tasks. `tools/Make-Icons.ps1` redraws `src/app.ico` and the extension's `icon*.png`; `tools/Package-Extension.ps1` makes the store zip.

One test: `node tests\report\test-report.mjs`, or for a browser test `.\build\FamilySync.exe --preview <dir>`, `$env:REPORT_DIR=<dir>`, `node tests\report\test-<name>.cjs`. Browser tests load Playwright via `tests/playwright.cjs` and drive the installed Edge; they read this computer's real records, pin the page clock, and `test-filter-link.cjs` assumes a two-computer family (it fails with three). Automated tests don't validate real Roblox launches, real YouTube pages, DPI scaling, PiP windows, or another computer: `docs/验收清单.md` lists those manual checks. Don't claim them as verified.

## Install scripts (`scripts/`)

`Setup.ps1` (`-Action Install|Uninstall|Remove`, `-Mode Auto|Host|Client`, `-PairingFile`, `-Unattended`, `-NoPause`, `-DeleteData`) does every install, upgrade, repair and removal with one elevation: it checks what the computer should have and fixes what is missing (data folder ACL, host config + certificate + firewall rules, or the join window; the program file, replaced only when its hash differs, keeping `.previous`; the password; native-messaging host; the one logon task `FamilyUsageSync-<SID>`; update bundle or update task; the shortcut; its own copy in `%ProgramFiles%\FamilyUsageSync`; the entry in Windows' installed-apps list). It then verifies the agent mutex, the recorder, the monitor mutex and a fresh `report-data.js`; on failure it restores `FamilySync.exe.previous`. `Uninstall` stops and removes tasks, firewall rules, native host and shortcut but keeps program, data and password (the window's 停用); `Remove` also deletes the program folder and, with `-DeleteData`, the records (Windows' uninstall entry). `-Unattended` never prompts and logs to `update-log.txt`.

The one click file `安装陪伴时光.cmd` → `Install.ps1`: a record host gets `Setup.ps1 -Mode Host`; a computer that has joined, or any computer running it from a network path, gets `Update-SecondPC.ps1` (copy to `C:\FamilyUsage`, then `Setup.ps1 -Mode Client`); a new computer on a local folder is asked which it is. Installs use per-user logon scheduled tasks and private-subnet-only firewall rules. Monitoring is installed for the Windows account that runs the installer; standard child accounts are not supported yet (`docs/标准账户设计.md`).

`.ps1` files need a UTF-8 **BOM** (Chinese text under Windows PowerShell 5.1). Inside double-quoted PowerShell strings the curly quotes “ ” end the string: build such text from single-quoted pieces.

## Conventions

- Formatting: JS/CSS with Prettier using `.prettierrc.json` (`npx prettier@3.3.3 --write <files>`); C# with `node tools/csfmt.cjs <files>` (whitespace-only: one statement per line, indentation from open brackets, lines over 120 broken at commas; `--check` fails on an unformatted file, and `Test.ps1` runs it). Run it on every C# file you touch.
- Line endings are LF everywhere except `.cmd` (CRLF), set by `.gitattributes` and `.editorconfig`.
- Never put family data (pairing files, `config.json`, `family.json`, `.pfx`, passwords, session logs, generated reports) or a family's names into the repository, the deploy folder or the release payload.
- Product honesty is a design constraint: the report flags "记录可能不完整" on stale heartbeats/sync instead of guessing time; parent-entered Roblox usernames are labelled as unverified; unknown limit state never blocks; nothing is described as tamper-proof (shared admin account). Preserve these behaviours and wording when changing features.
- User-facing docs live in `docs/` and in `src/help.html`. Update them when behaviour changes.
