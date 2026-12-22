using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using AgentSessionMonitor.Core;

var now = DateTimeOffset.FromUnixTimeMilliseconds(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
var passed = 0;
var failed = 0;
var scratch = Path.Combine(Path.GetTempPath(), "AgentSessionMonitor-tests-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(scratch);

byte[] Event(string type, object? data = null, DateTimeOffset? at = null) =>
    JsonSerializer.SerializeToUtf8Bytes(new { type, timestamp = at ?? now, data = data ?? new { } },
        new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });

SessionState State(params (string Type, object Data)[] events)
{
    var state = new SessionState();
    foreach (var e in events)
        state.Accept(Event(e.Type, e.Data));
    return state;
}

ChatSnapshot Snapshot(SessionState state, DateTimeOffset? at = null, bool owner = true, bool scout = true) =>
    state.Snapshot("test", "Test chat", owner, scout, at ?? now);

void Equal<T>(T expected, T actual)
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual))
        throw new InvalidOperationException($"Expected {expected}; got {actual}");
}

void Test(string name, Action run)
{
    try
    {
        run();
        passed++;
        Console.WriteLine("PASS " + name);
    }
    catch (Exception ex)
    {
        failed++;
        Console.Error.WriteLine("FAIL " + name + ": " + ex.Message);
    }
}

string WriteEvents(string path, params byte[][] events)
{
    using var file = File.Create(path);
    foreach (var e in events)
    {
        file.Write(e);
        file.WriteByte((byte)'\n');
    }
    return path;
}

Test("user message starts a running turn", () =>
{
    var state = State(("session.start", new { selectedModel = "model-test" }),
        ("user.message", new { content = "PRIVATE_DO_NOT_RETAIN" }));
    Equal(ChatStatus.Running, Snapshot(state).Status);
    Equal("model-test", Snapshot(state).Model);
    Equal<DateTimeOffset?>(now, Snapshot(state).TurnStarted);
    Equal(false, JsonSerializer.Serialize(Snapshot(state)).Contains("PRIVATE_DO_NOT_RETAIN"));
});

Test("tool round end does not finish the chat turn", () =>
{
    var state = State(("user.message", new { }), ("assistant.turn_start", new { }),
        ("assistant.message", new { toolRequests = new[] { new { name = "powershell" } } }),
        ("tool.execution_start", new { toolCallId = "1", toolName = "powershell" }),
        ("tool.execution_complete", new { toolCallId = "1" }),
        ("assistant.turn_end", new { }));
    Equal(ChatStatus.Running, Snapshot(state).Status);
    state.Accept(Event("assistant.turn_start"));
    state.Accept(Event("assistant.message", new { toolRequests = Array.Empty<object>() }));
    state.Accept(Event("assistant.turn_end"));
    Equal(ChatStatus.Idle, Snapshot(state).Status);
});

Test("parallel tools complete independently", () =>
{
    var state = State(("tool.execution_start", new { toolCallId = "1", toolName = "first" }),
        ("tool.execution_start", new { toolCallId = "2", toolName = "second" }));
    Equal("first (+1 more)", Snapshot(state).Activity);
    state.Accept(Event("tool.execution_complete", new { toolCallId = "1" }));
    Equal(ChatStatus.UsingTools, Snapshot(state).Status);
    Equal("second", Snapshot(state).Activity);
});

Test("approval matching preserves other pending permissions", () =>
{
    var state = State(("permission.requested", new { requestId = "a" }),
        ("permission.requested", new { requestId = "b" }),
        ("permission.completed", new { requestId = "a" }));
    Equal(ChatStatus.WaitingForApproval, Snapshot(state).Status);
    state.Accept(Event("permission.completed", new { requestId = "b" }));
    Equal(ChatStatus.Running, Snapshot(state).Status);
});

Test("long approval wait is not mislabeled quiet", () =>
{
    var state = State(("permission.requested", new { requestId = "a" }));
    Equal(ChatStatus.WaitingForApproval, Snapshot(state, now.AddHours(1)).Status);
});

