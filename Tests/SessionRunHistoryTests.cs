using AgentSessionMonitor.Core;

public static class SessionRunHistoryTests
{
    public static void Run(string scratch, DateTimeOffset now, Action<string, Action> test)
    {
        ChatSnapshot Chat(string id, ChatStatus status = ChatStatus.Running,
            string activity = "Thinking / generating", DateTimeOffset? at = null) =>
            new(id, "Repeated title", "test-model", status, activity, at ?? now,
                now.AddMinutes(-1), true, null);
        ChatSnapshot Finished(string id, DateTimeOffset? at = null) =>
            Chat(id, ChatStatus.Idle, "Turn finished", at);
        MonitorSnapshot Snapshot(DateTimeOffset at, params ChatSnapshot[] chats) =>
            new(chats, at, "read-only-fixture", true, null);

        test("history restores distinct turns and reconciles a pending run without duplicating it", () =>
        {
            var history = new SessionRunHistory();
            history.Update(Snapshot(now, Chat("chat")));
            history.Update(Snapshot(now.AddSeconds(1), Finished("chat", now.AddSeconds(1))));
            var start = now.AddSeconds(2);
            history.Update(Snapshot(start, Chat("chat", at: start) with { TurnStarted = start }));
            var path = Path.Combine(scratch, "history-round-trip.json");
            File.WriteAllBytes(path, System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(history.Capture()));
            var state = System.Text.Json.JsonSerializer.Deserialize<RunHistoryState>(File.ReadAllBytes(path))!;
            var restored = SessionRunHistory.Restore(state, start);
            Equal(SessionRunOutcome.Unconfirmed, restored.Records[0].Outcome);
            var finished = Finished("chat", start.AddSeconds(1)) with { TurnStarted = start };
            restored.Update(Snapshot(start.AddSeconds(1), finished));
            restored.Update(Snapshot(start.AddSeconds(2), finished));
            Equal(2, restored.Records.Count);
            Equal(true, restored.Records.All(r => !r.FromSavedMetadata && r.IsTerminal));
            Equal(history.Records[0].Key, restored.Records[0].Key);
            var next = start.AddMinutes(1);
            restored.Update(Snapshot(next, Chat("chat", at: next) with { TurnStarted = next }));
            Equal(state.NextKey + 1, restored.Records[0].Key);
        });

        test("history preserves stale expiry and prevents replay of evicted runs after restart", () =>
        {
            var history = new SessionRunHistory();
            history.Update(Snapshot(now, Chat("gone")));
            history.MarkSourceUnavailable(now.AddMinutes(1));
            var state = history.Capture();
            Equal(true, SessionRunHistory.Restore(state, now.AddHours(1)).Records.Single().IsStale);
            Equal(0, SessionRunHistory.Restore(state, now.AddMinutes(61)).Records.Count);
            var full = new SessionRunHistory();
            full.Update(Snapshot(now, Enumerable.Range(0, SessionRunHistory.MaximumRecords + 1)
                .Select(n => Finished(n.ToString(), now.AddSeconds(-n)) with { TurnStarted = null }).ToArray()));
            var restored = SessionRunHistory.Restore(full.Capture(), now);
            restored.Update(Snapshot(now, Finished("old", now.AddDays(-1)) with { TurnStarted = null }));
            Equal(full.Capture().NextKey, restored.Capture().NextKey);
            Equal(SessionRunHistory.MaximumRecords, restored.Records.Count);
        });

        test("history seeds only explicit saved successful failed and cancelled outcomes", () =>
        {
            var history = new SessionRunHistory();
            history.Update(Snapshot(now,
                Finished("scout"),
                Chat("copilot", ChatStatus.Idle, "Task finished") with { Source = "GitHub Copilot" },
                Chat("code", ChatStatus.Idle, "Last saved VS Code request completed") with { Source = "VS Code" },
                Chat("failed", ChatStatus.Error, "Task reported failure; inspect the source app"),
                Chat("error", ChatStatus.Error, "Session reported an error; inspect the source app"),
                Chat("code-error", ChatStatus.Error, "Last saved VS Code request failed"),
                Chat("cancel", ChatStatus.Stopped, "Turn stopped"),
                Chat("closed", ChatStatus.Stopped, "Session closed before a final response"),
                Chat("code-cancel", ChatStatus.Stopped, "Last saved VS Code request was cancelled"),
                Chat("idle", ChatStatus.Idle, "No turn recorded"),
                Chat("resume", ChatStatus.Idle, "Session resumed"),
                Chat("generic", ChatStatus.Idle, "Completed"),
                Chat("missing", ChatStatus.Stopped, "Session process is no longer running"),
                Chat("absent-app", ChatStatus.Stopped, "Scout is not running"),
                Chat("unfinished-code", ChatStatus.Stopped, "VS Code is not running; unfinished saved request"),
                Chat("unknown", ChatStatus.Unknown, "Turn finished")));
            Equal(9, history.Records.Count);
            Equal(3, history.Records.Count(record => record.Outcome == SessionRunOutcome.Completed));
            Equal(3, history.Records.Count(record => record.Outcome == SessionRunOutcome.Failed));
            Equal(3, history.Records.Count(record => record.Outcome == SessionRunOutcome.Cancelled));
            Equal(true, history.Records.All(record => record.FromSavedMetadata && record.EndedAt == now));
        });

        test("history records observed turns separately even with identical session and title", () =>
        {
            var history = new SessionRunHistory();
            history.Update(Snapshot(now, Chat("same")));
            var firstKey = history.Records.Single().Key;
            history.Update(Snapshot(now.AddSeconds(1), Finished("same", now.AddSeconds(1))));
            var start = now.AddSeconds(2);
            history.Update(Snapshot(start, Chat("same", at: start) with { TurnStarted = start }));
            history.Update(Snapshot(start.AddSeconds(1),
                Finished("same", start.AddSeconds(1)) with { TurnStarted = start }));
            Equal(2, history.Records.Count);
            Equal(2, history.Records.Select(record => record.Key).Distinct().Count());
            Equal(true, history.Records.All(record => !record.FromSavedMetadata));
            Equal(true, history.Records.All(record => record.Outcome == SessionRunOutcome.Completed));
            Equal<DateTimeOffset?>(now.AddSeconds(1), history.Records.Single(record => record.Key == firstKey).EndedAt);
            Equal<DateTimeOffset?>(start, history.Records[0].StartedAt);
        });

        test("history different source-qualified sessions never merge on title", () =>
        {
            var history = new SessionRunHistory();
            history.Update(Snapshot(now, Finished("scout:one"),
                Finished("copilot:one") with { Source = "GitHub Copilot" },
                Finished("code:one") with { Source = "VS Code" }));
            Equal(3, history.Records.Count);
            Equal(3, history.Records.Select(record => record.Key).Distinct().Count());
        });

        test("history repeated saved outcomes update titles without duplicating or changing end time", () =>
        {
            var history = new SessionRunHistory();
            history.Update(Snapshot(now, Finished("repeat")));
            var key = history.Records.Single().Key;
            history.Update(Snapshot(now.AddMinutes(1), Finished("repeat") with { Title = "Renamed session" }));
            history.Update(Snapshot(now.AddMinutes(2),
                Finished("repeat", now.AddMinutes(2)) with { Title = "Renamed session" }));
            Equal(1, history.Records.Count);
            Equal(key, history.Records.Single().Key);
            Equal("Renamed session", history.Records.Single().Chat.Title);
            Equal<DateTimeOffset?>(now, history.Records.Single().EndedAt);
        });

        test("history captures a short saved turn between polls", () =>
        {
            var history = new SessionRunHistory();
            history.Update(Snapshot(now, Finished("quick")));
            history.Update(Snapshot(now.AddSeconds(2),
                Finished("quick", now.AddSeconds(2)) with { TurnStarted = now.AddSeconds(1) }));
            Equal(2, history.Records.Count);
            Equal(true, history.Records.All(record => record.FromSavedMetadata));
        });

        test("history disappearance is unconfirmed with no end and expires exactly one hour later", () =>
        {
            var history = new SessionRunHistory();
            history.Update(Snapshot(now, Chat("missing")));
            var firstMissing = now.AddMinutes(10);
            history.Update(Snapshot(firstMissing));
            var record = history.Records.Single();
            Equal(SessionRunOutcome.Unconfirmed, record.Outcome);
            Equal<DateTimeOffset?>(null, record.EndedAt);
            Equal<DateTimeOffset?>(firstMissing, record.StaleSince);
            history.Update(Snapshot(firstMissing.AddMinutes(30)));
            history.Update(Snapshot(firstMissing.AddHours(1).AddTicks(-1)));
            Equal(1, history.Records.Count);
            Equal<DateTimeOffset?>(firstMissing, history.Records.Single().StaleSince);
            history.Update(Snapshot(firstMissing.AddHours(1)));
            Equal(0, history.Records.Count);
        });

        test("history source-error recovery preserves run identity and removes stale state", () =>
        {
            var history = new SessionRunHistory();
            history.Update(Snapshot(now, Chat("recover")));
            var key = history.Records.Single().Key;
            history.MarkSourceUnavailable(now.AddMinutes(1));
            history.MarkSourceUnavailable(now.AddMinutes(30));
            history.Update(Snapshot(now.AddMinutes(40), Chat("recover", ChatStatus.Quiet)));
            Equal(key, history.Records.Single().Key);
            Equal(false, history.Records.Single().IsStale);
            Equal(SessionRunOutcome.InProgress, history.Records.Single().Outcome);
            history.MarkSourceUnavailable(now.AddMinutes(45));
            history.MarkSourceUnavailable(now.AddMinutes(104));
            Equal(1, history.Records.Count);
            history.MarkSourceUnavailable(now.AddMinutes(105));
            Equal(0, history.Records.Count);
        });

        test("history never fabricates outcomes for generic idle process loss or unknown evidence", () =>
        {
            foreach (var state in new[]
            {
                (ChatStatus.Idle, "Session resumed"),
                (ChatStatus.Stopped, "Session process is no longer running"),
                (ChatStatus.Unknown, "Turn finished"),
                (ChatStatus.Error, "Unrecognized error evidence")
            })
            {
                var history = new SessionRunHistory();
                history.Update(Snapshot(now, Chat("uncertain")));
                history.Update(Snapshot(now.AddSeconds(1),
                    Chat("uncertain", state.Item1, state.Item2, now.AddSeconds(1))));
                Equal(SessionRunOutcome.Unconfirmed, history.Records.Single().Outcome);
                Equal<DateTimeOffset?>(null, history.Records.Single().EndedAt);
            }
        });

        test("history old completion cannot end a newer observed turn", () =>
        {
            var history = new SessionRunHistory();
            var old = Finished("replay");
            history.Update(Snapshot(now, old));
            var start = now.AddMinutes(1);
            history.Update(Snapshot(start, Chat("replay", at: start) with { TurnStarted = start }));
            history.Update(Snapshot(start.AddSeconds(1), old));
            Equal(2, history.Records.Count);
            Equal(SessionRunOutcome.InProgress, history.Records[0].Outcome);
            Equal<DateTimeOffset?>(null, history.Records[0].EndedAt);
        });

        test("history new turn leaves an unfinished previous turn unconfirmed and stale", () =>
        {
            var history = new SessionRunHistory();
            history.Update(Snapshot(now, Chat("new-turn")));
            var start = now.AddMinutes(1);
            history.Update(Snapshot(start, Chat("new-turn", at: start) with { TurnStarted = start }));
            Equal(2, history.Records.Count);
            Equal(SessionRunOutcome.InProgress, history.Records[0].Outcome);
            Equal(true, history.Records[1].IsStale);
            Equal<DateTimeOffset?>(null, history.Records[1].EndedAt);
        });

        test("history stale records sort after both fresh active and completed runs", () =>
        {
            var history = new SessionRunHistory();
            history.Update(Snapshot(now, Chat("missing")));
            history.Update(Snapshot(now.AddMinutes(1), Chat("active"),
                Finished("saved", now.AddMinutes(-10)) with { TurnStarted = now.AddMinutes(-11) }));
            Equal("missing", history.Records[^1].Chat.Id);
            Equal(true, history.Records[^1].IsStale);
        });

        test("history terminal records remain historical after their session disappears", () =>
        {
            var history = new SessionRunHistory();
            history.Update(Snapshot(now, Finished("historic")));
            history.Update(Snapshot(now.AddHours(2)));
            Equal(1, history.Records.Count);
            Equal(false, history.Records.Single().IsStale);
            Equal<DateTimeOffset?>(now, history.Records.Single().EndedAt);
        });

        test("history missing starts stay unknown and first observation is not a fake start", () =>
        {
            var history = new SessionRunHistory();
            history.Update(Snapshot(now, Chat("undated") with { TurnStarted = null, LastActivity = null }));
            Equal<DateTimeOffset?>(null, history.Records.Single().StartedAt);
            Equal(now, history.Records.Single().FirstObservedAt);
            history.Update(Snapshot(now.AddSeconds(1),
                Finished("undated", now.AddSeconds(1)) with { TurnStarted = null }));
            Equal(1, history.Records.Count);
            Equal<DateTimeOffset?>(null, history.Records.Single().StartedAt);
            Equal<DateTimeOffset?>(now.AddSeconds(1), history.Records.Single().EndedAt);
        });

        test("history rejects undated future or backwards saved outcomes", () =>
        {
            var history = new SessionRunHistory();
            history.Update(Snapshot(now,
                Finished("undated") with { LastActivity = null },
                Finished("future", now.AddTicks(1)),
                Finished("backwards", now.AddMinutes(-2)),
                Finished("future-start") with { TurnStarted = now.AddTicks(1) }));
            Equal(0, history.Records.Count);
        });

        test("history retains the latest two hundred records with stable keys across repeat polls", () =>
        {
            var history = new SessionRunHistory();
            var chats = Enumerable.Range(0, SessionRunHistory.MaximumRecords + 10)
                .Select(index => Finished($"run-{index:D3}", now.AddMinutes(-index))
                    with { TurnStarted = now.AddMinutes(-index - 1) }).ToArray();
            history.Update(Snapshot(now, chats));
            Equal(SessionRunHistory.MaximumRecords, history.Records.Count);
            Equal("run-000", history.Records[0].Chat.Id);
            Equal("run-199", history.Records[^1].Chat.Id);
            var keys = string.Join(",", history.Records.Select(record => record.Key));
            history.Update(Snapshot(now.AddSeconds(1), chats));
            Equal(keys, string.Join(",", history.Records.Select(record => record.Key)));
        });

        test("history duplicate IDs and out-of-order polls do not create extra runs", () =>
        {
            var history = new SessionRunHistory();
            var chat = Chat("ordered");
            history.Update(Snapshot(now, chat, chat));
            history.Update(Snapshot(now.AddSeconds(2), Finished("ordered", now.AddSeconds(2))));
            history.Update(Snapshot(now.AddSeconds(1), chat));
            Equal(1, history.Records.Count);
            Equal(SessionRunOutcome.Completed, history.Records.Single().Outcome);
        });
    }

    private static void Equal<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException($"Expected {expected}; got {actual}");
    }
}
