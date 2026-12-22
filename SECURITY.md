# Security

## Installation and trust

Download packages only from this repository's GitHub Releases. Compare the SHA-256
hash with `SHA256SUMS.txt` before running a download:

```powershell
Get-FileHash .\AgentMonitor-1.0.0-win-x64-Setup.exe -Algorithm SHA256
```

Hashes detect a changed or corrupted download relative to the published checksum
file. They do not authenticate the publisher if both the file and checksum are
replaced.

The initial release is **not Authenticode-signed**. Windows may show an unknown
publisher or SmartScreen warning. No signed-publisher claim is made. Do not disable
SmartScreen, antivirus, endpoint controls, or your organization's installation policy
to run this application. If a signed application is required, do not install this
release.

The installer is per-user, requires no administrator privileges, and does not add
services, firewall rules, global PATH entries, shell extensions, or security
exclusions. It contains the self-contained Windows x64 application and documentation;
it does not download additional application components during installation.

## Runtime limitations

Read [PRIVACY.md](PRIVACY.md) before use, particularly the Scout title-index capability
and the metadata stored on your PC. Agent Monitor does not isolate agents, commands,
or credentials from other processes. Run it only on an account and machine you trust.

Status is inferred from local records and can lag the source app. Missing or
unsupported evidence is not proof of completion. Compatibility may change as source
applications update.

The application targets .NET 10. Release builds bundle the runtime, so obtaining a
newer runtime requires a rebuilt application release; updating a system-wide .NET
installation does not patch a self-contained executable.

## Reporting issues

For general defects, open a GitHub issue with synthetic reproduction steps. Do not
attach tokens, encryption keys, private session files, or unredacted diagnostic
snapshots. For sensitive vulnerabilities, use GitHub's private vulnerability
reporting feature if enabled rather than publishing exploit details or personal data.

Security review and testing reduce risk; they do not guarantee absence of
vulnerabilities.