Test("question tool is waiting for user input", () =>
{
    var state = State(("tool.execution_start", new { toolCallId = "q", toolName = "functions.m_ask_user" }));
    Equal(ChatStatus.WaitingForInput, Snapshot(state).Status);
    state.Accept(Event("tool.execution_complete", new { toolCallId = "q" }));
    Equal(ChatStatus.Running, Snapshot(state).Status);
});

Test("external tool request is not double counted", () =>
{
    var state = State(("tool.execution_start", new { toolCallId = "a", toolName = "m_ask_user" }),
        ("external_tool.requested", new { toolCallId = "a", toolName = "m_ask_user", requestId = "x" }));
    Equal(ChatStatus.WaitingForInput, Snapshot(state).Status);
    state.Accept(Event("external_tool.completed", new { requestId = "x" }));
    Equal(ChatStatus.Running, Snapshot(state).Status);
});

Test("failed tool is not confused with a failed chat", () =>
{
    var state = State(("tool.execution_start", new { toolCallId = "a", toolName = "powershell" }),
        ("tool.execution_complete", new { toolCallId = "a", success = false }));
    Equal(ChatStatus.Running, Snapshot(state).Status);
});

Test("quiet threshold is three minutes, not a completion claim", () =>
{
    var state = State(("user.message", new { }));
    Equal(ChatStatus.Running, Snapshot(state, now.AddMinutes(3)).Status);
    Equal(ChatStatus.Quiet, Snapshot(state, now.AddMinutes(3).AddSeconds(1)).Status);
});

Test("dead owner or closed Scout cannot be reported running", () =>
{
    var state = State(("user.message", new { }));
    Equal(ChatStatus.Stopped, Snapshot(state, owner: false).Status);
    Equal(ChatStatus.Stopped, Snapshot(state, scout: false).Status);
});

Test("completed turn remains idle after Scout exits", () =>
{
    var state = State(("user.message", new { }), ("session.idle", new { }));
    Equal(ChatStatus.Idle, Snapshot(state, scout: false).Status);
});

Test("abort clears outstanding permissions and tools", () =>
{
    var state = State(("permission.requested", new { requestId = "a" }),
        ("tool.execution_start", new { toolCallId = "a", toolName = "powershell" }),
        ("abort", new { }));
    Equal(ChatStatus.Stopped, Snapshot(state).Status);
    state.Accept(Event("user.message"));
    Equal(ChatStatus.Running, Snapshot(state).Status);
});

Test("session error is explicit without retaining error contents", () =>
{
    var state = State(("user.message", new { }),
        ("session.error", new { message = "PRIVATE_ERROR", errorType = "generic" }));
    Equal(ChatStatus.Error, Snapshot(state).Status);
    Equal(false, JsonSerializer.Serialize(Snapshot(state)).Contains("PRIVATE_ERROR"));
});

Test("compaction preserves whether the chat was active", () =>
{
    var state = State(("session.start", new { }), ("session.compaction_start", new { }));
    Equal(ChatStatus.Running, Snapshot(state).Status);
    state.Accept(Event("session.compaction_complete"));
    Equal(ChatStatus.Idle, Snapshot(state).Status);
});

Test("malformed records are visible, never silently skipped", () =>
{
    var state = State(("user.message", new { }));
    state.Accept(Encoding.UTF8.GetBytes("{invalid"));
    Equal(ChatStatus.Unknown, Snapshot(state).Status);
    Equal(true, Snapshot(state).DataWarning?.Contains("malformed") == true);
    state.Accept(Event("session.idle"));
    Equal(ChatStatus.Idle, Snapshot(state).Status);
    Equal(true, Snapshot(state).DataWarning is not null);
});

Test("unexpected JSON shape is handled as corrupt data", () =>
{
    var state = new SessionState();
    state.Accept(Encoding.UTF8.GetBytes("[]"));
    Equal(ChatStatus.Unknown, Snapshot(state).Status);
});

