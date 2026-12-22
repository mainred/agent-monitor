# Agent Session Monitor 1.1.0

This release renames the Windows desktop companion to **Agent Session Monitor**.
The project is now [`mainred/agent-session-monitor`](https://github.com/mainred/agent-session-monitor).
Windows 11 x64 remains the supported release platform; .NET 10 is bundled.

## What changed

- The application, executable, project names, source namespace, icons, installer,
  documentation, and current-release screenshots use the new name.
- The executable is `AgentSessionMonitor.exe`. The platform-aware build prompt
  uses the new product name and explains safe upgrade and storage migration.
- New installs default to `%LOCALAPPDATA%\Programs\Agent Session Monitor`.
  Existing installs retain their chosen directory and previous optional tasks.
- The installer removes the obsolete `AgentMonitor.exe` only from the registered
  installation being upgraded. Legacy shortcuts are replaced only when they point
  to that installation. Unrelated portable shortcuts are preserved.
- History and attention preferences use `%LOCALAPPDATA%\AgentSessionMonitor`.
  If a current file is absent, its legacy `%LOCALAPPDATA%\AgentMonitor` counterpart
  can be loaded. Validated state is written atomically to the current location,
  without deleting the original. Unreadable state remains recoverable with a
  warning. Custom-source state retains its separate hashed filenames.

## Upgrade and compatibility

Quit the running monitor before installing. The installer AppId
`{952DB570-FD58-4A77-A60D-ED68FC37E032}` is unchanged so the release updates the same
product. The taskbar AppUserModelID intentionally remains `AgentMonitor.Desktop`;
the named singleton identity is also unchanged. These internal identifiers preserve
compatibility rather than representing current product branding.

Portable users should extract the new package into a separate folder and update
their own shortcuts. Setup does not search for unrelated portable copies or change
arbitrary pinned shortcuts. If a taskbar pin still shows the old name, unpin it and
pin the running Agent Session Monitor window.

Uninstall preserves both current and legacy data directories. To clear saved
metadata completely, quit all copies and remove the applicable files in both
locations; a retained legacy file can be used again if the current one is absent.
The installer requires no administrator privileges. Desktop and sign-in startup
shortcuts remain optional and disabled by default for new installs.

## Downloads

- `AgentSessionMonitor-1.1.0-win-x64-Setup.exe`
- `AgentSessionMonitor-1.1.0-win-x64-portable.zip`
- `AgentSessionMonitor.exe`
- `THIRD-PARTY-NOTICES.txt` (runtime licenses/notices for the standalone executable)
- `SHA256SUMS.txt`

This release is **unsigned**. Verify published checksums and do not disable Windows
security protections to install it. Read [privacy](../PRIVACY.md) and
[security](../SECURITY.md) before use. Screenshots use fictional sessions only.
The previous `Release-Notes-1.0.0.md` is an unchanged historical artifact.

## Maintainer verification

`packaging\Test-Installer.ps1` checks clean install/uninstall. Its optional
`-PreviousInstaller` argument adds v1.0.0 upgrade cases for owned and unrelated
shortcuts, retained install location/tasks, exact new executable hash, and
data/settings preservation. Run only in a test account or VM without this AppId
already installed. Diagnostics use an empty explicit source, not real chats.

`Tests\Test-RunHistory.ps1` includes legacy-state migration coverage.
Release builds stage under `artifacts\build-1.1.0` and output to `artifacts\1.1.0`;
older publish/portable directories and release artifacts are not reused or deleted.
