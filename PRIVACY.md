# Privacy and local data

Agent Monitor is a Windows desktop companion, not a sandbox or security boundary.
It observes local agent sessions under the account running it.

- No application telemetry, network calls, credential upload, or automatic update service.
- No GitHub token, API key, account password, certificate private key, or author session data is included in the repository or release packages.
- Source applications' files are read-only. The monitor never approves agent requests or submits chat messages.
- Scout title support reads Scout's local encrypted session index. It uses the current user's Windows DPAPI protection and Scout's local encryption metadata to read titles and session mappings. This is access to local key material, not a promise that the app never accesses cryptographic keys.
- VS Code support reads its chat index and local session state; GitHub Copilot support reads local session metadata and lifecycle journals. These source records can contain conversation text, but the monitor selects lifecycle metadata rather than displaying or archiving conversation bodies.
- Displayed and saved metadata can include sensitive chat titles, model/tool names, session IDs, local paths, statuses, and timestamps.

The latest 200 run records, recent attention alerts, and alert preferences are saved
under `%LOCALAPPDATA%\AgentMonitor`. The files are protected with Windows
current-user DPAPI. This does not protect against malware or another program already
running as the same user, or an administrator with access to that account.

The installer does not include these files, does not upload them, and preserves them
when uninstalling. To remove saved metadata, quit Agent Monitor and delete only its
`%LOCALAPPDATA%\AgentMonitor` data folder. Do not delete the source applications'
data directories.

Starting at Windows sign-in and creating a desktop shortcut are optional installer
tasks, disabled by default. Opening a chat or source app requires an explicit user
action. `--snapshot-json` and `--smoke-test` are opt-in diagnostics and may export
session titles and other metadata; review their output before sharing it.
