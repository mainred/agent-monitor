# Build Agent Session Monitor on your platform

Copy the prompt below into a coding assistant that can inspect your development
environment and edit files. It describes the product behavior without assuming
Windows, a particular editor, or a specific desktop framework.

**The application in this repository currently targets Windows 11 x64.** This prompt
is a specification for building or porting it, not a claim that the existing
executable works on macOS, Linux, ARM64, or a browser.

## Copyable prompt

```text
Build a local-first desktop application called Agent Session Monitor that helps me follow
AI coding agents across applications, identify sessions needing attention, and
return to those sessions.

1. Establish the environment before implementation

- Detect my development OS, CPU architecture, installed SDKs, desktop environment,
  and whether this is a local desktop, remote machine, container, WSL, or headless
  environment.
- Distinguish the build host from the OS/architecture where I intend to run the app.
  If the target is unclear, ask one focused question before choosing a framework.
- Ask which agent applications I want to monitor if I have not specified them.
  Examples include VS Code Copilot, GitHub Copilot desktop/CLI, and Scout.
- Inspect the existing project and tooling. Recommend a small, maintainable stack
  appropriate to the target. For a single Windows target, a native .NET UI may fit;
  for multiple desktop OS targets, evaluate a maintained cross-platform framework
  such as Avalonia or Tauri. Explain the tradeoff rather than assuming one.
- On a headless or remote host, do not claim a floating window is available.
  Propose an explicitly authorized local companion or another feasible interface.

2. Discover trustworthy session evidence

- Prefer documented local APIs, lifecycle events, and user-approved metadata
  exports. Read only the explicitly selected applications' known data locations.
- Use real saved chat titles. Keep stable, source-qualified session IDs internally;
  titles can change or be duplicated.
- Separate source adapters from the shared state machine and UI. Discover paths
  through OS APIs and app configuration, not hardcoded usernames or drive paths.
- State each integration's limitations: missing metadata, unsupported versions,
  remote sessions, delayed persistence, or unavailable process ownership.
- Never infer completion merely because a tool call returned, an assistant round
  ended, the UI went quiet, or a process disappeared. Background commands and
  delegated work may still be running.
- Track explicit completion/failure/cancellation signals and correlate background
  work with its lifecycle IDs. If evidence is insufficient, report Quiet, Unknown,
  or Stale rather than inventing a successful result.
- Do not read credentials or unrelated private files. If an integration requires
  access to protected metadata, explain its scope and obtain approval first.
  Never bypass access controls or weaken cryptographic protections.

3. Implement the desktop experience

- Provide a draggable, resizable, always-on-top mini window and a full dashboard.
  Keep the UI responsive and prevent overlapping background polls.
- Show source, title, status, last activity, and relevant evidence. Include
  title/source/workspace search and an active-only filter.
- Use readable status colors together with text: running, using tools, approval,
  input, completed, failed, stopped, quiet, and unknown. Preserve contrast when
  rows are selected; do not rely on color alone.
- Put stale sessions at the bottom. Remove them one hour after the first missing
  observation, without extending the deadline on every failed poll. Fresh evidence
  can restore them. A missing session is not a completed run.
- Make recently completed sessions easy to find. Keep selection stable while
  refreshing, including when titles change or multiple sessions share a title.
- Provide clear buttons for Dashboard, Session history, Attention, and returning
  from those views. Verify that labels are not clipped at different DPI scales,
  minimum window sizes, or after switching views.
- Open a specific chat only through a supported deep link or a safely verified
  native navigation action. Otherwise offer an honest "Open app" or "Show files"
  fallback. Never guess which same-named chat the user intended.
- Never switch apps, approve requests, or send messages automatically.

4. Persist history and attention state safely

- Save the latest 200 metadata-only run records, including source/session identity,
  title, available start/end times, and explicit outcome. Keep repeated turns as
  separate records. Unknown timestamps remain unknown.
- Provide a dedicated Session history button/view, with Back to dashboard.
- Play distinct, short sounds for completion, approval, input, and failure.
  Deduplicate repeated polls; establish a silent startup baseline so old events
  do not generate a burst of sounds.
- Show Attention (N), the latest unread session title/reason, and a list containing
  each event's session, source, reason, and timestamp. Include Mark seen, Mark all
  seen, and mute controls. Keep the latest 100 alerts and persist read state and
  sound preferences.
- Use an appropriate OS-protected storage mechanism: Windows DPAPI, macOS Keychain
  with suitable local storage, or a supported Linux secret service/keyring.
  Explain what it protects against. If protection is unavailable, warn and ask
  before using any plaintext fallback; do not silently downgrade.
- Save atomically, isolate custom source configurations, preserve unreadable files
  for recovery, and never store conversation bodies or secret tool arguments.
- Enforce one interactive instance per user/desktop session. Another launch should
  restore the existing view without losing history or changing its sources.
- When rebranding an existing installation, preserve its singleton and taskbar
  compatibility identities. Migrate only validated state to the new data directory
  with atomic writes, keeping unreadable files and legacy originals recoverable.
  Never merge unrelated custom-source histories or delete old data automatically.

5. Package for the actual target

- Build only OS/architecture artifacts that the selected toolchain supports and
  that can be validated. Do not describe a Windows EXE as cross-platform.
- Windows: provide a portable package and a per-user installer without mandatory
  administrator privileges. Startup at sign-in must be opt-in.
- For this Windows project, use AgentSessionMonitor.exe and the AgentSessionMonitor
  source namespace; keep AgentSessionMonitor.csproj, Core\AgentSessionMonitor.Core.csproj,
  and Tests\AgentSessionMonitor.Tests.csproj aligned. Use Assets\agent-session-monitor.ico
  and Assets\agent-session-monitor.png, packaging\AgentSessionMonitor.iss, and
  mainred/agent-session-monitor repository links.
- For the 1.1.0 rename, retain installer AppId
  {952DB570-FD58-4A77-A60D-ED68FC37E032}, AppUserModelID AgentMonitor.Desktop, and the
  existing named singleton identity. These legacy identifiers are compatibility
  contracts, not current branding. Preserve previous installation directories and
  opted-in tasks. Remove AgentMonitor.exe only in the registered installation
  being upgraded; replace legacy shortcuts only if their targets belong to it.
  Preserve unrelated portable shortcuts during upgrade and uninstall.
- Store new Windows history/attention state in %LOCALAPPDATA%\AgentSessionMonitor;
  when a current file is absent, allow validated migration from its counterpart in
  %LOCALAPPDATA%\AgentMonitor without deleting the original. Preserve both
  directories on uninstall. Keep 1.0.0 release notes unchanged as historical records.
- macOS: provide a suitable app bundle/DMG or ZIP and explain signing, notarization,
  and Gatekeeper status accurately.
- Linux: choose an appropriate AppImage, archive, DEB, or RPM for the intended
  distribution, desktop, architecture, and packaging requirements.
- Do not modify global PATH, firewall rules, security exclusions, or unrelated
  application data without explicit authorization. Uninstall should preserve
  history/preferences unless the user explicitly requests their removal.
- Do not bundle tokens, credentials, private histories, personal build paths,
  machine-specific caches, or signing private keys. Use clean staging, explicit
  artifact allowlists, and source-path sanitization where needed.
- Include runtime notices, dependency/runtime versions, SHA-256 checksums, and
  clear unsigned/notarization limitations. Never advise disabling OS security
  protections to install the application. Do not promise a risk-free environment.

6. Validate and hand over

- Use synthetic sessions for tests and screenshots. Test status transitions,
  background work after a final reply, duplicate titles, new turns, source
  failures, stale ordering and the one-hour boundary, alert deduplication,
  acknowledgment, restart persistence, and singleton races.
- Exercise mini/dashboard/history/attention navigation and source-specific open
  actions. Validate accessibility and label visibility on the target display.
- Test install, launch, upgrade where supported, and uninstall in an appropriate
  test environment. Confirm user data and unrelated shortcuts are preserved.
- State precisely what was built and tested, what could not be verified on this
  host, and what remains unsupported. Do not imply that mocked integration tests
  prove compatibility with every installed app version.
- Create a README with setup instructions, a feature tour, real screenshots using
  fictional data, privacy/security boundaries, limitations, and reproducible
  build/test/package commands.
- Work locally unless I explicitly authorize a repository, its visibility, and
  release publication. Use a no-reply commit identity if I request privacy.

Deliver a working implementation for the agreed target, not only a plan. Reuse
existing project patterns and keep changes focused. Stop for genuine permission
or compatibility blockers instead of inventing an API or silently weakening a
safeguard.
```

## Useful customization

Before the prompt, add your intended target and integrations, for example:

> Target: macOS on Apple Silicon. Monitor VS Code Copilot and a local Copilot CLI.
> Build on this Mac. Keep data local, and provide a portable app bundle first.

Or:

> Target: Windows 11 x64. Monitor Scout, GitHub Copilot desktop, and VS Code.
> Use a per-user installer and preserve history during uninstall.

For Linux, specify the distribution, desktop environment, and Wayland/X11 where
known. For WSL or containers, clarify whether the visible UI should run on the host
desktop rather than inside the guest.
