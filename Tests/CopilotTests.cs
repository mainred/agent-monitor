using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AgentSessionMonitor.Core;

internal static class CopilotTests
{
    internal static void Run(string scratch, DateTimeOffset now, Action<string, Action> test)
    {
        byte[] Event(string type, object? data = null) =>
            JsonSerializer.SerializeToUtf8Bytes(new { type, timestamp = now, data = data ?? new { } });
        void Write(string directory, params byte[][] events)
        {
            using var stream = File.Create(Path.Combine(directory, "events.jsonl"));
            foreach (var item in events)
            {
                stream.Write(item);
                stream.WriteByte((byte)'\n');
            }
        }
        void Append(string directory, string type, object data) =>
            File.AppendAllText(Path.Combine(directory, "events.jsonl"), Encoding.UTF8.GetString(Event(type, data)) + "\n");
        string Session(string root, string client, string title = "Same title")
        {
            var directory = Path.Combine(root, Guid.NewGuid().ToString());
            Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, "workspace.yaml"),
                $"client_name: {client}\nname: {title}\ncwd: C:\\code\\fixture\n");
            Write(directory, Event("session.start", new { selectedModel = "test-model" }),
                Event("user.message", new { content = "PRIVATE_PROMPT" }));
            return directory;
        }

        test("Copilot selects desktop and CLI chats, excluding other clients and probes", () =>
        {
            var root = Path.Combine(scratch, "copilot-discovery");
            var desktop = Session(root, "github/autopilot");
            var cli = Session(root, "github/cli");
            Session(root, "Microsoft Scout/1");
            Session(root, "vscode-agent-host");
            Session(root, "unrelated");
            var probe = Session(root, "github/autopilot");
            Write(probe, Event("session.start"));
            var metadataOnly = Session(root, "github/autopilot");
            File.Delete(Path.Combine(metadataOnly, "events.jsonl"));
            var owners = new HashSet<string> { desktop, cli };
            using var monitor = new CopilotMonitor(root, () => now, owners.Contains);
            var before = SHA256.HashData(File.ReadAllBytes(Path.Combine(desktop, "events.jsonl")));
            var snapshot = monitor.Poll();
            Equal<string?>(null, snapshot.Warning);
            Equal(2, snapshot.Sessions.Count);
            Equal(true, snapshot.HasLiveOwner);
            Equal(true, snapshot.Sessions.All(chat => chat.Title == "Same title" && chat.Status == ChatStatus.Running));
            Equal(2, snapshot.Sessions.Select(chat => chat.Id).Distinct().Count());
            Equal(true, snapshot.Sessions.All(chat => chat.Id.StartsWith("copilot:", StringComparison.Ordinal)));
            Equal(1, snapshot.Sessions.Count(chat => chat.Source == CopilotMonitor.DesktopSource));
            Equal(1, snapshot.Sessions.Count(chat => chat.Source == CopilotMonitor.CliSource));
            Equal(true, snapshot.Sessions.All(chat => chat.Workspace == @"C:\code\fixture"));
            Equal(false, JsonSerializer.Serialize(snapshot).Contains("PRIVATE_"));
            Equal(true, before.SequenceEqual(SHA256.HashData(File.ReadAllBytes(Path.Combine(desktop, "events.jsonl")))));
            File.WriteAllText(Path.Combine(desktop, "workspace.yaml"),
                "client_name: github/autopilot\nname: 'Renamed chat'\ncwd: C:\\new-folder\n");
            var renamed = monitor.Poll().Sessions.Single(chat => chat.Source == CopilotMonitor.DesktopSource);
            Equal("Renamed chat", renamed.Title);
            Equal("Copilot session metadata", renamed.TitleSource);
            Equal(Path.GetFileName(desktop), renamed.SourceSessionId);
            owners.Clear();
            snapshot = monitor.Poll();
            Equal(false, snapshot.HasLiveOwner);
            Equal(true, snapshot.Sessions.All(chat => chat.Status == ChatStatus.Stopped));
            File.Delete(Path.Combine(cli, "events.jsonl"));
            Equal(1, monitor.Poll().Sessions.Count);
        });

        test("Copilot task completion ends tool-based turns and preserves failure evidence", () =>
        {
            var root = Path.Combine(scratch, "copilot-completion");
            var directory = Session(root, "github/autopilot");
            Append(directory, "assistant.message", new { toolRequests = new[] { new { name = "task_complete" } } });
            Append(directory, "tool.execution_start", new { toolCallId = "done", toolName = "task_complete" });
            Append(directory, "tool.execution_complete", new { toolCallId = "done", success = true, result = "PRIVATE_RESULT" });
            Append(directory, "session.task_complete", new { success = true, summary = "PRIVATE_SUMMARY" });
            Append(directory, "assistant.turn_end", new { });
            using var monitor = new CopilotMonitor(root, () => now, _ => false);
            var completed = monitor.Poll().Sessions.Single();
            Equal(ChatStatus.Idle, completed.Status);
            Equal(false, JsonSerializer.Serialize(completed).Contains("PRIVATE_"));
            Append(directory, "session.shutdown", new { });
            Equal(ChatStatus.Idle, monitor.Poll().Sessions.Single().Status);
            Append(directory, "user.message", new { });
            Append(directory, "session.task_complete", new { success = false, summary = "PRIVATE_ERROR" });
            Equal(ChatStatus.Error, monitor.Poll().Sessions.Single().Status);
            Append(directory, "session.task_complete", new { summary = "Missing success must not invent completion" });
            Equal(ChatStatus.Unknown, monitor.Poll().Sessions.Single().Status);
        });

        test("Copilot tool rounds and waits use source-aware status without Scout", () =>
        {
            var root = Path.Combine(scratch, "copilot-waits");
            var directory = Session(root, "github/autopilot");
            using var monitor = new CopilotMonitor(root, () => now, _ => true);
            Append(directory, "assistant.message", new { toolRequests = new[] { new { name = "powershell" } } });
            Append(directory, "tool.execution_start", new { toolCallId = "tool", toolName = "powershell" });
            Equal(ChatStatus.UsingTools, monitor.Poll().Sessions.Single().Status);
            Append(directory, "tool.execution_complete", new { toolCallId = "tool" });
            Append(directory, "assistant.turn_end", new { });
            Equal(ChatStatus.Running, monitor.Poll().Sessions.Single().Status);
            Append(directory, "permission.requested", new { requestId = "permission" });
            var waiting = monitor.Poll().Sessions.Single();
            Equal(ChatStatus.WaitingForApproval, waiting.Status);
            Equal("Approval requested in GitHub Copilot", waiting.Activity);
            Append(directory, "permission.completed", new { requestId = "permission" });
            Append(directory, "tool.execution_start", new { toolCallId = "question", toolName = "ask_user" });
            waiting = monitor.Poll().Sessions.Single();
            Equal(ChatStatus.WaitingForInput, waiting.Status);
            Equal("Waiting for your answer in GitHub Copilot", waiting.Activity);
            Append(directory, "tool.execution_complete", new { toolCallId = "question" });
            Append(directory, "assistant.message", new { toolRequests = Array.Empty<object>() });
            Append(directory, "assistant.turn_end", new { });
            Equal(ChatStatus.Idle, monitor.Poll().Sessions.Single().Status);
        });

        test("Copilot retention, missing roots, title fallback and read recovery are explicit", () =>
        {
            var root = Path.Combine(scratch, "copilot-recovery");
            var directory = Session(root, "github/cli");
            var events = Path.Combine(directory, "events.jsonl");
            var live = false;
            using var monitor = new CopilotMonitor(root, () => now, _ => live);
            File.SetLastWriteTimeUtc(events, now.AddDays(-8).UtcDateTime);
            Equal(0, monitor.Poll().Sessions.Count);
            live = true;
            Equal(1, monitor.Poll().Sessions.Count);
            File.WriteAllText(Path.Combine(directory, "workspace.yaml"), "client_name: github/cli\nsummary: Summary title\n");
            Equal("Summary title", monitor.Poll().Sessions.Single().Title);
            File.WriteAllText(Path.Combine(directory, "workspace.yaml"), "client_name: github/cli\n");
            Equal("Copilot title not yet saved", monitor.Poll().Sessions.Single().TitleSource);
            File.AppendAllText(events, "{malformed}\n");
            var unknown = monitor.Poll().Sessions.Single();
            Equal(ChatStatus.Unknown, unknown.Status);
            Equal(true, unknown.DataWarning is not null);
            Write(directory, Event("user.message"));
            Equal(ChatStatus.Running, monitor.Poll().Sessions.Single().Status);
            File.AppendAllText(events, "{partial");
            File.SetLastWriteTimeUtc(events, now.AddSeconds(-11).UtcDateTime);
            Equal(ChatStatus.Unknown, monitor.Poll().Sessions.Single().Status);
            File.WriteAllText(Path.Combine(directory, "workspace.yaml"), "client_name: github/cli\nname: \"bad\\q\"\n");
            Equal(true, monitor.Poll().Warning is not null);
            using var missing = new CopilotMonitor(Path.Combine(root, "missing"));
            Equal(true, missing.Poll().Warning is not null);
        });

        test("explicit Copilot sources merge independently and remain isolated by default with --root", () =>
        {
            var scout = Path.Combine(scratch, "copilot-combined-scout");
            Directory.CreateDirectory(scout);
            var copilot = Path.Combine(scratch, "copilot-combined");
            var directory = Session(copilot, "github/autopilot");
            var id = Path.GetFileName(directory);
            var scoutSession = Path.Combine(scout, id);
            Directory.CreateDirectory(scoutSession);
            File.WriteAllText(Path.Combine(scoutSession, "workspace.yaml"), "client_name: Microsoft Scout/1\nname: Same title\n");
            Write(scoutSession, Event("session.idle"));
            using var isolated = new ChatMonitor(scout);
            Equal(false, isolated.Poll().IncludesCopilot);
            using var combined = new ChatMonitor(scout, copilotRoot: copilot);
            var snapshot = combined.Poll();
            Equal(true, snapshot.IncludesCopilot);
            Equal(false, snapshot.IncludesVsCode);
            Equal(2, snapshot.Sessions.Count);
            Equal(2, snapshot.Sessions.Select(chat => chat.Id).Distinct().Count());
            using var unavailableScout = new ChatMonitor(Path.Combine(scratch, "no-scout"), copilotRoot: copilot);
            snapshot = unavailableScout.Poll();
            Equal(true, snapshot.Error is not null);
            Equal(1, snapshot.Sessions.Count);
        });
    }

    private static void Equal<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException($"Expected {expected}; got {actual}");
    }
}
