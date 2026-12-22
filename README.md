# Agent Session Monitor

A native, read-only Windows desktop companion for Microsoft Scout, VS Code, and GitHub Copilot on Windows. Shows chat titles, activity evidence, waits, quiet sessions, and recently finished turns. Includes source/workspace search, active-only filtering, always-on-top, a tray icon, and a button to bring the selected chat's application forward. Refreshes every two seconds.

## What it does

| Capability | How it helps |
| --- | --- |
| **Monitor multiple agent apps** | See Scout, VS Code/Insiders, GitHub Copilot desktop, and Copilot CLI sessions together, identified by their saved titles and source. |
| **Keep a floating status view** | Watch running agents, tool activity, approval/input waits, and recent completions in a draggable, resizable, always-on-top mini window. Stale sessions move to the bottom and disappear after one hour. |
| **Find the session that needs you** | Different chimes signal completion, approval, input, and failure. An unread banner and **Attention (N)** identify the session, reason, and time; refreshes do not repeatedly replay the same alert. |
| **Review previous runs** | **Session history** opens a searchable view of the latest 200 runs with start/end evidence and outcomes. History, unread alerts, and preferences survive restarts using current-user Windows protection. |
| **Return to an agent** | Open a selected session from the mini window, dashboard, history, or attention list. Scout supports verified exact-chat selection; other sources may open the app or session folder for manual selection. |
| **Avoid misleading completion** | Pending background PowerShell work keeps a session active even after its assistant reply finishes. Unknown, stale, and incomplete evidence is not treated as success. |
| **Stay out of the way** | A single interactive instance serves both views. Extra launches restore it; monitoring does not automatically switch chats, approve requests, or steal focus. |

