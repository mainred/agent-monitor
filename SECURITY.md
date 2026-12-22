# Security

## Installation and trust

Download packages only from
[Agent Session Monitor releases](https://github.com/mainred/agent-session-monitor/releases). Compare the SHA-256
hash with `SHA256SUMS.txt` before running a download:

```powershell
Get-FileHash .\AgentSessionMonitor-1.1.0-win-x64-Setup.exe -Algorithm SHA256
```

Hashes detect a changed or corrupted download relative to the published checksum
file. They do not authenticate the publisher if both the file and checksum are
replaced.

Release 1.1.0 is **not Authenticode-signed**. Windows may show an unknown
publisher or SmartScreen warning. No signed-publisher claim is made. Do not disable
SmartScreen, antivirus, endpoint controls, or your organization's installation policy
to run this application. If a signed application is required, do not install this
release.

The installer is per-user, requires no administrator privileges, and does not add
services, firewall rules, global PATH entries, shell extensions, or security
exclusions. It contains the self-contained Windows x64 application and documentation;
it does not download additional application components during installation.

The installer keeps the existing AppId to update the same product. Upgrades retain
the previous installation directory and explicit startup choice; new installs do
not enable startup by default. Obsolete executable and shortcut cleanup is limited
to the registered installation and shortcuts whose targets match its executables.
Unrelated portable shortcuts are not overwritten or removed. Both the current
`%LOCALAPPDATA%\AgentSessionMonitor` and legacy `%LOCALAPPDATA%\AgentMonitor` data
directories survive uninstall. See [migration and removal](PRIVACY.md#migration-and-removal)
for how to remove retained metadata deliberately.

## Runtime limitations

Read [PRIVACY.md](PRIVACY.md) before use, particularly the Scout title-index capability
and the metadata stored on your PC. Agent Session Monitor does not isolate agents, commands,
or credentials from other processes. Run it only on an account and machine you trust.

Status is inferred from local records and can lag the source app. Missing or
unsupported evidence is not proof of completion. Compatibility may change as source
applications update.

The application targets .NET 10. Release builds bundle the runtime, so obtaining a
newer runtime requires a rebuilt application release; updating a system-wide .NET
installation does not patch a self-contained executable.

## Reporting issues

For general defects, open a
[GitHub issue](https://github.com/mainred/agent-session-monitor/issues) with synthetic
reproduction steps. Do not
attach tokens, encryption keys, private session files, or unredacted diagnostic
snapshots. For sensitive vulnerabilities, use GitHub's private vulnerability
reporting feature if enabled rather than publishing exploit details or personal data.

Security review and testing reduce risk; they do not guarantee absence of
vulnerabilities.