Test("invalid lifecycle data is not treated as completion", () =>
{
    var state = State(("user.message", new { }));
    state.Accept(Event("assistant.message", "not an event object"));
    Equal(ChatStatus.Unknown, Snapshot(state).Status);
});

Test("a new round after idle gets a fresh elapsed-time origin", () =>
{
    var state = State(("user.message", new { }), ("session.idle", new { }));
    state.Accept(Event("assistant.turn_start", at: now.AddMinutes(1)));
    Equal<DateTimeOffset?>(now.AddMinutes(1), Snapshot(state, now.AddMinutes(1)).TurnStarted);
});

Test("read errors override stale running state", () =>
{
    var state = State(("user.message", new { }));
    Equal(ChatStatus.Unknown, state.Snapshot("x", "Test", true, true, now, "Cannot read file").Status);
});

Test("incremental journal reads preserve split UTF8 and partial lines", () =>
{
    var path = Path.Combine(scratch, "partial.jsonl");
    var record = Event("tool.execution_start", new { toolCallId = "a", toolName = "\u5de5\u5177" });
    var split = Array.FindIndex(record, b => b >= 0x80) + 1;
    Equal(true, split > 0);
    File.WriteAllBytes(path, record[..split]);
    using var reader = new JournalReader();
    reader.Read(path);
    Equal(true, reader.HasPartialRecord);
    Equal(ChatStatus.Idle, Snapshot(reader.State).Status);
    using (var file = new FileStream(path, FileMode.Append))
    {
        file.Write(record[split..]);
        file.WriteByte((byte)'\n');
    }
    reader.Read(path);
    Equal(false, reader.HasPartialRecord);
    Equal(ChatStatus.UsingTools, Snapshot(reader.State).Status);
    Equal("\u5de5\u5177", Snapshot(reader.State).Activity);
    reader.Read(path);
    Equal("\u5de5\u5177", Snapshot(reader.State).Activity);
});

Test("truncation resets old tool state", () =>
{
    var path = WriteEvents(Path.Combine(scratch, "truncate.jsonl"),
        Event("tool.execution_start", new { toolCallId = "a", toolName = "powershell" }),
        Event("permission.requested", new { requestId = "a" }));
    using var reader = new JournalReader();
    reader.Read(path);
    Equal(ChatStatus.WaitingForApproval, Snapshot(reader.State).Status);
    WriteEvents(path, Event("session.idle"));
    reader.Read(path);
    Equal(ChatStatus.Idle, Snapshot(reader.State).Status);
});

Test("CRLF records and multiple records per read work", () =>
{
    var path = Path.Combine(scratch, "crlf.jsonl");
    File.WriteAllText(path, Encoding.UTF8.GetString(Event("user.message")) + "\r\n"
        + Encoding.UTF8.GetString(Event("session.idle")) + "\r\n", new UTF8Encoding(false));
    using var reader = new JournalReader();
    reader.Read(path);
    Equal(ChatStatus.Idle, Snapshot(reader.State).Status);
});

Test("quoted and block titles preserve metadata", () =>
{
    var path = Path.Combine(scratch, "workspace.yaml");
    File.WriteAllText(path, "client_name: Microsoft Scout/0.1\nname: 'Today''s chat'\n");
    Equal("Today's chat", ScoutMonitor.ReadMetadata(path).Title);
    File.WriteAllText(path, "client_name: Microsoft Scout/0.1\nname: >-\n  A long\n  chat title\nupdated_at: now\n");
    Equal("A long chat title", ScoutMonitor.ReadMetadata(path).Title);
    File.WriteAllText(path, "client_name: Microsoft Scout/0.1\nname: \"Title with \\\"quotes\\\"\"\n");
    Equal("Title with \"quotes\"", ScoutMonitor.ReadMetadata(path).Title);
});

