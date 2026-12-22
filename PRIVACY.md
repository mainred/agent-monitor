# Privacy and local data

Agent Session Monitor is a Windows desktop companion, not a sandbox or security boundary.
It observes local agent sessions under the account running it.

- No application telemetry, network calls, credential upload, or automatic update service.
- No GitHub token, API key, account password, certificate private key, or author session data is included in the repository or release packages.
- Source applications' files are read-only. The monitor never approves agent requests or submits chat messages.
- Scout title support reads Scout's local encrypted session index. It uses the current user's Windows DPAPI protection and Scout's local encryption metadata to read titles and session mappings. This is access to local key material, not a promise that the app never accesses cryptographic keys.
- VS Code support reads its chat index and local session state; GitHub Copilot support reads local session metadata and lifecycle journals. These source records can contain conversation text, but the monitor selects lifecycle metadata rather than displaying or archiving conversation bodies.
- Displayed and saved metadata can include sensitive chat titles, model/tool names, session IDs, local paths, statuses, and timestamps.

The latest 200 run records, recent attention alerts, and alert preferences are saved
under `%LOCALAPPDATA%\AgentSessionMonitor`. The files are protected with Windows
current-user DPAPI. This does not protect against malware or another program already
running as the same user, or an administrator with access to that account.

### Migration and removal

Version 1.1.0 uses the new directory for history and attention state. If the
corresponding current file is absent, the application can load its counterpart
from the legacy `%LOCALAPPDATA%\AgentMonitor` directory. Only successfully read
and validated state is saved atomically to the new location; legacy files are
never deleted. Custom-source hashed filenames retain their isolation. Unreadable
state is preserved with a warning instead of overwritten.

The installer does not include these files, does not upload them, and preserves
**both** directories when uninstalling. To remove saved metadata, quit all copies
of Agent Session Monitor and remove its corresponding files from both
`%LOCALAPPDATA%\AgentSessionMonitor` and `%LOCALAPPDATA%\AgentMonitor`. Otherwise,
retained legacy files can be used again when no current file exists. Do not delete
the source applications' data directories. The legacy directory name is retained
only for migration, not as current product branding.

Starting at Windows sign-in and creating a desktop shortcut are optional installer
tasks, disabled by default. Opening a chat or source app requires an explicit user
action. `--snapshot-json` and `--smoke-test` are opt-in diagnostics and may export
session titles and other metadata; review their output before sharing it.
