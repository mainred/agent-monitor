using System.ComponentModel;
using System.Text.Json;

namespace AgentSessionMonitor.Core;

internal sealed record CopilotSnapshot(IReadOnlyList<ChatSnapshot> Sessions, bool HasLiveOwner, string? Warning);

internal sealed class CopilotMonitor : IDisposable
{
    internal const string DesktopSource = "GitHub Copilot";
    internal const string CliSource = "Copilot CLI";
    internal static string DefaultRootPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".copilot", "session-state");

    private readonly string rootPath;
    private readonly bool required;
    private readonly SessionOwners owners = new();
    private readonly Func<DateTimeOffset> clock;
    private readonly Func<string, bool> ownerRunning;
    private readonly Dictionary<string, JournalReader> readers = new(StringComparer.OrdinalIgnoreCase);

    internal CopilotMonitor(string? root = null)
    {
        rootPath = Path.GetFullPath(root ?? DefaultRootPath);
        required = root is not null;
        clock = () => DateTimeOffset.UtcNow;
        ownerRunning = owners.IsRunning;
    }

    internal CopilotMonitor(string root, Func<DateTimeOffset> clock, Func<string, bool> ownerRunning)
    {
        rootPath = root;
        required = true;
        this.clock = clock;
        this.ownerRunning = ownerRunning;
    }

    internal CopilotSnapshot Poll()
    {
        var now = clock();
        var sessions = new List<ChatSnapshot>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var warnings = new List<string>();
        owners.Refresh();
        try
        {
            if (!Directory.Exists(rootPath))
            {
                if (required)
                    throw new DirectoryNotFoundException($"Copilot session directory is unavailable: {rootPath}");
            }
            else foreach (var directory in Directory.EnumerateDirectories(rootPath))
            {
                if (!Guid.TryParse(Path.GetFileName(directory), out var sessionId))
                    continue;
                var id = sessionId.ToString("D");
                var metadataPath = Path.Combine(directory, "workspace.yaml");
                var eventsPath = Path.Combine(directory, "events.jsonl");
                if (!File.Exists(metadataPath) || !File.Exists(eventsPath))
                    continue;
                SessionMetadata? metadata = null;
                string? source = null;
                var live = false;
                try
                {
                    metadata = SessionMetadata.Read(metadataPath);
                    source = metadata.Client switch
                    {
                        "github/autopilot" => DesktopSource,
                        "github/cli" => CliSource,
                        _ => null
                    };
                    if (source is null)
                        continue;
                    live = ownerRunning(directory);
                    if (!live && File.GetLastWriteTimeUtc(eventsPath) < now.UtcDateTime.AddDays(-7))
                        continue;
                    seen.Add(id);
                    if (!readers.TryGetValue(id, out var reader))
                        readers[id] = reader = new();
                    reader.Read(eventsPath);
                    var partial = reader.HasPartialRecord &&
                        now.UtcDateTime - File.GetLastWriteTimeUtc(eventsPath) > TimeSpan.FromSeconds(10)
                        ? "The Copilot journal ends with an incomplete record." : null;
                    var chat = reader.State.Snapshot($"copilot:{id}",
                        string.IsNullOrWhiteSpace(metadata.Title) ? $"Untitled Copilot chat ({id[..8]})" : metadata.Title,
                        live, true, now, partial, source);
                    // SDK probe folders are not conversations; malformed evidence remains visible.
                    if (!reader.State.HasConversation && chat.DataWarning is null && chat.Status != ChatStatus.Error)
                        continue;
                    sessions.Add(WithSource(chat, id, source, metadata, directory));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or Win32Exception)
                {
                    if (source is null || metadata is null)
                    {
                        warnings.Add($"Copilot metadata for {id}: {ex.Message}");
                        continue;
                    }
                    sessions.Add(WithSource(new($"copilot:{id}",
                        string.IsNullOrWhiteSpace(metadata.Title) ? $"Copilot chat ({id[..8]})" : metadata.Title,
                        "Unknown", ChatStatus.Unknown, "Unable to read Copilot session activity", null, null, live, ex.Message),
                        id, source, metadata, directory));
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            warnings.Add(ex.Message);
        }
        foreach (var id in readers.Keys.Where(id => !seen.Contains(id)).ToArray())
        {
            readers[id].Dispose();
            readers.Remove(id);
        }
        return new(sessions, sessions.Any(chat => chat.OwnerRunning),
            warnings.Count == 0 ? null : string.Join(" ", warnings.Distinct()));
    }

    private static ChatSnapshot WithSource(ChatSnapshot chat, string id, string source, SessionMetadata metadata, string directory) =>
        chat with
        {
            Source = source, SourceSessionId = id, Workspace = metadata.WorkingDirectory,
            TitleSource = string.IsNullOrWhiteSpace(metadata.Title) ? "Copilot title not yet saved" : "Copilot session metadata",
            LocalSessionDirectory = directory,
            EvidenceNote = "Local Copilot SDK lifecycle records. Owner PID and start time are checked against the session lock; persisted activity is not a heartbeat." +
                (chat.EvidenceNote is null ? "" : " " + chat.EvidenceNote)
        };

    public void Dispose()
    {
        foreach (var reader in readers.Values)
            reader.Dispose();
        readers.Clear();
    }
}