Test("monitor discovers Scout sessions, not unrelated CLI sessions", () =>
{
    var root = Path.Combine(scratch, "discovery");
    Directory.CreateDirectory(root);
    foreach (var client in new[] { "Microsoft Scout/0.23", "other-client/1" })
    {
        var directory = Path.Combine(root, Guid.NewGuid().ToString());
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "workspace.yaml"), $"client_name: {client}\nname: Fixture chat\n");
        WriteEvents(Path.Combine(directory, "events.jsonl"), Event("user.message"));
    }
    using var monitor = new ScoutMonitor(root, () => now, () => true, _ => true);
    var snapshot = monitor.Poll();
    Equal(1, snapshot.Sessions.Count);
    Equal(ChatStatus.Running, snapshot.Sessions[0].Status);
    Equal<string?>(null, snapshot.Error);
    Equal(1, monitor.Poll().Sessions.Count);
    foreach (var dir in Directory.GetDirectories(root))
    {
        File.Delete(Path.Combine(dir, "workspace.yaml"));
        File.Delete(Path.Combine(dir, "events.jsonl"));
        Directory.Delete(dir);
    }
    Equal(0, monitor.Poll().Sessions.Count);
});

Test("Scout titles map by backend ID, not by title or local ID", () =>
{
    var path = Path.Combine(scratch, "titles.json");
    var first = Guid.NewGuid().ToString();
    var second = Guid.NewGuid().ToString();
    File.WriteAllText(path, JsonSerializer.Serialize(new { activeSessionId = "chat-one", sessions = new object[]
    {
        new { id = "chat-one", backendId = first, name = "Same title", backendOrigin = "copilot" },
        new { id = "chat-two", backendId = second, name = "Same title" },
        new { id = "cloud-chat", backendId = "remote-id", name = "Remote", backendOrigin = "gateway" },
        new { id = "pending-chat", backendId = "pending:local", name = "Pending" },
        new { id = first, name = "Unmapped" }
    }}));
    var index = new ScoutTitleIndex(path, () => throw new Exception("Plaintext index must not read keys"));
    var titles = index.Read();
    Equal("chat-one", index.ActiveSessionId);
    Equal(2, titles.Count);
    Equal("chat-one", titles[first].SessionId);
    Equal("chat-two", titles[second].SessionId);
    Equal("Same title", titles[first].Name);
});

Test("title index rejects ambiguous or malformed mappings", () =>
{
    var path = Path.Combine(scratch, "invalid-titles.json");
    var id = Guid.NewGuid().ToString();
    foreach (var text in new[]
    {
        "[]", "{\"sessions\":{}}", "{\"sessions\":[null]}",
        JsonSerializer.Serialize(new { sessions = new[] { new { id = "a", backendId = id, name = "" } } }),
        JsonSerializer.Serialize(new { sessions = new[]
        {
            new { id = "a", backendId = id, name = "First" },
            new { id = "b", backendId = id, name = "Second" }
        } })
    })
    {
        File.WriteAllText(path, text);
        var rejected = false;
        try { new ScoutTitleIndex(path, () => []).Read(); }
        catch (InvalidDataException) { rejected = true; }
        Equal(true, rejected);
    }
});

Test("encrypted title index authenticates data and clears the working key", () =>
{
    var path = Path.Combine(scratch, "encrypted-titles.json");
    var id = Guid.NewGuid().ToString();
    var key = RandomNumberGenerator.GetBytes(32);
    var plaintext = JsonSerializer.SerializeToUtf8Bytes(new { sessions = new[]
    {
        new { id = "logical-chat", backendId = id, name = "Actual \u804a\u5929 title" }
    }});
    var envelope = new byte[32 + plaintext.Length];
    "MSE\u0001"u8.CopyTo(envelope);
    RandomNumberGenerator.Fill(envelope.AsSpan(4, 12));
    using (var aes = new AesGcm(key, 16))
        aes.Encrypt(envelope.AsSpan(4, 12), plaintext, envelope.AsSpan(32), envelope.AsSpan(16, 16));
    File.WriteAllBytes(path, envelope);
    var workingKey = key.ToArray();
    var index = new ScoutTitleIndex(path, () => workingKey);
    Equal("Actual \u804a\u5929 title", index.Read()[id].Name);
    Equal(true, workingKey.All(value => value == 0));

    envelope[^1] ^= 1;
    File.WriteAllBytes(path, envelope);
    workingKey = key.ToArray();
    var rejected = false;
    try { index.Read(); }
    catch (CryptographicException) { rejected = true; }
    Equal(true, rejected);
    Equal(true, workingKey.All(value => value == 0));
    envelope[3] = 2;
    File.WriteAllBytes(path, envelope);
    rejected = false;
    try { index.Read(); }
    catch (InvalidDataException) { rejected = true; }
    Equal(true, rejected);
    File.WriteAllBytes(path, "MSE\u0001"u8.ToArray());
    rejected = false;
    try { index.Read(); }
    catch (InvalidDataException) { rejected = true; }
    Equal(true, rejected);
    CryptographicOperations.ZeroMemory(key);
});

