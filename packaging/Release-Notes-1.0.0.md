# Agent Monitor 1.0.0

First Windows x64 release: a local companion for Scout, VS Code, and GitHub Copilot sessions.

- Floating mini window and full dashboard with status colors.
- Saved session history and unread attention alerts.
- Distinct completion, approval, input, and failure chimes.
- Background-command tracking to avoid premature completion.
- Single-instance behavior and source-aware session/app navigation.

## Downloads

- **AgentMonitor-1.0.0-win-x64-Setup.exe**: recommended per-user installer for Windows 11 x64. No administrator privileges; desktop and startup shortcuts are optional and off by default.
- **AgentMonitor-1.0.0-win-x64-portable.zip**: extract and run without installation; includes documentation and runtime notices.
- **AgentMonitor.exe**: standalone executable for existing installations.
- **THIRD-PARTY-NOTICES.txt**: runtime license and attribution information.
- **SHA256SUMS.txt**: verify downloaded files with `Get-FileHash -Algorithm SHA256`.

The .NET 10 runtime is bundled. Installation does not download additional application components. Uninstall preserves saved history and preferences.

## Security and privacy

This release is **unsigned**: Windows can display an unknown-publisher or SmartScreen warning. Do not disable your security protections or organizational policies to install it.

No credentials, personal build paths, local histories, or author session data are bundled. The app reads local session metadata and, for Scout titles, accesses the current user's locally protected encryption metadata. Read [PRIVACY.md](https://github.com/mainred/agent-monitor/blob/v1.0.0/PRIVACY.md) and [SECURITY.md](https://github.com/mainred/agent-monitor/blob/v1.0.0/SECURITY.md) before use.

Synthetic tests, package-content checks, a per-user install/uninstall test, and a targeted Defender scan completed successfully. These checks do not guarantee that the software is risk-free. Status can lag source applications, and exact session switching is not supported equally by every source.