Status text accompanies the colors, so color is not the only signal. Monitoring is
based on local saved evidence, not a universal real-time agent API; see
[status meanings](#status-meaning) and [VS Code limitations](#vs-code-evidence-and-limitations).

## Screenshots

These are captures of the **v1.1.0 application**, populated entirely with **fictional
demo sessions**. They contain no real chats, credentials, or personal paths. Sound
playback was disabled during capture. Click an image for its full-resolution view.

[![Overview of Agent Session Monitor's mini window, dashboard, saved session history, and attention alerts](docs/screenshots/overview.png)](docs/screenshots/overview.png)

<details>
<summary><strong>1. Floating mini window — follow agents without leaving your work</strong></summary>

The compact view shows each session's source, title, and status. Blue/cyan rows are
working, amber/purple rows need approval or input, green rows have completed, and
red rows indicate errors. The gray stale row stays at the bottom. The unread banner
names the most recent session needing attention; **Dashboard**, **Session history**,
and **Attention** provide access to the full views.

[![Floating mini window with fictional running, approval, input, tool, error, completed, and stale sessions](docs/screenshots/mini-window.png)](docs/screenshots/mini-window.png)

</details>

<details>
<summary><strong>2. Dashboard — search and compare all monitored sessions</strong></summary>

The dashboard combines live counts, title/source/workspace search, an **Active only**
filter, and per-session activity, model, and update times. Selecting a row exposes
its identity and supporting evidence. Clear **Active only** to include idle and
completed sessions, as shown here.

[![Full dashboard displaying source labels, colored statuses, session titles, activity, model, timestamps, and selected-session evidence](docs/screenshots/dashboard.png)](docs/screenshots/dashboard.png)

</details>

<details>
<summary><strong>3. Session history — see when runs started and how they ended</strong></summary>

Click **Session history** to switch to saved run records. Completed and failed
runs have explicit end times; ongoing or uncertain runs show **Not observed**
instead of invented completion timestamps. The **Record** column distinguishes
work observed by the monitor from the last saved turn supplied by a source app.
**Back to dashboard** returns to the current-session view.

[![Saved session history with start and end times, completed and failed outcomes, ongoing runs, and a stale record sorted last](docs/screenshots/session-history.png)](docs/screenshots/session-history.png)

</details>

<details>
<summary><strong>4. Attention alerts — know which agent made the sound</strong></summary>

The attention list records the exact session, source, reason, and timestamp for each
alert. **NEW** entries remain unread until **Mark seen** or **Mark all seen** is used.
The session-opening action takes you back to the relevant source; **Sound alerts**
can mute playback without discarding alerts. The legend explains the four sound
patterns.

[![Attention list attributing failed, completed, input, and approval alerts to fictional sessions, with acknowledgment and sound controls](docs/screenshots/attention-alerts.png)](docs/screenshots/attention-alerts.png)

</details>

## Build or adapt it for your platform

Use the **[Agent Session Monitor platform-aware build prompt](docs/platform-aware-build-prompt.md)** to
recreate this functionality with a coding assistant. It starts by detecting the
build host and intended target, then covers source adapters, the mini/dashboard
UI, persistent history, sounds, privacy, testing, and OS-appropriate packaging.

The current release is **Windows 11 x64 only**. The prompt explains how to evaluate
a Windows, macOS, or Linux implementation, including ARM64 and remote/headless
constraints; it does not make the existing executable cross-platform.

## Download and install

Download from [GitHub Releases](https://github.com/mainred/agent-session-monitor/releases).
Release **1.1.0** targets Windows 11 x64 and bundles .NET 10:

- **AgentSessionMonitor-1.1.0-win-x64-Setup.exe:** per-user installer, no administrator privileges. Desktop shortcut
  and startup-at-sign-in are optional and off by default. Uninstall through Windows
  Installed apps; saved history and alert preferences are preserved.
- **AgentSessionMonitor-1.1.0-win-x64-portable.zip:** extract to a user-writable folder and launch `AgentSessionMonitor.exe`.
  Includes privacy/security documentation, the five fictional-session screenshots,
  the platform-aware build prompt, 1.1.0 release notes, and runtime notices. The
  installer includes the same offline documentation with README-relative links intact.
- **AgentSessionMonitor.exe:** the same standalone executable for portable use;
  accompanying runtime licenses are provided in **THIRD-PARTY-NOTICES.txt**.
- **SHA256SUMS.txt:** SHA-256 checksums for the executable and packages.

This release is **unsigned**. Do not disable Windows security protections to
install it. Read [PRIVACY.md](PRIVACY.md) and [SECURITY.md](SECURITY.md), especially
the local Scout title-index access and saved session metadata, before running.

Automatic polling keeps the Refresh button and detection status steady, updating the timestamp when a poll completes. Clicking Refresh shows progress until the current or newly requested poll finishes; polls never overlap.

## Rebranding and upgrading from 1.0.0

Version 1.1.0 renames the product to **Agent Session Monitor**, the executable to
`AgentSessionMonitor.exe`, and the repository to
[`mainred/agent-session-monitor`](https://github.com/mainred/agent-session-monitor).
See the [1.1.0 release notes](packaging/Release-Notes-1.1.0.md). The 1.0.0 release
notes remain an unchanged historical record.

- **Installed copies:** quit the monitor and run the new installer. Its AppId
  `{952DB570-FD58-4A77-A60D-ED68FC37E032}` is unchanged, so setup upgrades the same
  per-user product rather than installing a second product. It remembers the
  previous installation directory and shortcut/startup choices. New installations
  default to `%LOCALAPPDATA%\Programs\Agent Session Monitor`; an upgraded folder
  can retain its legacy name. To relocate an installed copy, uninstall it before
  installing at the new location; saved state is preserved. Setup removes the old `AgentMonitor.exe` only from
  the registered installation being upgraded and replaces legacy-named shortcuts
  only when their targets belong to that installation. Unrelated portable
  shortcuts are preserved, including on uninstall. A same-named unrelated
  shortcut is not overwritten; create a differently named shortcut if needed.
- **Portable copies:** extract the new package into its own folder, quit the old
  monitor, and update your own shortcuts to `AgentSessionMonitor.exe`. Setup does
  not search for or rewrite unrelated portable copies, shortcuts, or pinned items.
- **Saved state:** the current location is `%LOCALAPPDATA%\AgentSessionMonitor`.
  When the corresponding current state file is absent, the first normal load can
  fall back to `%LOCALAPPDATA%\AgentMonitor`. Successfully read and validated
  history and attention state are saved atomically to the new location without
  deleting the legacy files. Custom-source hashed filenames remain isolated.
  Unreadable state is preserved and reported rather than silently overwritten.
  Uninstall preserves **both** data directories. To clear saved metadata fully,
  quit all copies and remove the applicable files in both directories; leaving
  legacy files can allow fallback again when no current file exists.
- **Intentional compatibility identifiers:** the taskbar AppUserModelID remains
  `AgentMonitor.Desktop`, and the named singleton identity remains unchanged.
  These are internal compatibility identifiers, not the current product name.
  They keep cached taskbar targets and per-user single-instance activation
  compatible. An old pin may still require unpinning and repinning the new app.

## Session run history

Click **Session history** on the dashboard, mini window, or tray menu. The window switches to a searchable list of runs with titles, sources, start/end times, outcomes and whether each was observed by the monitor or loaded from a saved turn. Select a row for evidence or double-click to open its session, not replay the turn. Click **Back to dashboard** or press **Esc** to return. Each view keeps its own search text, and the dashboard keeps its **Active only** setting.

The latest **200 runs** persist across restarts. Repeated turns in the same chat have separate records even when their titles match. Only explicit success, failure, or cancellation metadata supplies a final outcome. A missing source, stopped process, resume, or uncertain record never implies a completed run; unknown start/end timestamps remain **Not observed**. Restored active runs remain unconfirmed until a new poll. Incomplete runs that disappear are marked **Stale**, sorted last, and hidden one hour after the first missing observation (on the next refresh). Repeated failed polls do not extend this deadline; fresh evidence clears staleness. Confirmed outcomes remain until displaced by the 200-record limit.

Counts describe live chats. History saves metadata (including titles, session IDs, local paths, status and timestamps), not conversation bodies. It uses Windows current-user DPAPI protection under `%LOCALAPPDATA%\AgentSessionMonitor\history.dat`; custom source configurations have separate `history-<hash>.dat` files. To clear saved runs, quit the monitor and delete the corresponding current and legacy files as described in [migration](#rebranding-and-upgrading-from-100). Source apps may still supply their latest saved turn on the next launch. An unreadable file is preserved and the app displays a warning. Snapshot and smoke-test commands do not use history storage.

## Attention sounds and unread alerts

New attention transitions play short, distinct local chimes:

| Event | Sound |
| --- | --- |
| Completed successfully | Three rising notes |
| Needs approval | Two high notes |
| Needs your input | Three repeated notes |
| Failed | Three falling notes |

The mini window and dashboard show **Attention (N)** and the latest unread session title/reason. Click **Attention** to see the session, source, reason, and timestamp for each alert, including when several agents finish together. Opening the monitor does not clear unread events: use **Mark seen** or **Mark all seen** after reviewing them. Session-opening actions use the same source-aware navigation as the dashboard and never answer approval prompts. Alerts do not automatically show a window, switch chats, or steal focus.

Repeated polls, metadata-only changes, and recovery from missing/unknown records do not repeat the same cue. Startup/restored snapshots establish a silent baseline rather than replay historical completions. A genuinely new turn observed after monitoring begins can alert again. Missing data, ordinary idle/resume states, quiet sessions, cancellations, and source errors do not imply successful completion or play a success sound. Activity is only as current as each app's saved metadata; VS Code's saved records can lag its live UI.

**Sound alerts** in the attention window or tray menu mutes playback without discarding new alerts. Nearby events of the same category share a chime; the list still records each session individually. The latest 100 alert records, explicit read/unread state, deduplication metadata, and sound preference are saved with Windows current-user DPAPI protection in `%LOCALAPPDATA%\AgentSessionMonitor\attention.dat` (separate hashed files for custom sources). Legacy state migrates as described above. An unreadable file is preserved and reported, not overwritten. No conversation bodies are stored, and sounds are generated locally without network access.

Attention transition tracking is bounded to 512 session identities. If all slots are occupied by current sessions, a visible warning explains that additional sessions cannot alert until capacity becomes available; existing monitoring and history remain available.

Use `--silent` to disable playback for a diagnostic launch without changing the saved sound preference. Snapshot and smoke-test commands do not persist or play attention alerts. Windows' volume and output device still control whether sounds are audible.

## Floating mini window

Choose **Mini window** on the dashboard, or launch `AgentSessionMonitor.exe --mini`, for a small draggable, resizable, always-on-top companion. It uses the same polling loop as the full dashboard: active agents, waits, quiet sessions, and errors are shown by source and title. Rows update without stealing focus or switching applications automatically.

Explicit successful completions remain in the mini list for up to one hour (latest 20), even when the dashboard's **Active only** filter would hide them. Startup seeds only confirmed completions from the last 15 minutes. A disappeared session, cancelled turn, ordinary idle/resume record, or missing data is not labeled **Completed**. **Stale rows retain their last-known metadata at the bottom**, after all fresh active, attention, and completed rows, with a neutral color and a visible **stale** label. They disappear at one hour after the **first missing observation**, including during repeated source failures; polling never extends that deadline. A previously tracked unknown row is also visible while stale. Fresh unknown rows remain hidden. Recovery clears staleness without inventing completion; a later disappearance starts a new one-hour window. Stale rows are counted separately, not as currently active or completed. Source failures still show warnings. Quiet sessions with a live source are not treated as missing/stale. **Dismiss completed** clears a completion until the agent finishes another turn.

Both views use status-colored rows, including when selected: **blue** for running, **cyan** for tools, **amber** for approval, **purple** for input, **slate** for quiet, **green** for completed/idle, **red** for errors, and **gray** for stopped/unknown or stale metadata. Status text and warning markers remain visible, so color is not the only cue. Hover over the heading for the color legend.

Select a row and use its action, press Enter, or double-click. **Switch to chat** selects an exact, uniquely named Scout chat through its accessibility sidebar and verifies Scout's active-session ID. It clears an existing search filter first because Scout's full-content search is ranked and limited, handles pinned/automation/timestamp labels and collapsed chat lists, and retries transient changes to UI Automation rows. Changed mappings, duplicate or ambiguous titles, and unavailable controls produce an explicit error instead of opening an arbitrary chat. GitHub Copilot and VS Code currently offer **Open Copilot / Open VS Code** to bring the app forward; you then select the displayed title in that app's history. They do not claim to provide exact session switching without a verified external session link. CLI rows open their session folder.

**Dashboard** returns to the full monitor. **Hide** or the mini window's close button hides it to the existing tray icon without stopping monitoring. The tray offers **Floating mini window**, **Full dashboard** and **Session history**; **Quit** exits the app. For mini mode at Windows sign-in, opt into the installer's Agent Session Monitor Startup shortcut, which supplies `--mini`, or create one yourself. The mini window's recent-completion list is separate from the saved run history.

The **Source** column distinguishes Scout, VS Code, VS Code Insiders, GitHub Copilot (desktop), and Copilot CLI. Type `GitHub Copilot` or `VS Code` in search to filter by source, or search by workspace. Clear **Active only** to include completed sessions. Mapped Scout rows offer **Switch chat**; **Open Scout / Open Code / Open Copilot** actions only activate the app. CLI rows offer **Show files** to open their local session folder without starting or resuming a terminal conversation.

The **Chat title** column uses actual saved titles, including renamed chats. Scout titles are matched through exact backend session IDs; VS Code titles come from its saved chat index; GitHub Copilot titles come from session metadata (`name`, falling back to `summary`). Titles refresh every poll, and chats with identical titles remain separate. Hover over a title or select its row to see its title source and identity. If a Scout runtime has no matching title entry, its runtime label is retained and identified as such in the tooltip and details.

## Run

Open **Agent Session Monitor** from the Start menu or run `publish\AgentSessionMonitor.exe`. The self-contained Windows x64 release does not require a separate .NET installation. Minimize to keep monitoring in the system tray; close the window or choose Quit from the tray menu to exit.

Only **one interactive monitor per Windows user and desktop session** can run. A second launch restores the existing mini window or dashboard, including when hidden in the tray, then exits. It preserves the current view, monitored sources, and completion history; extra launch options do not reconfigure the running monitor. The singleton identity is shared by legacy executables and copies of the app, not tied to their filenames or folders. Concurrent launches cannot start duplicate monitors. If the existing UI is unresponsive or running with different permissions, the new launch reports the problem instead of bypassing the limit. Windows releases the singleton after a crash, allowing the next launch to recover.

Non-interactive `--help` / `--snapshot-json` commands and bounded `--smoke-test` diagnostics are independent of the interactive instance. Quit the interactive monitor before running desktop integration scripts, which intentionally launch and control a fixture monitor.

The executable, taskbar, window, and tray share a navy-and-teal chat/activity icon. The icon identifies the monitor; its badge is not a live status indicator. To start at Windows sign-in, copy the app shortcut into the folder opened by `shell:startup`.

For a non-default Scout data location:

```powershell
.\publish\AgentSessionMonitor.exe --root "C:\path\to\copilot\session-state"
```

An explicit `--root` isolates that Scout source and disables other source discovery unless `--vscode-root` and/or `--copilot-root` are also supplied. Non-default Scout roots use runtime labels, not the current user's unrelated Scout title index. An explicitly supplied path equal to the default Scout source still uses Scout titles.

VS Code and VS Code Insiders standard Windows data locations are included automatically. For a portable/custom VS Code user-data directory (the directory containing `User`), use:

```powershell
.\publish\AgentSessionMonitor.exe --vscode-root "C:\path\to\vscode-user-data"
```

GitHub Copilot desktop and CLI sessions are included automatically from `%USERPROFILE%\.copilot\session-state`. For a custom session directory, use:

```powershell
.\publish\AgentSessionMonitor.exe --copilot-root "C:\path\to\copilot\session-state"
```

## Status meaning

| Status | Evidence |
| --- | --- |
| Running | A user turn or assistant round started; no final response has finished. |
| Using tools | One or more tool calls have started but not completed. |
| Waiting for approval | A permission request or consent tool has not completed. |
| Waiting for input | A user-input request or question tool is pending. |
| Quiet | An active turn has emitted no lifecycle event for over three minutes. It may still be thinking or running a long tool; this is not a claim that it is stuck. |
| Idle | A final response finished, an explicit idle event was recorded, or Copilot recorded successful task completion. A tool-calling round ending is **not** treated as completion. |
| Stopped | A turn was aborted/closed, or its live process or Scout disappeared before completion. |
| Error | The session recorded an error. Open Scout for details. |
| Unknown | The source is unreadable or current lifecycle records are malformed/incomplete. |

**Background work** means a PowerShell call returned to the agent while its command was still running. A finished assistant reply is not a completed session while such work is pending. The monitor selects only the shell ID/state from the harness's terminal receipt (with timeout telemetry) and the structured `shell_completed` notification; matching read/stop receipts also clear the command. It does not retain command output, arguments, or notification contents. Long periods without new evidence remain active but unconfirmed, shown with the quiet/slate color; the tooltip identifies the pending command. Unsupported running receipts produce **Unknown** with an explicit warning rather than an invented completion.

When a previously saved premature completion is contradicted by pending background work in the same turn, that history record is reopened and its erroneous completion alert is removed. No completion chime is emitted until matching completion evidence arrives.

For Scout, all sessions with a live SDK owner are included, plus inactive sessions updated in the last seven days. Turn state comes from local lifecycle records, not an official public Scout status API. Scout versions that change their journal format may require an update to this companion. Remote/cloud-only chats and unsaved streaming tokens are not visible; displayed activity time is the most recent persisted lifecycle event, not a heartbeat.

## Windows GitHub Copilot

The desktop app (`github/autopilot`) and standalone CLI (`github/cli`) use compatible local SDK journals. The monitor reads their titles, working directories, model, tools, approval/input waits, errors, and task-completion events. Per-session `inuse.<pid>.lock` files are matched against process start times, so neither a running Scout process nor an unrelated Copilot runtime can keep a dead session marked active. The header's **Copilot owner live/absent** indicator reports owners of the discovered chats, not generic app installation or window presence.

Live-owned conversations remain visible regardless of age; closed conversations remain for seven days after their last journal write. Metadata-only probe folders and journals without conversation activity are excluded. Scout, VS Code agent-host, unrecognized-client, and unattributed legacy records in the shared `.copilot` folder are not misclassified as GitHub Copilot. IDs are source-qualified, so identical chat titles or IDs in different applications do not merge. A title not yet saved is explicitly labeled as unavailable.

This adds read-only monitoring, not a new conversation recorder or transcript archive. Remote/SSH-only Copilot sessions remain unavailable unless their lifecycle records exist locally; this change does not reinterpret ambiguous VS Code remote sessions as active.

## VS Code evidence and limitations

VS Code entries include non-empty chats with saved activity in the last seven days, across workspace, empty-window, and named-profile storage. Copied entries with the same session ID are deduplicated within each VS Code data root; Scout and VS Code identities never collide.

The title index rewrites running/waiting states to a stopped value when it is saved. The monitor therefore reads native `.jsonl` session updates (and legacy `.json` snapshots) for explicit response state rather than trusting that index value. It supports request appends, truncation, replacement, completion, cancellation, errors, and waiting for confirmation/input. A saved unfinished request older than three minutes is **Quiet**, not proof that it is still executing. When VS Code is absent, an unfinished native request is **Stopped**.

This is saved-state monitoring, not a real-time VS Code API: changes may lag until the editor persists them. VS Code does not persist reliable live tool execution details, and confirmation/input waits are grouped as **Waiting for input**. A detected Code process does not establish ownership of a particular chat/window; this limitation is shown in row details.

External providers such as Copilot CLI, Claude Code, or remote agents may appear in VS Code's title index without a local lifecycle record. Their saved completed/error states can be shown, but ambiguous activity is **Unknown** with an explicit warning. The monitor does not infer running or cancelled status from those ambiguous index values, and does not scan those providers' private transcript stores.

## Privacy and safety

The monitor reads `workspace.yaml` runtime label/client metadata and incrementally scans `events.jsonl` under `%USERPROFILE%\.scout\copilot\session-state`. It checks `inuse.<pid>.lock` against live process start times so an old lock cannot match a reused PID. The journal itself contains conversation data, but the monitor selects only lifecycle metadata, timestamps, model/tool names, request identifiers, and shell ID/state/exit-code receipt fields; it does not display, persist, log, or transmit prompts, responses, tool arguments, or command output.

For the default source, it also reads `%USERPROFILE%\.scout\m-sessions\sessions-index.json` to select chat titles and ID mappings. It unlocks this metadata using the current Windows user's DPAPI protection, Scout's `m-encryption-key.enc`, and `%APPDATA%\Microsoft Scout\Local State`. Keys and decrypted index bytes are kept in memory only and cleared after use. The monitor never reads or decrypts the individual chat message files in `m-sessions`, and never creates, replaces, or repairs Scout's keys or metadata. Unsupported formats or unavailable keys produce an explicit title warning and runtime-label fallback without changing activity status.

No network requests, telemetry, sign-in-token access, automatic approvals, or automatic startup registration. Source files remain read-only. User-requested Scout navigation uses its normal accessibility controls to select a chat, which can update Scout's active/read state; it never submits messages or answers permission prompts.

For VS Code, the monitor opens `User\workspaceStorage\*\state.vscdb` and `User\globalStorage\state.vscdb` (including named profiles) read-only through Windows' built-in SQLite library, selecting only the `chat.ChatSessionStore.index` key. It reads `workspace.json` for workspace names and projects only request state/model/timestamp fields from native `chatSessions` / `emptyWindowChatSessions` records. Prompt, draft, response, and tool-result bodies are not displayed or persisted by the monitor. It does not query credential records, change settings, install a VS Code extension, or modify VS Code data.

For Windows GitHub Copilot, the monitor reads `workspace.yaml`, `events.jsonl`, and session lock timestamps under the configured Copilot session root. It does not read tokens, credential stores, `session.db`, or tool-result payloads for display; prompts, responses, and completion summaries are not displayed, logged, or persisted. Launching the desktop app or opening a CLI session folder only occurs when you click the corresponding button.

## Build and verify

To produce clean distributable packages, install .NET 10 SDK and Inno Setup 7 from
their official sources, then run:

```powershell
.\packaging\Build-Release.ps1 -Version 1.1.0 -InnoCompiler "C:\path\to\ISCC.exe"
```

The script runs synthetic tests, stages the publish output and portable payload
under `artifacts\build-1.1.0\publish` and `artifacts\build-1.1.0\portable`, and writes
the allowlisted release assets to `artifacts\1.1.0`. These version-scoped build
and release directories must not already exist. Existing `artifacts\publish`,
`artifacts\portable`, and other versions' artifacts are neither reused nor deleted.
The installer source is `packaging\AgentSessionMonitor.iss`.
The build strips debug symbols and maps
compiler source paths to a generic path; generated files, local state, credentials,
and build caches must never be committed. No application license has been selected
yet; third-party component notices remain included with the packages.

On a test account or VM without this product ID already installed, run:

```powershell
.\packaging\Test-Installer.ps1 -Version 1.1.0
.\packaging\Test-Installer.ps1 -Version 1.1.0 -PreviousInstaller ".\artifacts\1.0.0\AgentMonitor-1.0.0-win-x64-Setup.exe"
```

The optional previous installer must be the genuine historical v1.0.0 setup.
The helper first checks clean installation/uninstall, then exercises upgrades
with owned shortcuts and unrelated portable shortcuts. It verifies the retained
installation directory and opted-in tasks, the portable file allowlist and matching
installed EXE/documentation/notice hashes, removal of obsolete
managed names, no silent autostart, and preservation of non-package settings and
named data markers in both data directories. Runtime migration validation belongs
to the synthetic application tests; this helper does not read or replace real
history/attention files. Existing user shortcuts are backed up and restored.
The helper uses disposable directories under `artifacts\installer-validation-*`,
not the user's normal installation, and runs diagnostics only against an empty
explicit source with sounds disabled. Failures retain logs/backups for inspection;
a timed-out installer must exit before manual restoration. Uninstall verification
waits for the worker's shortcut-preservation completion marker and closed log,
not merely launcher exit or removal of the uninstaller executable. Assertions
identify the phase, and each scenario retains its uninstall log on failure.
This is not a security
sandbox and does perform real per-user installation and uninstallation.

Requires the .NET 10 SDK on Windows. No third-party packages.

```powershell
dotnet run --project .\Tests\AgentSessionMonitor.Tests.csproj
dotnet run --project .\Tests\AgentSessionMonitor.Tests.csproj -- --live
dotnet run --project .\Tests\AgentSessionMonitor.Tests.csproj -- --live-vscode
dotnet run --project .\Tests\AgentSessionMonitor.Tests.csproj -- --live-copilot
dotnet build .\AgentSessionMonitor.csproj -c Release
dotnet publish .\AgentSessionMonitor.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o .\publish
```

The optional `--live` check reads metadata from the current Scout instance, including title mapping; the default test suite uses synthetic local fixtures, including authenticated encrypted-index fixtures, duplicate names, title changes, and error recovery. Use `--smoke-test <output-directory>` to render its window and save `agent-session-monitor.png` plus `agent-session-monitor.json` before exiting; combine it with `--mini` to capture the floating view. These opt-in outputs include displayed titles and title-source metadata. Title-index failures make `--snapshot-json` and `--smoke-test` exit with an error.

The shared artwork is checked in as `Assets\agent-session-monitor.ico` and
`Assets\agent-session-monitor.png` and embedded at build time. After changing its
artwork, regenerate it with `powershell.exe -NoProfile -File .\Assets\Generate-Icon.ps1`,
then republish and restart the monitor. Shortcuts should use the published
executable's icon. The Windows taskbar identity intentionally remains
`AgentMonitor.Desktop`; pinned shortcuts should use this same AppUserModelID.

The source namespace is `AgentSessionMonitor`. The projects are
`AgentSessionMonitor.csproj`, `Core\AgentSessionMonitor.Core.csproj`, and
`Tests\AgentSessionMonitor.Tests.csproj`. Release payloads contain only the new
executable name, not old-name compatibility copies. If Windows still displays an
old pinned name, unpin that entry and pin the running **Agent Session Monitor**
window.

Run `powershell.exe -NoProfile -File .\Tests\Test-Icon.ps1` after publishing to compare the executable and live window's large/small icons against the shared artwork.

Run `powershell.exe -NoProfile -File .\Tests\Test-Refresh.ps1` to check stable background refresh controls, manual refresh feedback, and source-error recovery.

Run `powershell.exe -NoProfile -File .\Tests\Test-Copilot.ps1` to check desktop/CLI source labels, saved title updates, automatic task completion, and source-specific buttons using synthetic local sessions.

Run `powershell.exe -NoProfile -File .\Tests\Test-Mini.ps1` to check the compact always-on-top window, completion retention, dismissal, source actions, dashboard toggles, and shutdown using a synthetic running session.

Run `powershell.exe -NoProfile -File .\Tests\Test-DashboardLabels.ps1` to check that dashboard/history buttons remain fully visible inside their layout containers after repeated mini-window switches and at the minimum window size.

Run `powershell.exe -NoProfile -File .\Tests\Test-RunHistory.ps1` to check the **Session history** button, navigation back, distinct turns and timestamps, stale-last ordering, encrypted history restored after restart, and validated legacy-state migration without deleting the original.

Run `powershell.exe -NoProfile -File .\Tests\Test-Attention.ps1` to check alert reasons and session attribution, unread banners, mute/acknowledgment behavior, and protected state restored without replay. This fixture uses `--silent`; waveform tests separately validate the four distinct PCM chimes without playing them.

Run `powershell.exe -NoProfile -File .\Tests\Test-SingleInstance.ps1` with no interactive monitor running to verify simultaneous launches, tray restoration, compatibility-name activation, unchanged sources, and crash/normal-exit recovery.

After publishing, the Windows desktop integration check uses synthetic fixtures for all nine states and exercises filtering, search, always-on-top, minimum sizing, automatic status changes, and clean shutdown. Keep Scout running during this check so live-owner status is meaningful.

```powershell
powershell.exe -NoProfile -File .\Tests\Test-Desktop.ps1 -OutputDirectory ".\artifacts\AgentSessionMonitor-UI-check"
```