Test("monitor refreshes real titles without losing status or session identity", () =>
{
    var root = Path.Combine(scratch, "title-monitor");
    var id = Guid.NewGuid().ToString();
    var directory = Path.Combine(root, id);
    Directory.CreateDirectory(directory);
    var metadata = Path.Combine(directory, "workspace.yaml");
    File.WriteAllText(metadata, "client_name: Microsoft Scout/1\nname: Old runtime label\n");
    WriteEvents(Path.Combine(directory, "events.jsonl"), Event("user.message"));
    var indexPath = Path.Combine(root, "titles.json");
    void WriteTitle(string title) => File.WriteAllText(indexPath, JsonSerializer.Serialize(new { sessions = new[]
    {
        new { id = "logical-chat", backendId = id, name = title }
    }}));
    WriteTitle("Actual title");
    using var monitor = new ScoutMonitor(root, () => now, () => true, _ => true,
        new ScoutTitleIndex(indexPath, () => []));
    var snapshot = monitor.Poll();
    Equal<string?>(null, snapshot.TitleWarning);
    Equal("Actual title", snapshot.Sessions.Single().Title);
    Equal("logical-chat", snapshot.Sessions.Single().ScoutSessionId);
    Equal("Scout title", snapshot.Sessions.Single().TitleSource);
    Equal(ChatStatus.Running, snapshot.Sessions.Single().Status);
    WriteTitle("Renamed title");
    var renamed = monitor.Poll().Sessions.Single();
    Equal("Renamed title", renamed.Title);
    Equal(id, renamed.Id);
    Equal(ChatStatus.Running, renamed.Status);

    File.WriteAllText(indexPath, "{broken");
    snapshot = monitor.Poll();
    Equal(true, snapshot.TitleWarning is not null);
    Equal<string?>(null, snapshot.Error);
    Equal("Old runtime label", snapshot.Sessions.Single().Title);
    Equal<string?>(null, snapshot.Sessions.Single().ScoutSessionId);
    Equal(ChatStatus.Running, snapshot.Sessions.Single().Status);
    WriteTitle("Recovered title");
    Equal<string?>(null, monitor.Poll().TitleWarning);
    Equal("Recovered title", monitor.Poll().Sessions.Single().Title);

    File.WriteAllText(metadata, "client_name: Microsoft Scout/1\nname: \"invalid\\q\"\n");
    var unreadable = monitor.Poll().Sessions.Single();
    Equal("Recovered title", unreadable.Title);
    Equal(ChatStatus.Unknown, unreadable.Status);
    File.WriteAllText(metadata, "client_name: Microsoft Scout/1\nname: Old runtime label\n");
    File.WriteAllText(indexPath, "{\"sessions\":[]}");
    Equal<string?>(null, monitor.Poll().Sessions.Single().ScoutSessionId);
    Equal("Old runtime label", monitor.Poll().Sessions.Single().Title);
});

Test("missing source is an explicit error, not an empty success", () =>
{
    using var monitor = new ScoutMonitor(Path.Combine(scratch, "missing"), () => now, () => true, _ => true);
    Equal(true, monitor.Poll().Error is not null);
});

