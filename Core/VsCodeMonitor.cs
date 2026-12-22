using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace AgentSessionMonitor.Core;

internal sealed record VsCodeRoot(string Path, string Name, string ProcessName, bool Required = false);
internal sealed record VsCodeSnapshot(IReadOnlyList<ChatSnapshot> Sessions, bool IsRunning, string? Warning);

internal sealed class VsCodeMonitor : IDisposable
{
    private readonly IReadOnlyList<VsCodeRoot> roots;
    private readonly Func<string, bool> isRunning;
    private readonly Func<DateTimeOffset> clock;
    private readonly Dictionary<string, VsCodeJournal> readers = new(StringComparer.OrdinalIgnoreCase);

    internal VsCodeMonitor(string? dataRoot = null) : this(dataRoot is null
        ? new[]
        {
            new VsCodeRoot(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Code"), "VS Code", "Code"),
            new VsCodeRoot(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Code - Insiders"), "VS Code Insiders", "Code - Insiders")
        }
        : new[] { new VsCodeRoot(Path.GetFullPath(dataRoot), "VS Code", "Code", Required: true) }, ProcessRunning, () => DateTimeOffset.UtcNow)
    { }

    internal VsCodeMonitor(IReadOnlyList<VsCodeRoot> roots, Func<string, bool> isRunning, Func<DateTimeOffset> clock)
    {
        this.roots = roots;
        this.isRunning = isRunning;
        this.clock = clock;
    }

    internal VsCodeSnapshot Poll()
    {
        var now = clock();
        var sessions = new Dictionary<string, (ChatSnapshot Chat, DateTime StoreWrite)>(StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var warnings = new List<string>();
        var anyRunning = false;
        foreach (var root in roots)
        {
            if (!Directory.Exists(root.Path))
            {
                if (root.Required)
                    warnings.Add($"VS Code user-data directory is unavailable: {root.Path}");
                continue;
            }
            try
            {
                var running = isRunning(root.ProcessName);
                anyRunning |= running;
                var user = Path.Combine(root.Path, "User");
                if (root.Required && !Directory.Exists(user))
                    throw new DirectoryNotFoundException("VS Code's user-data directory must contain a User folder.");
                var stores = Stores(user).ToList();
                var profiles = Path.Combine(user, "profiles");
                if (Directory.Exists(profiles))
                    foreach (var profile in Directory.EnumerateDirectories(profiles))
                        stores.AddRange(Stores(profile));
                var rootId = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(root.Path).ToUpperInvariant())))[..12];
                foreach (var database in stores.Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    try
                    {
                        var bytes = VsCodeDatabase.ReadIndex(database);
                        if (bytes is null)
                            continue;
                        using var document = JsonDocument.Parse(bytes);
                        var index = document.RootElement;
                        if (index.ValueKind != JsonValueKind.Object || VsCodeJson.Number(index, "version") != 1 ||
                            !index.TryGetProperty("entries", out var entries) || entries.ValueKind != JsonValueKind.Object)
                            throw new InvalidDataException("Unsupported VS Code chat index.");
                        var directory = Path.GetDirectoryName(database)!;
                        var workspace = ReadWorkspace(directory, warnings);
                        var storeWrite = File.GetLastWriteTimeUtc(database);
                        var wal = database + "-wal";
                        if (File.Exists(wal) && File.GetLastWriteTimeUtc(wal) > storeWrite)
                            storeWrite = File.GetLastWriteTimeUtc(wal);
                        foreach (var property in entries.EnumerateObject())
                        {
                            var entry = property.Value;
                            if (entry.ValueKind != JsonValueKind.Object)
                                throw new InvalidDataException("Invalid VS Code chat index entry.");
                            if (entry.TryGetProperty("isEmpty", out var empty) && empty.GetBoolean())
                                continue;
                            var id = VsCodeJson.String(entry, "sessionId") ?? property.Name;
                            var title = VsCodeJson.String(entry, "title");
                            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(title))
                                throw new InvalidDataException("VS Code chat metadata is missing its ID or title.");
                            var lastActivity = VsCodeJson.Time(entry, "lastMessageDate");
                            if (lastActivity is { } activity && activity < now.AddDays(-7))
                                continue;
                            var state = VsCodeJson.Number(entry, "lastResponseState");
                            // VS Code rewrites in-progress/waiting index states to 2 when saving.
                            // Only its session journal can distinguish those from actual cancellation.
                            var status = state == 1 ? ChatStatus.Idle : state == 3 ? ChatStatus.Error : ChatStatus.Unknown;
                            var chat = new ChatSnapshot($"vscode:{rootId}:{id}", title, "Unknown", status,
                                status == ChatStatus.Idle ? "Last saved VS Code request completed"
                                    : status == ChatStatus.Error ? "Last saved VS Code request failed"
                                    : "Live activity is unavailable from VS Code's saved index",
                                lastActivity, null, running, null)
                            {
                                Source = root.Name, SourceSessionId = id, Workspace = workspace,
                                TitleSource = "VS Code title index",
                                EvidenceNote = "Saved VS Code metadata can lag the editor. App-process presence does not verify this chat's window. Tool activity is not exposed."
                            };
                            var recordPath = Guid.TryParse(id, out var guid) ? FindJournal(directory, guid) : null;
                            if (recordPath is not null)
                            {
                                seen.Add(recordPath);
                                try
                                {
                                    if (!readers.TryGetValue(recordPath, out var reader))
                                        readers[recordPath] = reader = new();
                                    reader.Read(recordPath, id);
                                    chat = reader.Apply(chat, now);
                                    if (reader.HasPartialRecord && now.UtcDateTime - File.GetLastWriteTimeUtc(recordPath) > TimeSpan.FromSeconds(10))
                                        throw new InvalidDataException("VS Code's session journal ends with an incomplete update.");
                                }
                                catch (Exception ex) when (IsReadError(ex))
                                {
                                    chat = chat with { Status = ChatStatus.Unknown, Activity = "VS Code session evidence is unreadable", DataWarning = ex.Message };
                                }
                            }
                            else if (status == ChatStatus.Unknown)
                                chat = chat with { DataWarning = "No local lifecycle record is available. The saved index cannot distinguish running, waiting, and cancelled sessions." };
                            if (!sessions.TryGetValue(chat.Id, out var previous) ||
                                (chat.LastActivity ?? DateTimeOffset.MinValue) > (previous.Chat.LastActivity ?? DateTimeOffset.MinValue) ||
                                chat.LastActivity == previous.Chat.LastActivity && storeWrite > previous.StoreWrite)
                                sessions[chat.Id] = (chat, storeWrite);
                        }
                    }
                    catch (Exception ex) when (IsReadError(ex))
                    {
                        warnings.Add($"{root.Name} store {Path.GetFileName(Path.GetDirectoryName(database))}: {ex.Message}");
                    }
                }
            }
            catch (Exception ex) when (IsReadError(ex))
            {
                warnings.Add($"{root.Name}: {ex.Message}");
            }
        }
        foreach (var path in readers.Keys.Where(path => !seen.Contains(path)).ToArray())
        {
            readers[path].Dispose();
            readers.Remove(path);
        }
        return new(sessions.Values.Select(value => value.Chat).ToList(), anyRunning,
            warnings.Count == 0 ? null : string.Join(" ", warnings.Distinct()));
    }

    private static IEnumerable<string> Stores(string user)
    {
        var global = Path.Combine(user, "globalStorage", "state.vscdb");
        if (File.Exists(global))
            yield return global;
        var workspaces = Path.Combine(user, "workspaceStorage");
        if (!Directory.Exists(workspaces))
            yield break;
        foreach (var directory in Directory.EnumerateDirectories(workspaces))
        {
            var path = Path.Combine(directory, "state.vscdb");
            if (File.Exists(path))
                yield return path;
        }
    }

    private static string? FindJournal(string directory, Guid id)
    {
        var folder = Path.GetFileName(directory) == "globalStorage" ? "emptyWindowChatSessions" : "chatSessions";
        var path = Path.Combine(directory, folder, id.ToString("D"));
        if (File.Exists(path + ".jsonl"))
            return path + ".jsonl";
        return File.Exists(path + ".json") ? path + ".json" : null;
    }

    private static string ReadWorkspace(string directory, List<string> warnings)
    {
        var path = Path.Combine(directory, "workspace.json");
        if (!File.Exists(path))
            return Path.GetFileName(directory) == "globalStorage" ? "Empty window" : Path.GetFileName(directory);
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllBytes(path));
            var location = VsCodeJson.String(document.RootElement, "folder") ?? VsCodeJson.String(document.RootElement, "workspace");
            return location is not null && Uri.TryCreate(location, UriKind.Absolute, out var uri) && uri.IsFile
                ? uri.LocalPath : location ?? Path.GetFileName(directory);
        }
        catch (Exception ex) when (IsReadError(ex))
        {
            warnings.Add($"VS Code workspace metadata: {ex.Message}");
            return Path.GetFileName(directory);
        }
    }

    private static bool IsReadError(Exception exception) => exception is IOException or UnauthorizedAccessException
        or JsonException or InvalidOperationException or FormatException or ArgumentOutOfRangeException
        or Win32Exception or DllNotFoundException or EntryPointNotFoundException;

    private static bool ProcessRunning(string name)
    {
        var processes = Process.GetProcessesByName(name);
        try { return processes.Any(process => !process.HasExited); }
        finally { foreach (var process in processes) process.Dispose(); }
    }

    public void Dispose()
    {
        foreach (var reader in readers.Values)
            reader.Dispose();
        readers.Clear();
    }
}
