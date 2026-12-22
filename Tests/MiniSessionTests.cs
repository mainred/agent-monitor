using AgentSessionMonitor.Core;

public static class MiniSessionTests
{
    public static void Run(string scratch, DateTimeOffset now, Action<string, Action> test)
    {
        // Pure snapshots: no fixture files, source processes or wall-clock dependencies.
        _ = scratch;
        ChatSnapshot Chat(string id, ChatStatus status = ChatStatus.Running,
            string activity = "Thinking / generating", DateTimeOffset? at = null) =>
            new(id, "Same title", "test-model", status, activity, at ?? now,
                now.AddMinutes(-1), true, null);
        ChatSnapshot Finished(string id, DateTimeOffset? at = null) =>
            Chat(id, ChatStatus.Idle, "Turn finished", at);
        MonitorSnapshot Snapshot(DateTimeOffset at, params ChatSnapshot[] chats) =>
            new(chats, at, "read-only-fixture", true, null);
        MiniSessionRow Single(MiniSessionTracker tracker) => tracker.Rows.Single();
        int Completed(MiniSessionTracker tracker) =>
            tracker.Rows.Count(row => row.Kind == MiniSessionKind.Completed);

        test("mini includes every active status without importing idle history", () =>
        {
            var tracker = new MiniSessionTracker();
            var statuses = new[]
            {
                ChatStatus.Running, ChatStatus.UsingTools, ChatStatus.WaitingForApproval,
                ChatStatus.WaitingForInput, ChatStatus.Quiet
            };
            tracker.Update(Snapshot(now, statuses.Select(status => Chat(status.ToString(), status))
                .Append(Chat("idle", ChatStatus.Idle, "No conversation yet"))
                .Append(Chat("resume", ChatStatus.Idle, "Session resumed"))
                .Append(Chat("unknown", ChatStatus.Unknown, "Status unavailable")).ToArray()));
            Equal(5, tracker.Rows.Count);
            Equal(true, tracker.Rows.All(row => row.Kind == MiniSessionKind.Active));
            Equal(0, Completed(tracker));
        });

        test("mini hides fresh unknown rows but retains missing rows last and recovers", () =>
        {
            var tracker = new MiniSessionTracker();
            tracker.Update(Snapshot(now, Chat("running"), Chat("quiet", ChatStatus.Quiet),
                Chat("unknown", ChatStatus.Unknown) with { DataWarning = "No local lifecycle record" }));
            Equal(3, tracker.Rows.Count);
            Equal("quiet,running", string.Join(",", tracker.VisibleRows.Select(row => row.Chat.Id).Order()));
            tracker.Update(Snapshot(now.AddSeconds(1), Chat("quiet", ChatStatus.Quiet),
                Chat("unknown", ChatStatus.Unknown) with { DataWarning = "No local lifecycle record" }));
            Equal(true, tracker.Rows.Single(row => row.Chat.Id == "running").IsStale);
            Equal("quiet,running", string.Join(",", tracker.VisibleRows.Select(row => row.Chat.Id)));
            tracker.Update(Snapshot(now.AddSeconds(2), Chat("quiet", ChatStatus.Quiet),
                Finished("running", now.AddSeconds(2)), Chat("unknown", ChatStatus.Running)));
            Equal(3, tracker.VisibleRows.Count);
            Equal(MiniSessionKind.Completed, tracker.VisibleRows.Single(row => row.Chat.Id == "running").Kind);
            Equal(ChatStatus.Running, tracker.VisibleRows.Single(row => row.Chat.Id == "unknown").Chat.Status);
        });

        test("mini stale completion can recover without reseeding a dismissed turn", () =>
        {
            var tracker = new MiniSessionTracker();
            var completed = Finished("done");
            tracker.Update(Snapshot(now, completed));
            tracker.Update(Snapshot(now.AddSeconds(1)) with { Error = "Source temporarily unavailable" });
            Equal(1, tracker.Rows.Count);
            Equal(1, tracker.VisibleRows.Count);
            Equal(true, tracker.VisibleRows.Single().IsStale);
            tracker.Update(Snapshot(now.AddSeconds(2), completed));
            Equal(1, tracker.VisibleRows.Count);
            Equal<DateTimeOffset?>(now, tracker.VisibleRows.Single().CompletedAt);
            tracker.Dismiss("done");
            tracker.Update(Snapshot(now.AddSeconds(3), completed with { Status = ChatStatus.Unknown, DataWarning = "Read failed" }));
            Equal(0, tracker.VisibleRows.Count);
            tracker.Update(Snapshot(now.AddSeconds(4), completed));
            Equal(0, tracker.VisibleRows.Count);
        });

        test("mini seeds only explicit successful Idle evidence across all sources", () =>
        {
            var tracker = new MiniSessionTracker();
            tracker.Update(Snapshot(now,
                Finished("turn"),
                Chat("task", ChatStatus.Idle, "Task finished") with { Source = "GitHub Copilot" },
                Chat("vscode", ChatStatus.Idle, "Last saved VS Code request completed") with { Source = "VS Code" },
                Chat("generic", ChatStatus.Idle, "Completed"),
                Chat("failure", ChatStatus.Error, "Task finished"),
                Chat("cancel", ChatStatus.Stopped, "Turn finished"),
                Chat("unknown", ChatStatus.Unknown, "Task finished")));
            Equal(3, Completed(tracker));
            Equal(true, tracker.Rows.Where(row => row.Kind == MiniSessionKind.Completed)
                .All(row => MiniSessionTracker.IsSuccessful(row.Chat)));
        });

        test("mini seeding includes fifteen minutes but excludes older future and undated records", () =>
        {
            var tracker = new MiniSessionTracker();
            var boundary = now - MiniSessionTracker.SeedAge;
            tracker.Update(Snapshot(now,
                Finished("boundary", boundary) with { TurnStarted = boundary.AddMinutes(-1) },
                Finished("old", boundary.AddTicks(-1)) with { TurnStarted = boundary.AddMinutes(-1) },
                Finished("fresh", now.AddSeconds(-1)),
                Finished("future", now.AddTicks(1)),
                Finished("undated") with { LastActivity = null },
                Finished("invalid-turn") with { TurnStarted = now.AddTicks(1) }));
            Equal(2, Completed(tracker));
            Equal("boundary,fresh", string.Join(",", tracker.Rows.Select(row => row.Chat.Id).Order()));
        });

        test("mini completed retention includes one hour and expires immediately after", () =>
        {
            var tracker = new MiniSessionTracker();
            var chat = Finished("retention");
            tracker.Update(Snapshot(now, chat));
            tracker.Update(Snapshot(now + MiniSessionTracker.Retention, chat));
            Equal(1, Completed(tracker));
            Equal<DateTimeOffset?>(now, Single(tracker).CompletedAt);
            tracker.Update(Snapshot((now + MiniSessionTracker.Retention).AddTicks(1), chat));
            Equal(0, Completed(tracker));
            tracker.Update(Snapshot(now.AddHours(2), chat));
            Equal(0, Completed(tracker));
        });

        test("mini retention uses completion event time not the time it was first seeded", () =>
        {
            var tracker = new MiniSessionTracker();
            var eventTime = now.AddMinutes(-10);
            var chat = Finished("event-clock", eventTime) with { TurnStarted = eventTime.AddMinutes(-1) };
            tracker.Update(Snapshot(now, chat));
            tracker.Update(Snapshot(eventTime.AddHours(1).AddTicks(1), chat));
            Equal(0, Completed(tracker));
        });

        test("mini transitions every observed active status to explicit successful completion", () =>
        {
            foreach (var status in new[]
            {
                ChatStatus.Running, ChatStatus.UsingTools, ChatStatus.WaitingForApproval,
                ChatStatus.WaitingForInput, ChatStatus.Quiet
            })
            {
                var tracker = new MiniSessionTracker();
                tracker.Update(Snapshot(now, Chat("turn", status)));
                tracker.Update(Snapshot(now.AddSeconds(2), Finished("turn", now.AddSeconds(1))));
                Equal(MiniSessionKind.Completed, Single(tracker).Kind);
                Equal<DateTimeOffset?>(now.AddSeconds(1), Single(tracker).CompletedAt);
            }
        });

        test("mini observed completion is not limited by the startup seed age", () =>
        {
            var tracker = new MiniSessionTracker();
            tracker.Update(Snapshot(now, Chat("slow-poll")));
            tracker.Update(Snapshot(now.AddMinutes(30), Finished("slow-poll", now.AddMinutes(1))));
            Equal(1, Completed(tracker));
        });

        test("mini repeated polls do not duplicate or refresh completion timestamps", () =>
        {
            var tracker = new MiniSessionTracker();
            var chat = Finished("repeat");
            for (var second = 0; second < 30; second++)
                tracker.Update(Snapshot(now.AddSeconds(second), chat));
            Equal(1, tracker.Rows.Count);
            Equal<DateTimeOffset?>(now, Single(tracker).CompletedAt);
        });

        test("mini a short successful turn between polls replaces the previous completion", () =>
        {
            var tracker = new MiniSessionTracker();
            tracker.Update(Snapshot(now, Finished("quick")));
            tracker.Dismiss("quick");
            tracker.Update(Snapshot(now.AddSeconds(2),
                Finished("quick", now.AddSeconds(2)) with { TurnStarted = now.AddSeconds(1) }));
            Equal(1, Completed(tracker));
            Equal<DateTimeOffset?>(now.AddSeconds(2), Single(tracker).CompletedAt);
        });

        test("mini same titles remain separate IDs and renamed metadata stays current", () =>
        {
            var tracker = new MiniSessionTracker();
            tracker.Update(Snapshot(now, Finished("one"), Finished("two")));
            Equal(2, Completed(tracker));
            tracker.Update(Snapshot(now.AddSeconds(1),
                Finished("one") with { Title = "Renamed", Source = "VS Code", Workspace = "new-workspace" },
                Finished("two")));
            Equal(2, Completed(tracker));
            var renamed = tracker.Rows.Single(row => row.Chat.Id == "one");
            Equal("Renamed", renamed.Chat.Title);
            Equal("VS Code", renamed.Chat.Source);
            Equal("new-workspace", renamed.Chat.Workspace);
            Equal<DateTimeOffset?>(now, renamed.CompletedAt);
        });

        test("mini active to resume or ordinary idle is never a completion", () =>
        {
            foreach (var activity in new[] { "Session resumed", "No conversation yet", "Idle", "" })
            {
                var tracker = new MiniSessionTracker();
                tracker.Update(Snapshot(now, Chat("resume")));
                tracker.Update(Snapshot(now.AddSeconds(1), Chat("resume", ChatStatus.Idle, activity, now.AddSeconds(1))));
                Equal(0, Completed(tracker));
                Equal(0, tracker.Rows.Count);
            }
        });

        test("mini resume prevents older successful evidence from being reseeded", () =>
        {
            var tracker = new MiniSessionTracker();
            tracker.Update(Snapshot(now, Chat("resume-replay")));
            tracker.Update(Snapshot(now.AddSeconds(1),
                Chat("resume-replay", ChatStatus.Idle, "Session resumed", now.AddSeconds(1))));
            tracker.Update(Snapshot(now.AddSeconds(2), Finished("resume-replay")));
            Equal(0, Completed(tracker));
            tracker.Update(Snapshot(now.AddSeconds(3), Finished("resume-replay", now.AddMilliseconds(500))));
            Equal(0, Completed(tracker));
        });

        test("mini disappearing sessions retain last-known metadata without inventing completion", () =>
        {
            var tracker = new MiniSessionTracker();
            tracker.Update(Snapshot(now, Chat("missing")));
            tracker.Update(Snapshot(now.AddMinutes(1)));
            Equal(0, Completed(tracker));
            Equal(ChatStatus.Running, Single(tracker).Chat.Status);
            Equal(true, Single(tracker).IsStale);
            Equal(now, Single(tracker).LastSeenAt);
            tracker.Update(Snapshot(now.AddHours(1)));
            Equal(1, tracker.Rows.Count);
            tracker.Update(Snapshot(now.AddMinutes(61).AddTicks(-1)));
            Equal(1, tracker.Rows.Count);
            Equal<DateTimeOffset?>(now.AddMinutes(1), Single(tracker).StaleSince);
            tracker.Update(Snapshot(now.AddMinutes(61)));
            Equal(0, tracker.Rows.Count);
        });

        test("mini stale rows follow all fresh kinds including completed and attention", () =>
        {
            var tracker = new MiniSessionTracker();
            tracker.Update(Snapshot(now, Chat("stale-active"),
                Chat("stale-unknown", ChatStatus.Unknown) with { DataWarning = "Unknown evidence" }));
            tracker.Update(Snapshot(now.AddMinutes(1), Chat("active"),
                Chat("error", ChatStatus.Error), Finished("completed")));
            Equal("active,error,completed,stale-active,stale-unknown",
                string.Join(",", tracker.VisibleRows.Select(row => row.Chat.Id)));
            Equal(ChatStatus.Unknown, tracker.VisibleRows[^1].Chat.Status);
            Equal(true, tracker.VisibleRows[^1].IsStale);
        });

        test("mini repeated source failures expire at one hour since first failure", () =>
        {
            var tracker = new MiniSessionTracker();
            tracker.Update(Snapshot(now, Chat("source-failure"), Finished("finished")));
            var firstFailure = now.AddMinutes(5);
            tracker.MarkSourceUnavailable(firstFailure);
            tracker.MarkSourceUnavailable(firstFailure.AddMinutes(30));
            tracker.MarkSourceUnavailable(firstFailure.AddHours(1).AddTicks(-1));
            Equal(2, tracker.VisibleRows.Count);
            Equal(true, tracker.VisibleRows.All(row => row.StaleSince == firstFailure));
            tracker.MarkSourceUnavailable(firstFailure.AddHours(1));
            Equal(0, tracker.VisibleRows.Count);
        });

        test("mini recovery resets the missing observation clock without false completion", () =>
        {
            var tracker = new MiniSessionTracker();
            tracker.Update(Snapshot(now, Chat("recover")));
            tracker.MarkSourceUnavailable(now.AddMinutes(1));
            tracker.Update(Snapshot(now.AddMinutes(50), Chat("recover", ChatStatus.Quiet)));
            Equal(false, Single(tracker).IsStale);
            Equal<DateTimeOffset?>(null, Single(tracker).StaleSince);
            Equal(0, Completed(tracker));
            tracker.MarkSourceUnavailable(now.AddMinutes(51));
            tracker.MarkSourceUnavailable(now.AddMinutes(110));
            Equal(1, tracker.VisibleRows.Count);
            tracker.MarkSourceUnavailable(now.AddMinutes(111));
            Equal(0, tracker.VisibleRows.Count);
        });

        test("mini missing source warnings never imply completion and recovery clears stale", () =>
        {
            var tracker = new MiniSessionTracker();
            tracker.Update(Snapshot(now, Chat("scout"), Chat("code") with { Source = "VS Code" },
                Chat("copilot") with { Source = "GitHub Copilot" }));
            tracker.Update(Snapshot(now.AddSeconds(1)) with
            {
                Error = "Scout unavailable", TitleWarning = "Titles unavailable",
                IncludesVsCode = true, VsCodeWarning = "VS Code read failed",
                IncludesCopilot = true, CopilotWarning = "Copilot source unavailable"
            });
            Equal(3, tracker.Rows.Count);
            Equal(0, Completed(tracker));
            Equal(true, tracker.Rows.All(row => row.IsStale));
            tracker.Update(Snapshot(now.AddSeconds(2),
                Chat("scout", ChatStatus.UsingTools, "Tool work", now.AddSeconds(2))));
            Equal(false, tracker.Rows.Single(row => row.Chat.Id == "scout").IsStale);
            Equal(2, tracker.Rows.Count(row => row.IsStale));
        });

        test("mini valid per-session completion survives unrelated source warnings", () =>
        {
            var tracker = new MiniSessionTracker();
            tracker.Update(Snapshot(now, Chat("good")));
            tracker.Update(Snapshot(now.AddSeconds(1), Finished("good", now.AddSeconds(1))) with
            {
                VsCodeWarning = "A different workspace could not be read",
                TitleWarning = "Some title mappings were unavailable"
            });
            Equal(1, Completed(tracker));
            Equal(false, Single(tracker).IsStale);
        });

        test("mini known completion recovers from Unknown without advancing its completion time", () =>
        {
            var tracker = new MiniSessionTracker();
            var complete = Finished("source-recovery");
            tracker.Update(Snapshot(now, complete));
            tracker.Update(Snapshot(now.AddSeconds(1),
                complete with { Status = ChatStatus.Unknown, DataWarning = "Source read unavailable" }));
            Equal(0, Completed(tracker));
            Equal(MiniSessionKind.Attention, Single(tracker).Kind);
            tracker.Update(Snapshot(now.AddSeconds(2), complete with { Title = "Renamed during recovery" }));
            Equal(1, Completed(tracker));
            Equal<DateTimeOffset?>(now, Single(tracker).CompletedAt);
            Equal("Renamed during recovery", Single(tracker).Chat.Title);
            tracker.Update(Snapshot(now.AddHours(1).AddTicks(1), complete));
            Equal(0, Completed(tracker));
        });

        test("mini source recovery does not restore dismissed or evicted completions", () =>
        {
            foreach (var dismiss in new[] { true, false })
            {
                var tracker = new MiniSessionTracker();
                var complete = Finished("suppressed");
                tracker.Update(Snapshot(now, complete));
                if (dismiss)
                    tracker.Dismiss(complete.Id);
                else
                    tracker.Update(Snapshot(now.AddSeconds(1),
                        Enumerable.Range(0, MiniSessionTracker.MaximumCompleted)
                            .Select(index => Finished($"newer-{index}", now.AddSeconds(1)))
                            .Append(complete).ToArray()));
                tracker.Update(Snapshot(now.AddSeconds(2),
                    complete with { Status = ChatStatus.Unknown, DataWarning = "Source read unavailable" }));
                tracker.Update(Snapshot(now.AddSeconds(3), complete));
                Equal(false, tracker.Rows.Any(row =>
                    row.Chat.Id == complete.Id && row.Kind == MiniSessionKind.Completed));
            }
        });

        test("mini obsolete completion cannot recover after cancellation resume or a newer unknown turn", () =>
        {
            foreach (var status in new[] { ChatStatus.Stopped, ChatStatus.Error, ChatStatus.Idle, ChatStatus.Unknown })
            {
                var tracker = new MiniSessionTracker();
                var complete = Finished("obsolete");
                tracker.Update(Snapshot(now, complete));
                tracker.Update(Snapshot(now.AddSeconds(1), complete with
                {
                    Status = status,
                    Activity = status == ChatStatus.Idle ? "Session resumed" : "Current status unavailable",
                    LastActivity = now.AddSeconds(1),
                    TurnStarted = status == ChatStatus.Unknown ? now.AddSeconds(1) : complete.TurnStarted
                }));
                tracker.Update(Snapshot(now.AddSeconds(2), complete));
                Equal(0, Completed(tracker));
            }
        });

        test("mini new active turn clears the old completion and can finish again", () =>
        {
            var tracker = new MiniSessionTracker();
            tracker.Update(Snapshot(now, Finished("again")));
            var start = now.AddMinutes(1);
            tracker.Update(Snapshot(start, Chat("again", at: start) with { TurnStarted = start }));
            Equal(0, Completed(tracker));
            Equal(MiniSessionKind.Active, Single(tracker).Kind);
            tracker.Update(Snapshot(start.AddSeconds(1),
                Finished("again", start.AddSeconds(1)) with { TurnStarted = start }));
            Equal(1, Completed(tracker));
            Equal<DateTimeOffset?>(start.AddSeconds(1), Single(tracker).CompletedAt);
        });

        test("mini replay of an older completed turn cannot complete a new active turn", () =>
        {
            var tracker = new MiniSessionTracker();
            var old = Finished("replay");
            tracker.Update(Snapshot(now, old));
            var start = now.AddMinutes(1);
            tracker.Update(Snapshot(start, Chat("replay", at: start) with { TurnStarted = start }));
            tracker.Update(Snapshot(start.AddSeconds(1), old));
            Equal(0, Completed(tracker));
            tracker.Update(Snapshot(start.AddSeconds(2),
                Finished("replay", start.AddSeconds(2)) with { TurnStarted = start }));
            Equal(1, Completed(tracker));
        });

        test("mini dismiss does not reseed on polls disappearance rename or recovery", () =>
        {
            var tracker = new MiniSessionTracker();
            var chat = Finished("dismiss");
            tracker.Update(Snapshot(now, chat));
            Equal(true, tracker.Dismiss("dismiss"));
            Equal(false, tracker.Dismiss("dismiss"));
            Equal(false, tracker.Dismiss("missing"));
            tracker.Update(Snapshot(now.AddSeconds(1), chat with { Title = "Renamed" }));
            Equal(0, Completed(tracker));
            tracker.Update(Snapshot(now.AddSeconds(2)) with { Error = "Source unavailable" });
            tracker.Update(Snapshot(now.AddSeconds(3), chat));
            Equal(0, Completed(tracker));
            tracker.Update(Snapshot(now.AddMinutes(16), chat));
            Equal(0, Completed(tracker));
        });

        test("mini dismissed completion permits a later observed turn to complete", () =>
        {
            var tracker = new MiniSessionTracker();
            tracker.Update(Snapshot(now, Finished("dismiss-new")));
            tracker.Dismiss("dismiss-new");
            var start = now.AddSeconds(1);
            tracker.Update(Snapshot(start, Chat("dismiss-new", at: start) with { TurnStarted = start }));
            Equal(false, tracker.Dismiss("dismiss-new"));
            tracker.Update(Snapshot(start.AddSeconds(1),
                Finished("dismiss-new", start.AddSeconds(1)) with { TurnStarted = start }));
            Equal(1, Completed(tracker));
        });

        test("mini failure cancellation and Unknown after active are attention not completion", () =>
        {
            foreach (var status in new[] { ChatStatus.Error, ChatStatus.Stopped, ChatStatus.Unknown })
            {
                var tracker = new MiniSessionTracker();
                tracker.Update(Snapshot(now, Chat("failed")));
                tracker.Update(Snapshot(now.AddSeconds(1),
                    Chat("failed", status, "Task reported failure; inspect the source app", now.AddSeconds(1))));
                Equal(0, Completed(tracker));
                Equal(MiniSessionKind.Attention, Single(tracker).Kind);
                Equal(status, Single(tracker).Chat.Status);
            }
        });

        test("mini Unknown with data warning does not trust success-looking activity", () =>
        {
            var tracker = new MiniSessionTracker();
            tracker.Update(Snapshot(now, Chat("partial")));
            tracker.Update(Snapshot(now.AddSeconds(1),
                Chat("partial", ChatStatus.Unknown, "Turn finished", now.AddSeconds(1))
                    with { DataWarning = "Partial source record" }));
            Equal(0, Completed(tracker));
            Equal("Partial source record", Single(tracker).Chat.DataWarning);
            tracker.Update(Snapshot(now.AddSeconds(2), Finished("partial", now.AddSeconds(2))));
            Equal(1, Completed(tracker));
        });

        test("mini attention warnings on idle rows remain warnings not completed history", () =>
        {
            var tracker = new MiniSessionTracker();
            tracker.Update(Snapshot(now,
                Chat("warning", ChatStatus.Idle, "Session resumed") with { DataWarning = "Metadata unavailable" }));
            Equal(MiniSessionKind.Attention, Single(tracker).Kind);
            Equal(0, Completed(tracker));
        });

        test("mini keeps only latest twenty completions and does not reseed evicted rows", () =>
        {
            var tracker = new MiniSessionTracker();
            var chats = Enumerable.Range(0, 25)
                .Select(index => Finished($"chat-{index:D2}", now.AddSeconds(-index))).ToArray();
            tracker.Update(Snapshot(now, chats));
            Equal(MiniSessionTracker.MaximumCompleted, Completed(tracker));
            Equal("chat-00", tracker.Rows[0].Chat.Id);
            Equal("chat-19", tracker.Rows[^1].Chat.Id);
            tracker.Dismiss("chat-00");
            tracker.Update(Snapshot(now.AddSeconds(1), chats));
            Equal(19, Completed(tracker));
            Equal(false, tracker.Rows.Any(row => string.CompareOrdinal(row.Chat.Id, "chat-20") >= 0));
        });

        test("mini stale completion lasts one hour from missing observation not event time", () =>
        {
            var tracker = new MiniSessionTracker();
            tracker.Update(Snapshot(now, Finished("complete-missing")));
            tracker.Update(Snapshot(now.AddMinutes(1)));
            Equal(1, Completed(tracker));
            Equal(true, Single(tracker).IsStale);
            tracker.Update(Snapshot(now.AddHours(1).AddTicks(1)));
            Equal(1, tracker.VisibleRows.Count);
            Equal<DateTimeOffset?>(now, Single(tracker).CompletedAt);
            tracker.Update(Snapshot(now.AddMinutes(61)));
            Equal(0, tracker.Rows.Count);
        });

        test("mini duplicate IDs and out-of-order snapshots cannot duplicate or revive old turns", () =>
        {
            var tracker = new MiniSessionTracker();
            var chat = Finished("ordered");
            tracker.Update(Snapshot(now, chat, chat));
            Equal(1, Completed(tracker));
            tracker.Update(Snapshot(now.AddSeconds(2),
                Chat("ordered", at: now.AddSeconds(2)) with { TurnStarted = now.AddSeconds(2) }));
            tracker.Update(Snapshot(now.AddSeconds(1), chat));
            Equal(0, Completed(tracker));
            Equal(MiniSessionKind.Active, Single(tracker).Kind);
        });
    }

    private static void Equal<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException($"Expected {expected}; got {actual}");
    }
}
