using System.Text.Json;
using AgentSessionMonitor.Core;

public static class AttentionTrackerTests
{
    public static void Run(DateTimeOffset now, Action<string, Action> test)
    {
        ChatSnapshot Chat(string id = "chat", ChatStatus status = ChatStatus.Running,
            DateTimeOffset? at = null, string activity = "Thinking / generating") =>
            new(id, "Repeated title", "test-model", status, activity, at ?? now,
                now.AddMinutes(-1), true, null);
        ChatSnapshot Finished(string id = "chat", DateTimeOffset? at = null) =>
            Chat(id, ChatStatus.Idle, at, "Turn finished");
        ChatSnapshot Wait(DateTimeOffset at, ChatStatus status = ChatStatus.WaitingForApproval) =>
            Chat(status: status, at: at);
        MonitorSnapshot Snapshot(DateTimeOffset at, params ChatSnapshot[] chats) =>
            new(chats, at, "metadata-only", true, null);

        test("attention initial snapshots and imported first-seen sessions are silent baselines", () =>
        {
            var tracker = new AttentionTracker();
            Equal(0, tracker.Update(Snapshot(now, Finished("done"),
                Chat("approval", ChatStatus.WaitingForApproval),
                Chat("input", ChatStatus.WaitingForInput),
                Chat("failure", ChatStatus.Error, activity: "Last saved VS Code request failed"))).Count);
            Equal(0, tracker.Update(Snapshot(now.AddSeconds(1),
                Chat("new", ChatStatus.WaitingForApproval))).Count);
            Equal(0, tracker.UnreadCount);
            Equal(0, tracker.Records.Count);
        });

        test("attention first-seen fresh turns alert for waits and explicit terminal outcomes", () =>
        {
            var tracker = new AttentionTracker();
            tracker.Update(Snapshot(now));
            var start = now.AddSeconds(1);
            var end = now.AddSeconds(2);
            var added = tracker.Update(Snapshot(now.AddSeconds(3),
                Chat("approval", ChatStatus.WaitingForApproval, end) with { TurnStarted = start },
                Chat("input", ChatStatus.WaitingForInput, end) with { TurnStarted = start },
                Finished("complete", end) with { TurnStarted = start },
                Chat("failed", ChatStatus.Error, end, "Last saved VS Code request failed")
                    with { TurnStarted = start }));
            Equal(4, added.Count);
            Equal(4, added.Select(item => item.Kind).Distinct().Count());
            Equal(true, added.All(item => item.OccurredAt == end && !item.Seen));
            Equal(0, tracker.Update(Snapshot(now.AddSeconds(4),
                added.Select(item => item.Chat).ToArray())).Count);
            Equal(4, tracker.UnreadCount);
        });

        test("attention first-seen freshness includes the previous poll boundary", () =>
        {
            var tracker = new AttentionTracker();
            tracker.Update(Snapshot(now));
            Equal(2, tracker.Update(Snapshot(now.AddSeconds(1),
                Finished("complete", now) with { TurnStarted = now },
                Chat("approval", ChatStatus.WaitingForApproval, now) with { TurnStarted = now })).Count);
        });

        test("attention first-seen imported undated future and malformed turns baseline silently", () =>
        {
            var tracker = new AttentionTracker();
            tracker.Update(Snapshot(now));
            var end = now.AddSeconds(2);
            Equal(0, tracker.Update(Snapshot(now.AddSeconds(3),
                Finished("old", end),
                Chat("old-wait", ChatStatus.WaitingForApproval, end),
                Finished("undated-start", end) with { TurnStarted = null },
                Chat("undated-wait", ChatStatus.WaitingForApproval, end) with { TurnStarted = null },
                Finished("undated-end", end) with { TurnStarted = now, LastActivity = null },
                Chat("undated-wait-end", ChatStatus.WaitingForApproval, end)
                    with { TurnStarted = now, LastActivity = null },
                Finished("future", now.AddSeconds(4)) with { TurnStarted = now },
                Finished("reversed", end) with { TurnStarted = now.AddSeconds(3) },
                Chat("warning", ChatStatus.WaitingForApproval, end)
                    with { TurnStarted = now, DataWarning = "Malformed state" })).Count);
            Equal(0, tracker.UnreadCount);
        });

        test("attention first-seen short turns must start since the immediately previous poll", () =>
        {
            var tracker = new AttentionTracker();
            tracker.Update(Snapshot(now));
            tracker.Update(Snapshot(now.AddSeconds(2)));
            Equal(0, tracker.Update(Snapshot(now.AddSeconds(4),
                Finished(at: now.AddSeconds(3)) with { TurnStarted = now.AddSeconds(1) })).Count);
        });

        test("attention fresh timestamps cannot bypass startup or restored startup silence", () =>
        {
            var tracker = new AttentionTracker();
            Equal(0, tracker.Update(Snapshot(now,
                Wait(now) with { TurnStarted = now },
                Finished("complete", now) with { TurnStarted = now })).Count);
            var restored = AttentionTracker.Restore(tracker.Capture());
            var first = now.AddSeconds(1);
            Equal(0, restored.Update(Snapshot(first,
                Chat("new-approval", ChatStatus.WaitingForApproval, first) with { TurnStarted = first },
                Finished("new-complete", first) with { TurnStarted = first })).Count);
            var next = now.AddSeconds(2);
            Equal(1, restored.Update(Snapshot(next,
                Finished("later-complete", next) with { TurnStarted = next })).Count);
        });

        test("attention initially unknown new sessions still require a silent trusted baseline", () =>
        {
            var tracker = new AttentionTracker();
            tracker.Update(Snapshot(now));
            var start = now.AddSeconds(1);
            tracker.Update(Snapshot(start,
                Chat(status: ChatStatus.Unknown, at: start) with { TurnStarted = start }));
            Equal(0, tracker.Update(Snapshot(now.AddSeconds(2),
                Wait(now.AddSeconds(2)) with { TurnStarted = start })).Count);
            Equal(0, tracker.Update(Snapshot(now.AddSeconds(3),
                Wait(now.AddSeconds(3)) with { TurnStarted = start })).Count);
        });

        test("attention explicit completion follows every observed active status", () =>
        {
            foreach (var status in new[]
            {
                ChatStatus.Running, ChatStatus.UsingTools, ChatStatus.WaitingForApproval,
                ChatStatus.WaitingForInput, ChatStatus.Quiet
            })
            {
                var tracker = new AttentionTracker();
                tracker.Update(Snapshot(now, Chat(status: status)));
                var at = now.AddSeconds(1);
                var added = tracker.Update(Snapshot(at, Finished(at: at)));
                Equal(AttentionKind.Completed, added.Single().Kind);
                Equal(at, added.Single().OccurredAt);
                Equal("chat", tracker.Records.Single().Chat.Id);
                Equal(1, tracker.UnreadCount);
                Equal(0, tracker.Update(Snapshot(now.AddSeconds(2), Finished(at: at))).Count);
                Equal(0, tracker.Update(Snapshot(now.AddSeconds(3), Finished(at: now.AddSeconds(3)))).Count);
            }
        });

        test("attention source-specific successful and failed outcomes are explicit", () =>
        {
            foreach (var (activity, status, kind) in new[]
            {
                ("Turn finished", ChatStatus.Idle, AttentionKind.Completed),
                ("Task finished", ChatStatus.Idle, AttentionKind.Completed),
                ("Last saved VS Code request completed", ChatStatus.Idle, AttentionKind.Completed),
                ("Task reported failure; inspect the source app", ChatStatus.Error, AttentionKind.Failed),
                ("Session reported an error; inspect the source app", ChatStatus.Error, AttentionKind.Failed),
                ("Last saved VS Code request failed", ChatStatus.Error, AttentionKind.Failed)
            })
            {
                var tracker = new AttentionTracker();
                tracker.Update(Snapshot(now, Chat()));
                Equal(kind, tracker.Update(Snapshot(now.AddSeconds(1),
                    Chat(status: status, at: now.AddSeconds(1), activity: activity))).Single().Kind);
                Equal(0, tracker.Update(Snapshot(now.AddSeconds(2),
                    Chat(status: status, at: now.AddSeconds(2), activity: activity))).Count);
            }
        });

        test("attention wait entry ignores repeated polls and changing timestamps", () =>
        {
            var tracker = new AttentionTracker();
            tracker.Update(Snapshot(now, Chat()));
            var at = now.AddSeconds(1);
            Equal(AttentionKind.Approval, tracker.Update(Snapshot(at, Wait(at))).Single().Kind);
            for (var n = 2; n < 6; n++)
                Equal(0, tracker.Update(Snapshot(now.AddSeconds(n), Wait(now.AddSeconds(n)))).Count);
            Equal(AttentionKind.Input, tracker.Update(Snapshot(now.AddSeconds(6),
                Wait(now.AddSeconds(6), ChatStatus.WaitingForInput))).Single().Kind);
            Equal(0, tracker.Update(Snapshot(now.AddSeconds(7),
                Wait(now.AddSeconds(7), ChatStatus.WaitingForInput))).Count);
            Equal(AttentionKind.Approval, tracker.Update(Snapshot(now.AddSeconds(8),
                Wait(now.AddSeconds(8)))).Single().Kind);
            Equal(3, tracker.Records.Count);
        });

        test("attention genuine progress rearms approval in the same turn", () =>
        {
            foreach (var status in new[] { ChatStatus.Running, ChatStatus.UsingTools })
            {
                var tracker = new AttentionTracker();
                tracker.Update(Snapshot(now, Chat()));
                tracker.Update(Snapshot(now.AddSeconds(1), Wait(now.AddSeconds(1))));
                tracker.Update(Snapshot(now.AddSeconds(2), Chat(status: status, at: now.AddSeconds(2))));
                Equal(1, tracker.Update(Snapshot(now.AddSeconds(3), Wait(now.AddSeconds(3)))).Count);
                Equal(2, tracker.Records.Count);
            }
        });

        test("attention a stale running label is not progress and cannot rearm a wait", () =>
        {
            var tracker = new AttentionTracker();
            tracker.Update(Snapshot(now, Wait(now)));
            tracker.Update(Snapshot(now.AddSeconds(1), Chat()));
            Equal(0, tracker.Update(Snapshot(now.AddSeconds(2), Wait(now.AddSeconds(2)))).Count);
            Equal(0, tracker.Records.Count);
        });

        test("attention new turn waiting alerts even when wait status is unchanged", () =>
        {
            var tracker = new AttentionTracker();
            tracker.Update(Snapshot(now, Wait(now)));
            var start = now.AddSeconds(1);
            var next = Wait(start) with { TurnStarted = start };
            Equal(1, tracker.Update(Snapshot(start, next)).Count);
            Equal(0, tracker.Update(Snapshot(start.AddSeconds(1), next)).Count);
        });

        test("attention identity is source and id never a duplicated title", () =>
        {
            var tracker = new AttentionTracker();
            var first = Chat("one");
            var second = Chat("two");
            var otherSource = first with { Source = "VS Code" };
            tracker.Update(Snapshot(now, first, second, otherSource));
            var added = tracker.Update(Snapshot(now.AddSeconds(1),
                first with { Status = ChatStatus.WaitingForInput, LastActivity = now.AddSeconds(1) },
                second with { Status = ChatStatus.WaitingForInput, LastActivity = now.AddSeconds(1) },
                otherSource with { Status = ChatStatus.WaitingForInput, LastActivity = now.AddSeconds(1) }));
            Equal(3, added.Count);
            Equal(3, added.Select(item => item.Key).Distinct().Count());
            Equal(3, added.Select(item => (item.Chat.Source, item.Chat.Id)).Distinct().Count());
        });

        test("attention unknown malformed and source gaps do not replay a wait", () =>
        {
            var tracker = new AttentionTracker();
            tracker.Update(Snapshot(now, Chat()));
            tracker.Update(Snapshot(now.AddSeconds(1), Wait(now.AddSeconds(1))));
            Equal(0, tracker.Update(Snapshot(now.AddSeconds(2),
                Chat(status: ChatStatus.Unknown, at: now.AddSeconds(2)))).Count);
            Equal(0, tracker.Update(Snapshot(now.AddSeconds(3)) with { Error = "Source unavailable" }).Count);
            Equal(0, tracker.Update(Snapshot(now.AddSeconds(4),
                Chat(at: now.AddSeconds(4)) with { DataWarning = "Malformed lifecycle" })).Count);
            Equal(0, tracker.Update(Snapshot(now.AddSeconds(5), Wait(now.AddSeconds(5)))).Count);
            Equal(1, tracker.Records.Count);
            Equal(1, tracker.UnreadCount);
        });

        test("attention initial unknown does not become a noisy recovered baseline", () =>
        {
            var tracker = new AttentionTracker();
            tracker.Update(Snapshot(now, Chat(status: ChatStatus.Unknown)));
            Equal(0, tracker.Update(Snapshot(now.AddSeconds(1), Wait(now.AddSeconds(1)))).Count);
            Equal(0, tracker.Update(Snapshot(now.AddSeconds(2), Wait(now.AddSeconds(2)))).Count);
        });

        test("attention source gaps preserve observed active evidence but never replay terminal events", () =>
        {
            var tracker = new AttentionTracker();
            tracker.Update(Snapshot(now, Chat()));
            tracker.Update(Snapshot(now.AddSeconds(1)) with { Error = "Source unavailable" });
            tracker.Update(Snapshot(now.AddSeconds(2), Chat(status: ChatStatus.Unknown)));
            Equal(1, tracker.Update(Snapshot(now.AddSeconds(3), Finished(at: now.AddSeconds(3)))).Count);
            tracker.Update(Snapshot(now.AddSeconds(4)));
            tracker.Update(Snapshot(now.AddSeconds(5), Chat(status: ChatStatus.Unknown)));
            Equal(0, tracker.Update(Snapshot(now.AddSeconds(6), Finished(at: now.AddSeconds(3)))).Count);
            Equal(0, tracker.Update(Snapshot(now.AddSeconds(7), Finished(at: now.AddSeconds(7)))).Count);
            Equal(1, tracker.UnreadCount);
        });

        test("attention quiet retains unread events and does not rearm waits", () =>
        {
            var tracker = new AttentionTracker();
            tracker.Update(Snapshot(now, Chat()));
            tracker.Update(Snapshot(now.AddSeconds(1), Wait(now.AddSeconds(1))));
            Equal(0, tracker.Update(Snapshot(now.AddSeconds(2),
                Chat(status: ChatStatus.Quiet, at: now.AddSeconds(2)))).Count);
            Equal(0, tracker.Update(Snapshot(now.AddSeconds(3), Wait(now.AddSeconds(3)))).Count);
            Equal(1, tracker.UnreadCount);
            Equal(AttentionKind.Completed, tracker.Update(Snapshot(now.AddSeconds(4),
                Finished(at: now.AddSeconds(4)))).Single().Kind);
        });

        test("attention missing idle resume cancelled process loss never invent success", () =>
        {
            foreach (var (status, activity) in new[]
            {
                (ChatStatus.Idle, "Idle"),
                (ChatStatus.Idle, "Session resumed"),
                (ChatStatus.Stopped, "Turn stopped"),
                (ChatStatus.Stopped, "Session process is no longer running"),
                (ChatStatus.Stopped, "Scout is not running"),
                (ChatStatus.Stopped, "Last saved VS Code request was cancelled"),
                (ChatStatus.Error, "Unrecognized error"),
                (ChatStatus.Unknown, "Turn finished")
            })
            {
                var tracker = new AttentionTracker();
                tracker.Update(Snapshot(now, Chat()));
                Equal(0, tracker.Update(Snapshot(now.AddSeconds(1))).Count);
                Equal(0, tracker.Update(Snapshot(now.AddSeconds(2),
                    Chat(status: status, at: now.AddSeconds(2), activity: activity))).Count);
                Equal(0, tracker.Records.Count);
            }
        });

        test("attention global source warnings do not suppress valid current records", () =>
        {
            var tracker = new AttentionTracker();
            tracker.Update(Snapshot(now, Chat("finished"), Chat("approval"), Chat("missing")));
            Equal(2, tracker.Update(Snapshot(now.AddSeconds(1),
                Finished("finished", now.AddSeconds(1)),
                Chat("approval", ChatStatus.WaitingForApproval, now.AddSeconds(1))) with
            {
                Error = "Other source unavailable", VsCodeWarning = "VS Code unavailable",
                CopilotWarning = "Copilot unavailable", TitleWarning = "Some titles unmapped"
            }).Count);
            Equal(false, tracker.Records.Any(item => item.Chat.Id == "missing"));
        });

        test("attention malformed completion is untrusted until clean explicit evidence arrives", () =>
        {
            var tracker = new AttentionTracker();
            tracker.Update(Snapshot(now, Chat()));
            var end = now.AddSeconds(1);
            Equal(0, tracker.Update(Snapshot(end,
                Finished(at: end) with { DataWarning = "Malformed lifecycle data" })).Count);
            Equal(1, tracker.Update(Snapshot(end.AddSeconds(1), Finished(at: end))).Count);
        });

        test("attention terminal evidence requires ordered nonfuture timestamps", () =>
        {
            var tracker = new AttentionTracker();
            tracker.Update(Snapshot(now, Chat()));
            var invalid = new[]
            {
                Finished(at: now.AddSeconds(-1)),
                Finished() with { LastActivity = null },
                Finished(at: now.AddHours(1)),
                Finished(at: now.AddSeconds(1)) with { TurnStarted = now.AddSeconds(2) },
                Finished() with { Status = ChatStatus.Unknown },
                Finished() with { Status = (ChatStatus)999 }
            };
            for (var n = 0; n < invalid.Length; n++)
                Equal(0, tracker.Update(Snapshot(now.AddSeconds(n + 1), invalid[n])).Count);
            Equal(1, tracker.Update(Snapshot(now.AddSeconds(8), Finished(at: now))).Count);
        });

        test("attention active evidence without timestamps uses the observation as its lower bound", () =>
        {
            var tracker = new AttentionTracker();
            tracker.Update(Snapshot(now, Chat() with { LastActivity = null, TurnStarted = null }));
            Equal(0, tracker.Update(Snapshot(now.AddSeconds(1),
                Finished(at: now.AddSeconds(-1)) with { TurnStarted = null })).Count);
            Equal(1, tracker.Update(Snapshot(now.AddSeconds(2),
                Finished(at: now) with { TurnStarted = null })).Count);
        });

        test("attention out-of-order polls and stale event replays cannot change latches", () =>
        {
            var tracker = new AttentionTracker();
            tracker.Update(Snapshot(now, Chat()));
            tracker.Update(Snapshot(now.AddSeconds(2), Wait(now.AddSeconds(2))));
            Equal(0, tracker.Update(Snapshot(now.AddSeconds(1),
                Chat(at: now.AddSeconds(1)))).Count);
            Equal(0, tracker.Update(Snapshot(now.AddSeconds(2),
                Chat(at: now.AddSeconds(2)))).Count);
            Equal(0, tracker.Update(Snapshot(now.AddSeconds(3),
                Chat(at: now.AddSeconds(1)))).Count);
            Equal(0, tracker.Update(Snapshot(now.AddSeconds(4), Wait(now.AddSeconds(4)))).Count);
            var start = now.AddSeconds(5);
            tracker.Update(Snapshot(start, Chat(at: start) with { TurnStarted = start }));
            Equal(0, tracker.Update(Snapshot(now.AddSeconds(6), Finished(at: now.AddSeconds(6)))).Count);
            Equal(1, tracker.Update(Snapshot(now.AddSeconds(7),
                Finished(at: now.AddSeconds(7)) with { TurnStarted = start })).Count);
        });

        test("attention completed turns are not resurrected by replayed active records", () =>
        {
            var tracker = new AttentionTracker();
            tracker.Update(Snapshot(now, Chat()));
            tracker.Update(Snapshot(now.AddSeconds(1), Finished(at: now.AddSeconds(1))));
            Equal(0, tracker.Update(Snapshot(now.AddSeconds(2),
                Wait(now.AddSeconds(2)))).Count);
            Equal(0, tracker.Update(Snapshot(now.AddSeconds(3),
                Finished(at: now.AddSeconds(3)))).Count);
            Equal(1, tracker.Records.Count);
        });

        test("attention a short explicit completed turn between polls alerts once", () =>
        {
            var tracker = new AttentionTracker();
            tracker.Update(Snapshot(now, Finished()));
            var next = Finished(at: now.AddSeconds(2)) with { TurnStarted = now.AddSeconds(1) };
            Equal(AttentionKind.Completed, tracker.Update(Snapshot(now.AddSeconds(3), next)).Single().Kind);
            Equal(0, tracker.Update(Snapshot(now.AddSeconds(4), next)).Count);
            Equal(0, tracker.Update(Snapshot(now.AddSeconds(5),
                next with { LastActivity = now.AddSeconds(5) })).Count);
        });

        test("attention missed short turns require a completed baseline and start inside polling window", () =>
        {
            foreach (var baseline in new[]
            {
                Chat(status: ChatStatus.Idle, activity: "Session resumed"),
                Chat(status: ChatStatus.Stopped, activity: "Turn stopped"),
                Chat(status: ChatStatus.Error, activity: "Last saved VS Code request failed")
            })
            {
                var tracker = new AttentionTracker();
                tracker.Update(Snapshot(now, baseline));
                Equal(0, tracker.Update(Snapshot(now.AddSeconds(2),
                    Finished(at: now.AddSeconds(2)) with { TurnStarted = now.AddSeconds(1) })).Count);
            }
            var stale = new AttentionTracker();
            stale.Update(Snapshot(now, Finished(at: now.AddMinutes(-1)) with { TurnStarted = now.AddMinutes(-2) }));
            Equal(0, stale.Update(Snapshot(now.AddSeconds(1),
                Finished(at: now.AddSeconds(1)) with { TurnStarted = now.AddSeconds(-1) })).Count);
            Equal(0, stale.Update(Snapshot(now.AddSeconds(2),
                Finished(at: now.AddSeconds(2)) with { TurnStarted = null })).Count);
        });

        test("attention read acknowledgments preserve records and keys", () =>
        {
            var tracker = new AttentionTracker();
            tracker.Update(Snapshot(now, Chat()));
            tracker.Update(Snapshot(now.AddSeconds(1), Wait(now.AddSeconds(1))));
            tracker.Update(Snapshot(now.AddSeconds(2), Wait(now.AddSeconds(2), ChatStatus.WaitingForInput)));
            var key = tracker.Records[1].Key;
            Equal(true, tracker.MarkSeen(key));
            Equal(false, tracker.MarkSeen(key));
            Equal(false, tracker.MarkSeen(-1));
            Equal(1, tracker.UnreadCount);
            Equal(2, tracker.Records.Count);
            tracker.MarkAllSeen();
            Equal(0, tracker.UnreadCount);
            Equal(true, tracker.Records.All(item => item.Seen));
            Equal(key, tracker.Records[1].Key);
        });

        test("attention capture restore preserves metadata unread flags and dedup without replay", () =>
        {
            var tracker = new AttentionTracker();
            tracker.Update(Snapshot(now, Chat()));
            tracker.Update(Snapshot(now.AddSeconds(1), Wait(now.AddSeconds(1))));
            tracker.Update(Snapshot(now.AddSeconds(2), Wait(now.AddSeconds(2), ChatStatus.WaitingForInput)));
            tracker.MarkSeen(tracker.Records[1].Key);
            var saved = JsonSerializer.Deserialize<AttentionState>(JsonSerializer.Serialize(tracker.Capture()))!;
            var restored = AttentionTracker.Restore(saved);
            Equal(1, restored.UnreadCount);
            Equal(2, restored.Records.Count);
            Equal(tracker.Records[0], restored.Records[0]);
            Equal(0, restored.Update(Snapshot(now.AddSeconds(3),
                Wait(now.AddSeconds(3), ChatStatus.WaitingForInput))).Count);
            restored.Update(Snapshot(now.AddSeconds(4), Chat(at: now.AddSeconds(4))));
            var next = restored.Update(Snapshot(now.AddSeconds(5), Wait(now.AddSeconds(5)))).Single();
            Equal(saved.NextKey + 1, next.Key);
        });

        test("attention restored offline outcome is a silent baseline not startup noise", () =>
        {
            var tracker = new AttentionTracker();
            tracker.Update(Snapshot(now, Chat()));
            var restored = AttentionTracker.Restore(tracker.Capture());
            Equal(0, restored.Update(Snapshot(now.AddSeconds(1),
                Finished(at: now.AddSeconds(1)))).Count);
            Equal(0, restored.Update(Snapshot(now.AddSeconds(2),
                Finished(at: now.AddSeconds(1)))).Count);
            var start = now.AddSeconds(3);
            restored.Update(Snapshot(start, Chat(at: start) with { TurnStarted = start }));
            Equal(1, restored.Update(Snapshot(now.AddSeconds(4),
                Finished(at: now.AddSeconds(4)) with { TurnStarted = start })).Count);
        });

        test("attention restored unknown missing and stale records do not consume silent baselines", () =>
        {
            var tracker = new AttentionTracker();
            tracker.Update(Snapshot(now, Chat()));
            tracker.Update(Snapshot(now.AddSeconds(2), Wait(now.AddSeconds(2))));
            var restored = AttentionTracker.Restore(tracker.Capture());
            Equal(0, restored.Update(Snapshot(now.AddSeconds(1), Chat())).Count);
            Equal(0, restored.Update(Snapshot(now.AddSeconds(3),
                Chat(status: ChatStatus.Unknown, at: now.AddSeconds(3)))).Count);
            Equal(0, restored.Update(Snapshot(now.AddSeconds(4)) with { Error = "Offline" }).Count);
            Equal(0, restored.Update(Snapshot(now.AddSeconds(5), Chat(at: now))).Count);
            Equal(true, restored.Capture().Sessions.Single().BaselineRequired);
            Equal(0, restored.Update(Snapshot(now.AddSeconds(6),
                Wait(now.AddSeconds(6), ChatStatus.WaitingForInput))).Count);
            Equal(0, restored.Update(Snapshot(now.AddSeconds(7),
                Wait(now.AddSeconds(7), ChatStatus.WaitingForInput))).Count);
            Equal(1, restored.Records.Count);
            Equal(1, restored.UnreadCount);
        });

        test("attention restored same-timestamp running cannot rearm the saved wait", () =>
        {
            var tracker = new AttentionTracker();
            tracker.Update(Snapshot(now, Wait(now)));
            var restored = AttentionTracker.Restore(tracker.Capture());
            restored.Update(Snapshot(now.AddSeconds(1), Chat()));
            Equal(0, restored.Update(Snapshot(now.AddSeconds(2), Wait(now.AddSeconds(2)))).Count);
        });

        test("attention unread history is bounded and sorted newest first", () =>
        {
            var tracker = new AttentionTracker();
            var count = AttentionTracker.MaximumRecords + 7;
            tracker.Update(Snapshot(now, Enumerable.Range(0, count).Select(n => Chat($"chat-{n:D3}")).ToArray()));
            var added = tracker.Update(Snapshot(now.AddMinutes(5), Enumerable.Range(0, count)
                .Select(n => Finished($"chat-{n:D3}", now.AddSeconds(n + 1))).ToArray()));
            Equal(count, added.Count);
            Equal(AttentionTracker.MaximumRecords, tracker.Records.Count);
            Equal(AttentionTracker.MaximumRecords, tracker.UnreadCount);
            Equal(now.AddSeconds(count), tracker.Records[0].OccurredAt);
            Equal(now.AddSeconds(8), tracker.Records[^1].OccurredAt);
            var restored = AttentionTracker.Restore(tracker.Capture());
            Equal(AttentionTracker.MaximumRecords, restored.UnreadCount);
            restored.MarkAllSeen();
            Equal(0, restored.UnreadCount);
        });

        test("attention session dedup storage is bounded and only absent entries are evicted oldest first", () =>
        {
            var tracker = new AttentionTracker();
            var sessions = Enumerable.Range(0, AttentionTracker.MaximumSessions)
                .Select(n => Chat($"chat-{n:D3}", ChatStatus.WaitingForApproval)).ToArray();
            tracker.Update(Snapshot(now, sessions));
            tracker.Update(Snapshot(now.AddSeconds(1), sessions
                .Append(Chat("overflow", ChatStatus.WaitingForInput, now.AddSeconds(1))).ToArray()));
            Equal(true, tracker.CapacityExceeded);
            Equal(AttentionTracker.MaximumSessions, tracker.Capture().Sessions.Length);
            Equal(false, tracker.Capture().Sessions.Any(item => item.Id == "overflow"));
            Equal(false, AttentionTracker.Restore(tracker.Capture()).CapacityExceeded);
            tracker.Update(Snapshot(now.AddSeconds(2), sessions[0]));
            Equal(false, tracker.CapacityExceeded);
            Equal(0, tracker.Update(Snapshot(now.AddSeconds(3),
                sessions[0], Chat("overflow", ChatStatus.WaitingForInput, now.AddSeconds(3)))).Count);
            var state = tracker.Capture();
            Equal(AttentionTracker.MaximumSessions, state.Sessions.Length);
            Equal(true, state.Sessions.Any(item => item.Id == sessions[0].Id));
            Equal(false, state.Sessions.Any(item => item.Id == sessions[1].Id));
            Equal(true, state.Sessions.Any(item => item.Id == "overflow"));
            AttentionTracker.Restore(state);
            for (var n = 4; n < 30; n++)
                tracker.Update(Snapshot(now.AddSeconds(n),
                    Chat($"new-{n}", ChatStatus.WaitingForApproval, now.AddSeconds(n))));
            Equal(AttentionTracker.MaximumSessions, tracker.Capture().Sessions.Length);
            Equal(0, tracker.Records.Count);
        });

        test("attention capture arrays are independent of live records and state", () =>
        {
            var tracker = new AttentionTracker();
            tracker.Update(Snapshot(now, Chat()));
            tracker.Update(Snapshot(now.AddSeconds(1), Wait(now.AddSeconds(1))));
            var state = tracker.Capture();
            state.Events[0] = state.Events[0] with { Seen = true };
            state.Sessions[0] = state.Sessions[0] with { WaitingFor = null };
            Equal(1, tracker.UnreadCount);
            Equal(0, tracker.Update(Snapshot(now.AddSeconds(2), Wait(now.AddSeconds(2)))).Count);
        });

        test("attention unchanged polls preserve serialized checkpoints without weakening live ordering", () =>
        {
            var tracker = new AttentionTracker();
            tracker.Update(Snapshot(now, Chat()));
            var baseline = JsonSerializer.Serialize(tracker.Capture());
            for (var second = 1; second <= 10; second++)
            {
                tracker.Update(Snapshot(now.AddSeconds(second), Chat()));
                Equal(baseline, JsonSerializer.Serialize(tracker.Capture()));
            }
            Equal(0, tracker.Update(Snapshot(now.AddSeconds(5), Wait(now.AddSeconds(5)))).Count);
            Equal(1, tracker.Update(Snapshot(now.AddSeconds(11), Wait(now.AddSeconds(11)))).Count);
            var unread = JsonSerializer.Serialize(tracker.Capture());
            Equal(false, baseline == unread);
            tracker.Update(Snapshot(now.AddSeconds(12)));
            Equal(unread, JsonSerializer.Serialize(tracker.Capture()));
            tracker.MarkAllSeen();
            var acknowledged = JsonSerializer.Serialize(tracker.Capture());
            Equal(false, unread == acknowledged);
            tracker.Update(Snapshot(now.AddSeconds(13), Wait(now.AddSeconds(11))));
            Equal(acknowledged, JsonSerializer.Serialize(tracker.Capture()));
            tracker.MarkAllSeen();
            Equal(acknowledged, JsonSerializer.Serialize(tracker.Capture()));
            Equal(0, AttentionTracker.Restore(tracker.Capture()).UnreadCount);
        });

        test("attention every intermediate capture round-trips and event ordering is deterministic", () =>
        {
            var first = new AttentionTracker();
            var second = new AttentionTracker();
            var snapshots = new[]
            {
                Snapshot(now, Chat("undated") with { LastActivity = null, TurnStarted = null },
                    Chat("chat"), Finished("finished")),
                Snapshot(now.AddSeconds(1), Wait(now.AddSeconds(1)),
                    Finished("undated", now.AddSeconds(1)) with { TurnStarted = null }),
                Snapshot(now.AddSeconds(2), Wait(now.AddSeconds(2), ChatStatus.WaitingForInput),
                    Chat("undated", at: now.AddSeconds(2)) with { TurnStarted = null }),
                Snapshot(now.AddSeconds(3), Chat(status: ChatStatus.Idle,
                    at: now.AddSeconds(3), activity: "Session resumed")),
                Snapshot(now.AddSeconds(4), Chat(status: ChatStatus.Unknown)),
                Snapshot(now.AddSeconds(5), Chat(at: now.AddSeconds(5))),
                Snapshot(now.AddSeconds(6), Finished(at: now.AddSeconds(6)))
            };
            foreach (var snapshot in snapshots)
            {
                first.Update(snapshot);
                second.Update(snapshot);
                var state = first.Capture();
                Equal(JsonSerializer.Serialize(state), JsonSerializer.Serialize(second.Capture()));
                Equal(first.UnreadCount, AttentionTracker.Restore(
                    JsonSerializer.Deserialize<AttentionState>(JsonSerializer.Serialize(state))!).UnreadCount);
            }
        });

        test("attention invalid saved state fails explicitly with InvalidDataException", () =>
        {
            var tracker = new AttentionTracker();
            tracker.Update(Snapshot(now, Chat()));
            tracker.Update(Snapshot(now.AddSeconds(1), Wait(now.AddSeconds(1))));
            var valid = tracker.Capture();
            var item = valid.Events.Single();
            var session = valid.Sessions.Single();
            var invalid = new AttentionState[]
            {
                null!,
                valid with { Version = 2 },
                valid with { NextKey = -1 },
                valid with { NextKey = long.MaxValue },
                valid with { ObservedAt = null },
                valid with { Events = null! },
                valid with { Sessions = null! },
                valid with { Events = [null!] },
                valid with { Sessions = [null!] },
                valid with { Events = [item, item] },
                valid with { Sessions = [session, session] },
                valid with { Events = [item with { Key = 0 }] },
                valid with { Events = [item with { Key = valid.NextKey + 1 }] },
                valid with { Events = [item with { Kind = (AttentionKind)99 }] },
                valid with { Events = [item with { Kind = AttentionKind.Completed }] },
                valid with { Events = [item with { Chat = null! }] },
                valid with { Events = [item with { Chat = item.Chat with { Id = "" } }] },
                valid with { Events = [item with { OccurredAt = now.AddDays(1) }] },
                valid with { Events = [item with { OccurredAt = now }] },
                valid with { Sessions = [session with { Id = "" }] },
                valid with { Sessions = [session with { WaitingFor = AttentionKind.Failed }] },
                valid with { Sessions = [session with { LastOutcome = AttentionKind.Input }] },
                valid with { Sessions = [session with { LastOutcome = AttentionKind.Completed }] },
                valid with { Sessions = [session with { LatestEvidenceAt = now.AddDays(1) }] },
                valid with { Sessions = [session with { ActiveEvidenceAt = now.AddDays(-1) }] },
                valid with { Sessions = [session with { TerminalAt = now.AddDays(1) }] },
                valid with { Sessions = [session with { TerminalAt = session.ActiveEvidenceAt }] },
                valid with { Events = Enumerable.Repeat(item, AttentionTracker.MaximumRecords + 1).ToArray() },
                valid with { Sessions = Enumerable.Repeat(session, AttentionTracker.MaximumSessions + 1).ToArray() }
            };
            foreach (var state in invalid)
            {
                try
                {
                    AttentionTracker.Restore(state);
                }
                catch (InvalidDataException)
                {
                    continue;
                }
                throw new InvalidOperationException("Malformed attention state was accepted.");
            }
            AttentionTracker.Restore(new AttentionTracker().Capture());
        });
    }

    private static void Equal<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException($"Expected {expected}; got {actual}");
    }
}