Test("stale locks cannot attach to reused process IDs", () =>
{
    var directory = Path.Combine(scratch, "locks");
    Directory.CreateDirectory(directory);
    using var process = Process.GetCurrentProcess();
    var path = Path.Combine(directory, $"inuse.{process.Id}.lock");
    File.WriteAllText(path, process.Id.ToString());
    using var monitor = new ScoutMonitor(scratch);
    Equal(true, monitor.HasLiveOwner(directory));
    File.SetLastWriteTimeUtc(path, process.StartTime.ToUniversalTime().AddMinutes(-1));
    Equal(false, monitor.HasLiveOwner(directory));
});

Test("old inactive history excluded but live sessions never age out", () =>
{
    var root = Path.Combine(scratch, "old");
    var directory = Path.Combine(root, Guid.NewGuid().ToString());
    Directory.CreateDirectory(directory);
    File.WriteAllText(Path.Combine(directory, "workspace.yaml"), "client_name: Microsoft Scout/1\nname: Old\n");
    var path = WriteEvents(Path.Combine(directory, "events.jsonl"), Event("user.message", at: now.AddDays(-30)));
    File.SetLastWriteTimeUtc(path, now.AddDays(-30).UtcDateTime);
    using var inactive = new ScoutMonitor(root, () => now, () => true, _ => false);
    Equal(0, inactive.Poll().Sessions.Count);
    using var active = new ScoutMonitor(root, () => now, () => true, _ => true);
    Equal(ChatStatus.Quiet, active.Poll().Sessions.Single().Status);
});

VsCodeTests.Run(scratch, now, Test);
CopilotTests.Run(scratch, now, Test);
MiniSessionTests.Run(scratch, now, Test);
SessionRunHistoryTests.Run(scratch, now, Test);
StatusPaletteTests.Run(Test);
AttentionTrackerTests.Run(now, Test);
AttentionSoundsTests.Run(Test);
BackgroundShellTests.Run(now, Test);

Test("session actions distinguish exact Scout selection from app-only fallbacks", () =>
{
    var chat = new ChatSnapshot("id", "Title", "model", ChatStatus.Idle, "Turn finished", now, now, true, null);
    Equal("Open Scout", SessionNavigation.Describe(chat).Label);
    Equal("Switch to chat", SessionNavigation.Describe(chat with { ScoutSessionId = "logical" }).Label);
    Equal("Open Copilot", SessionNavigation.Describe(chat with { Source = "GitHub Copilot" }).Label);
    Equal("Open VS Code", SessionNavigation.Describe(chat with { Source = "VS Code" }).Label);
    Equal("Show session files", SessionNavigation.Describe(chat with { Source = "Copilot CLI" }).Label);
});

Test("Scout navigation matches exact chat titles with supported sidebar decorations", () =>
{
    foreach (var name in new[]
    {
        "Chat title More actions", "Pinned: Chat title More actions",
        "Chat title Automation run More actions", "Pinned: Chat title Automation run More actions",
        "Chat title 3m ago More actions", "Pinned: Chat title 4h ago Automation run More actions",
        "Chat title 12/21/2026 More actions", "Chat title Just now More actions"
    })
        Equal(true, ScoutChatNavigation.MatchesRow(name, "Chat title"));
    foreach (var name in new[]
    {
        "Chat title extended More actions", "Chat titleX More actions", "Other Chat title More actions",
        "Pinned: Chat title malicious suffix More actions", "More actions", "Chat title More actions extra"
    })
        Equal(false, ScoutChatNavigation.MatchesRow(name, "Chat title"));
    Equal(false, ScoutChatNavigation.MatchesRow("More actions", ""));
    Equal(true, ScoutChatNavigation.MatchesRow("Pinned: Chat [a].* More actions", "Chat [a].*"));
});

