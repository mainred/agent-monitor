using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using AgentSessionMonitor.Core;

internal static class VsCodeTests
{
    internal static void Run(string scratch, DateTimeOffset now, Action<string, Action> test)
    {
        var id = Guid.NewGuid().ToString();
        object Request(int state) => new
        {
            timestamp = now.ToUnixTimeMilliseconds(), modelId = "copilot/test-model",
            modelState = new { value = state }, message = new { text = "PRIVATE_MESSAGE" },
            response = new[] { new { kind = "markdownContent", content = "PRIVATE_RESPONSE" } }
        };
        object Initial(params object[] requests) => new
        {
            kind = 0, v = new { version = 3, sessionId = id, requests }
        };
        string Log(string name, params object[] records)
        {
            var path = Path.Combine(scratch, name + ".jsonl");
            File.WriteAllLines(path, records.Select(record => JsonSerializer.Serialize(record)));
            return path;
        }
        void Append(string path, object record) => File.AppendAllText(path, JsonSerializer.Serialize(record) + "\n");
        ChatSnapshot Chat(bool running = true) => new(id, "Actual VS Code title", "Unknown", ChatStatus.Unknown,
            "", now, null, running, null) { Source = "VS Code" };

        test("VS Code journals preserve running, waiting, completion and cancellation", () =>
        {
            var path = Log("vscode-lifecycle", Initial(Request(0)));
            using var reader = new VsCodeJournal();
            reader.Read(path, id);
            Equal(ChatStatus.Running, reader.Apply(Chat(), now).Status);
            Equal("copilot/test-model", reader.Apply(Chat(), now).Model);
            Equal(ChatStatus.Quiet, reader.Apply(Chat(), now.AddMinutes(4)).Status);
            Equal(ChatStatus.Stopped, reader.Apply(Chat(false), now).Status);
            Append(path, new { kind = 1, k = new object[] { "requests", 0, "modelState" }, v = new { value = 4 } });
            reader.Read(path, id);
            Equal(ChatStatus.WaitingForInput, reader.Apply(Chat(), now.AddHours(1)).Status);
            Append(path, new { kind = 1, k = new object[] { "requests", 0, "modelState" },
                v = new { value = 1, completedAt = now.AddSeconds(1).ToUnixTimeMilliseconds() } });
            reader.Read(path, id);
            Equal(ChatStatus.Idle, reader.Apply(Chat(), now).Status);
            Equal<DateTimeOffset?>(now.AddSeconds(1), reader.Apply(Chat(), now).LastActivity);
            Append(path, new { kind = 2, k = new[] { "requests" }, v = new[] { Request(2) } });
            reader.Read(path, id);
            Equal(ChatStatus.Stopped, reader.Apply(Chat(), now).Status);
            Append(path, new { kind = 2, k = new[] { "requests" }, i = 1 });
            reader.Read(path, id);
            Equal(ChatStatus.Idle, reader.Apply(Chat(), now).Status);
            Append(path, new { kind = 1, k = new object[] { "requests", 0, "result" },
                v = new { errorDetails = new { code = "failed", message = "PRIVATE_ERROR" } } });
            reader.Read(path, id);
            Equal(ChatStatus.Error, reader.Apply(Chat(), now).Status);
            Equal(false, JsonSerializer.Serialize(reader.Apply(Chat(), now)).Contains("PRIVATE_"));
        });

        test("VS Code journal deletion, request replacement and compaction work", () =>
        {
            var path = Log("vscode-replace", Initial(Request(0)));
            using var reader = new VsCodeJournal();
            reader.Read(path, id);
            Append(path, new { kind = 3, k = new object[] { "requests", 0, "modelState" } });
            reader.Read(path, id);
            Equal(ChatStatus.Unknown, reader.Apply(Chat(), now).Status);
            Append(path, new { kind = 1, k = new object[] { "requests", 0 }, v = Request(3) });
            reader.Read(path, id);
            Equal(ChatStatus.Error, reader.Apply(Chat(), now).Status);
            File.WriteAllText(path, JsonSerializer.Serialize(Initial(Request(1))) + "\n");
            reader.Read(path, id);
            Equal(ChatStatus.Idle, reader.Apply(Chat(), now).Status);
            Append(path, new { kind = 1, k = new[] { "requests" }, v = new[] { Request(0), Request(4) } });
            reader.Read(path, id);
            Equal(ChatStatus.WaitingForInput, reader.Apply(Chat(), now).Status);
            File.WriteAllText(path, JsonSerializer.Serialize(Initial(Request(0))) + "\n");
            reader.Read(path, id);
            File.WriteAllText(path, JsonSerializer.Serialize(Initial(Request(0), Request(1))) + "\n");
            reader.Read(path, id);
            Equal(ChatStatus.Idle, reader.Apply(Chat(), now).Status);
        });

        test("VS Code partial and corrupt records cannot invent a completed chat", () =>
        {
            var path = Log("vscode-partial", Initial(Request(0)));
            using var reader = new VsCodeJournal();
            var line = JsonSerializer.Serialize(new { kind = 1, k = new object[] { "requests", 0, "modelState" }, v = new { value = 1 } });
            File.AppendAllText(path, line[..20]);
            reader.Read(path, id);
            Equal(true, reader.HasPartialRecord);
            Equal(ChatStatus.Running, reader.Apply(Chat(), now).Status);
            File.AppendAllText(path, line[20..] + "\n");
            reader.Read(path, id);
            Equal(false, reader.HasPartialRecord);
            Equal(ChatStatus.Idle, reader.Apply(Chat(), now).Status);
            File.AppendAllText(path, "{bad}\n");
            Throws<InvalidDataException>(() => reader.Read(path, id));
            File.WriteAllText(path, JsonSerializer.Serialize(Initial(Request(0))) + "\n");
            reader.Read(path, id);
            Equal(ChatStatus.Running, reader.Apply(Chat(), now).Status);
            Throws<InvalidDataException>(() => reader.Read(path, Guid.NewGuid().ToString()));
        });

        test("legacy VS Code snapshots use explicit result or cancellation evidence", () =>
        {
            var path = Path.Combine(scratch, "vscode-flat.json");
            File.WriteAllText(path, JsonSerializer.Serialize(new { version = 3, sessionId = id, requests = new[]
            {
                new { timestamp = now.ToUnixTimeMilliseconds(), result = new { }, isCanceled = false }
            }}));
            using var reader = new VsCodeJournal();
            reader.Read(path, id);
            Equal(ChatStatus.Idle, reader.Apply(Chat(), now).Status);
            File.WriteAllText(path, JsonSerializer.Serialize(new { version = 3, sessionId = id, requests = new[]
            {
                new { timestamp = now.ToUnixTimeMilliseconds(), isCanceled = true }
            }}));
            reader.Read(path, id);
            Equal(ChatStatus.Stopped, reader.Apply(Chat(), now).Status);
        });

        test("VS Code read-only index joins titles to journals, not persisted fake stopped states", () =>
        {
            var root = Path.Combine(scratch, "vscode-data");
            var workspace = Path.Combine(root, "User", "workspaceStorage", "fixture");
            var chats = Path.Combine(workspace, "chatSessions");
            Directory.CreateDirectory(chats);
            var path = Path.Combine(chats, id + ".jsonl");
            File.WriteAllText(path, JsonSerializer.Serialize(Initial(Request(0))) + "\n");
            var otherId = Guid.NewGuid().ToString();
            var externalId = "agent-host-copilotcli:/" + Guid.NewGuid();
            var entries = new Dictionary<string, object>
            {
                [id] = new { sessionId = id, title = "Same title", lastMessageDate = now.ToUnixTimeMilliseconds(), lastResponseState = 2 },
                [otherId] = new { sessionId = otherId, title = "Same title", lastMessageDate = now.ToUnixTimeMilliseconds(), lastResponseState = 1 },
                [externalId] = new { sessionId = externalId, title = "External chat", lastMessageDate = now.ToUnixTimeMilliseconds(), lastResponseState = 2, isExternal = true },
                ["empty"] = new { isEmpty = true },
                ["old"] = new { sessionId = "old", title = "Old", lastMessageDate = now.AddDays(-8).ToUnixTimeMilliseconds(), lastResponseState = 1 }
            };
            var database = Path.Combine(workspace, "state.vscdb");
            void Store() => WriteDatabase(database, JsonSerializer.Serialize(new { version = 1, entries, inputText = "PRIVATE_DRAFT" }));
            Store();
            var before = SHA256.HashData(File.ReadAllBytes(database));
            using var monitor = new VsCodeMonitor([new(root, "VS Code", "Code")], _ => true, () => now);
            var snapshot = monitor.Poll();
            Equal<string?>(null, snapshot.Warning);
            Equal(3, snapshot.Sessions.Count);
            Equal(2, snapshot.Sessions.Count(chat => chat.Title == "Same title"));
            Equal(ChatStatus.Running, snapshot.Sessions.Single(chat => chat.SourceSessionId == id).Status);
            Equal(ChatStatus.Unknown, snapshot.Sessions.Single(chat => chat.SourceSessionId == externalId).Status);
            Equal(true, snapshot.Sessions.Single(chat => chat.SourceSessionId == externalId).DataWarning is not null);
            Equal(false, JsonSerializer.Serialize(snapshot).Contains("PRIVATE_"));
            Equal(true, before.SequenceEqual(SHA256.HashData(File.ReadAllBytes(database))));
            entries[id] = new { sessionId = id, title = "Renamed", lastMessageDate = now.ToUnixTimeMilliseconds(), lastResponseState = 2 };
            Store();
            Equal("Renamed", monitor.Poll().Sessions.Single(chat => chat.SourceSessionId == id).Title);
            var broken = Path.Combine(root, "User", "workspaceStorage", "broken");
            Directory.CreateDirectory(broken);
            File.WriteAllText(Path.Combine(broken, "state.vscdb"), "not a sqlite database");
            snapshot = monitor.Poll();
            Equal(true, snapshot.Warning is not null);
            Equal(3, snapshot.Sessions.Count);
            File.Delete(Path.Combine(broken, "state.vscdb"));
            var scout = Path.Combine(scratch, "isolated-scout");
            Directory.CreateDirectory(scout);
            using var isolated = new ChatMonitor(scout);
            Equal(false, isolated.Poll().IncludesVsCode);
            using var combined = new ChatMonitor(scout, root);
            Equal(true, combined.Poll().IncludesVsCode);
            Equal(3, combined.Poll().Sessions.Count);
        });

        test("VS Code global and copied workspace entries are deduplicated", () =>
        {
            var root = Path.Combine(scratch, "vscode-duplicates");
            var entry = new { sessionId = id, title = "Copied chat", lastMessageDate = now.ToUnixTimeMilliseconds(), lastResponseState = 1 };
            foreach (var store in new[] { "globalStorage", Path.Combine("workspaceStorage", "first"), Path.Combine("profiles", "profile", "globalStorage") })
            {
                var folder = Path.Combine(root, "User", store);
                Directory.CreateDirectory(folder);
                WriteDatabase(Path.Combine(folder, "state.vscdb"), JsonSerializer.Serialize(new { version = 1, entries = new Dictionary<string, object> { [id] = entry } }));
            }
            using var monitor = new VsCodeMonitor([new(root, "VS Code", "Code")], _ => false, () => now);
            Equal(1, monitor.Poll().Sessions.Count);
        });

        test("explicit missing VS Code data roots report a source warning", () =>
        {
            using var monitor = new VsCodeMonitor(Path.Combine(scratch, "missing-vscode"));
            Equal(true, monitor.Poll().Warning is not null);
        });
    }

    internal static void WriteDatabase(string path, string index)
    {
        IntPtr database = IntPtr.Zero;
        try
        {
            if (sqlite3_open_v2(path, out database, 6, IntPtr.Zero) != 0)
                throw new IOException("Could not create fixture database.");
            var sql = "CREATE TABLE IF NOT EXISTS ItemTable (key TEXT UNIQUE, value BLOB); " +
                "INSERT OR REPLACE INTO ItemTable VALUES ('chat.ChatSessionStore.index','" + index.Replace("'", "''") + "');";
            if (sqlite3_exec(database, sql, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero) != 0)
                throw new IOException("Could not write fixture database.");
        }
        finally { if (database != IntPtr.Zero) sqlite3_close_v2(database); }
    }

    private static void Equal<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException($"Expected {expected}; got {actual}");
    }

    private static void Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}.");
    }

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_open_v2([MarshalAs(UnmanagedType.LPUTF8Str)] string path, out IntPtr database, int flags, IntPtr vfs);
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_exec(IntPtr database, [MarshalAs(UnmanagedType.LPUTF8Str)] string sql, IntPtr callback, IntPtr data, IntPtr error);
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_close_v2(IntPtr database);
}
