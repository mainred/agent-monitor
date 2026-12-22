using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;

namespace AgentSessionMonitor.Core;

public sealed class ScoutMonitor : IDisposable
{
    private readonly Dictionary<string, JournalReader> readers = [];
    private readonly SessionOwners owners = new();
    private readonly Func<DateTimeOffset> clock;
    private readonly Func<bool> scoutRunning;
    private readonly Func<string, bool> ownerRunning;
    private readonly string rootPath;
    private readonly ScoutTitleIndex? titleIndex;

    public static string DefaultRootPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".scout", "copilot", "session-state");

    public ScoutMonitor(string? rootPath = null)
    {
        this.rootPath = Path.GetFullPath(rootPath ?? DefaultRootPath);
        clock = () => DateTimeOffset.UtcNow;
        scoutRunning = IsScoutRunning;
        ownerRunning = HasLiveOwner;
        if (string.Equals(Path.TrimEndingDirectorySeparator(this.rootPath),
            Path.TrimEndingDirectorySeparator(DefaultRootPath), StringComparison.OrdinalIgnoreCase))
            titleIndex = ScoutTitleIndex.ForCurrentUser();
    }

    internal ScoutMonitor(string rootPath, Func<DateTimeOffset> clock, Func<bool> scoutRunning,
        Func<string, bool> ownerRunning, ScoutTitleIndex? titleIndex = null)
    {
        this.rootPath = rootPath;
        this.clock = clock;
        this.scoutRunning = scoutRunning;
        this.ownerRunning = ownerRunning;
        this.titleIndex = titleIndex;
    }

    public MonitorSnapshot Poll()
    {
        var now = clock();
        var sessions = new List<ChatSnapshot>();
        var seen = new HashSet<string>();
        var running = scoutRunning();
        owners.Refresh();
        if (!Directory.Exists(rootPath))
            return new([], now, rootPath, running,
                "Scout session folder is unavailable. Start a Scout chat, or choose a valid folder using --root.");

        Dictionary<string, ScoutChatTitle>? titles = null;
        string? titleWarning = null;
        if (titleIndex is not null)
        {
            try
            {
                titles = titleIndex.Read();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception
                or JsonException or CryptographicException or FormatException or PlatformNotSupportedException)
            {
                titleWarning = $"Scout titles are unavailable ({ex.GetType().Name}). Runtime labels are shown. " +
                    "Open Scout with this Windows account and retry; the title-index format may need an update.";
            }
        }

        MonitorSnapshot Result(string? error) => new(sessions.Select(chat =>
                titles is not null && titles.TryGetValue(chat.Id, out var title)
                    ? chat with { Title = title.Name, ScoutSessionId = title.SessionId, TitleSource = "Scout title" }
                    : chat)
            .OrderByDescending(s => s.IsActive).ThenByDescending(s => s.NeedsAttention)
            .ThenByDescending(s => s.LastActivity).ToList(), now, rootPath, running, error)
            { TitleWarning = titleWarning, ActiveScoutSessionId = titles is null ? null : titleIndex?.ActiveSessionId };

        try
        {
            foreach (var directory in Directory.EnumerateDirectories(rootPath))
            {
                var id = Path.GetFileName(directory);
                if (!Guid.TryParse(id, out _))
                    continue;
                var path = Path.Combine(directory, "events.jsonl");
                var metadataPath = Path.Combine(directory, "workspace.yaml");
                if (!File.Exists(path) || !File.Exists(metadataPath))
                    continue;
                try
                {
                    var live = ownerRunning(directory);
                    if (!live && File.GetLastWriteTimeUtc(path) < now.UtcDateTime.AddDays(-7))
                        continue;
                    var metadata = ReadMetadata(metadataPath);
                    if (!metadata.Client.StartsWith("Microsoft Scout/", StringComparison.OrdinalIgnoreCase))
                        continue;
                    seen.Add(id);
                    if (!readers.TryGetValue(id, out var reader))
                        readers[id] = reader = new();
                    reader.Read(path);
                    string? warning = reader.HasPartialRecord && now.UtcDateTime - File.GetLastWriteTimeUtc(path) > TimeSpan.FromSeconds(10)
                        ? "The journal ends with an incomplete record." : null;
                    sessions.Add(reader.State.Snapshot(id, metadata.Title.Length > 0 ? metadata.Title : $"Chat {id[..8]}",
                        live, running, now, warning));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or JsonException)
                {
                    seen.Add(id);
                    sessions.Add(new(id, $"Chat {id[..8]}", "Unknown", ChatStatus.Unknown,
                        "Unable to read session activity", null, null, false, ex.Message));
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Result("Cannot scan Scout sessions: " + ex.Message);
        }

        foreach (var id in readers.Keys.Where(id => !seen.Contains(id)).ToArray())
        {
            readers[id].Dispose();
            readers.Remove(id);
        }
        return Result(null);
    }

    internal static (string Title, string Client) ReadMetadata(string path)
    {
        var metadata = SessionMetadata.Read(path);
        return (metadata.Title, metadata.Client);
    }

    internal bool HasLiveOwner(string directory) => owners.IsRunning(directory);

    private static bool IsScoutRunning()
    {
        var found = Process.GetProcessesByName("scout");
        try
        {
            return found.Any(process => !process.HasExited);
        }
        finally
        {
            foreach (var process in found)
                process.Dispose();
        }
    }

    public void Dispose()
    {
        foreach (var reader in readers.Values)
            reader.Dispose();
        readers.Clear();
    }
}