if (args.Contains("--live-copilot"))
{
    Test("live Windows GitHub Copilot sessions", () =>
    {
        using var monitor = new CopilotMonitor();
        var watch = Stopwatch.StartNew();
        var snapshot = monitor.Poll();
        Equal<string?>(null, snapshot.Warning);
        Equal(true, snapshot.Sessions.Count > 0);
        Equal(true, snapshot.Sessions.Any(chat => chat.Source == CopilotMonitor.DesktopSource));
        Equal(true, snapshot.Sessions.All(chat => chat.SourceSessionId is not null && chat.Source != "Scout"));
        Console.WriteLine($"Copilot initial scan: {snapshot.Sessions.Count} chats in {watch.ElapsedMilliseconds} ms; " +
            $"live owners={snapshot.Sessions.Count(chat => chat.OwnerRunning)}; " +
            string.Join(", ", snapshot.Sessions.GroupBy(chat => chat.Status).Select(group => $"{group.Key}={group.Count()}")));
        watch.Restart();
        var second = monitor.Poll();
        Equal<string?>(null, second.Warning);
        Equal(snapshot.Sessions.Count, second.Sessions.Count);
        Console.WriteLine($"Copilot incremental scan: {watch.ElapsedMilliseconds} ms");
    });
}

if (args.Contains("--live-vscode"))
{
    Test("live VS Code sources", () =>
    {
        using var monitor = new VsCodeMonitor();
        var watch = Stopwatch.StartNew();
        var snapshot = monitor.Poll();
        Equal<string?>(null, snapshot.Warning);
        Equal(true, snapshot.Sessions.Count > 0);
        Equal(true, snapshot.Sessions.All(chat => chat.TitleSource == "VS Code title index"));
        Console.WriteLine($"VS Code initial scan: {snapshot.Sessions.Count} chats in {watch.ElapsedMilliseconds} ms; " +
            string.Join(", ", snapshot.Sessions.GroupBy(chat => chat.Status).Select(group => $"{group.Key}={group.Count()}")));
        watch.Restart();
        Equal(snapshot.Sessions.Count, monitor.Poll().Sessions.Count);
        Console.WriteLine($"VS Code incremental scan: {watch.ElapsedMilliseconds} ms");
    });
}

if (args.Contains("--live"))
{
    Test("live Scout data source", () =>
    {
        using var monitor = new ScoutMonitor();
        var watch = Stopwatch.StartNew();
        var snapshot = monitor.Poll();
        Equal<string?>(null, snapshot.Error);
        Equal<string?>(null, snapshot.TitleWarning);
        Equal(true, snapshot.Sessions.Any(s => s.ScoutSessionId is not null));
        Equal(true, snapshot.IsScoutRunning);
        Equal(true, snapshot.Sessions.Count > 0);
        Equal(true, snapshot.Sessions.Any(s => s.IsActive));
        Console.WriteLine($"Live initial scan: {snapshot.Sessions.Count} sessions in {watch.ElapsedMilliseconds} ms");
        Console.WriteLine($"Scout titles mapped: {snapshot.Sessions.Count(s => s.ScoutSessionId is not null)}; " +
            $"live-owner mappings: {snapshot.Sessions.Count(s => s.OwnerRunning && s.ScoutSessionId is not null)}/" +
            $"{snapshot.Sessions.Count(s => s.OwnerRunning)}");
        Console.WriteLine(string.Join(", ", snapshot.Sessions.GroupBy(s => s.Status).Select(g => $"{g.Key}={g.Count()}")));
        foreach (var session in snapshot.Sessions.Where(s => s.DataWarning is not null))
            Console.WriteLine($"WARNING {session.Id}: {session.DataWarning}");
        watch.Restart();
        var second = monitor.Poll();
        Console.WriteLine($"Live incremental scan: {second.Sessions.Count} sessions in {watch.ElapsedMilliseconds} ms");
        Equal(true, second.Sessions.Count > 0);
    });
}

// Delete only the fixture files created by this test run.
foreach (var file in Directory.EnumerateFiles(scratch, "*", SearchOption.AllDirectories))
    File.Delete(file);
foreach (var directory in Directory.EnumerateDirectories(scratch, "*", SearchOption.AllDirectories).OrderByDescending(p => p.Length))
    Directory.Delete(directory);
Directory.Delete(scratch);
Console.WriteLine($"{passed} passed; {failed} failed.");
return failed == 0 ? 0 : 1;
