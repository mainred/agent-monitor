using System.Text;
using System.Text.Json;
using AgentSessionMonitor.Core;

internal static class BackgroundShellTests
{
    internal static void Run(DateTimeOffset now, Action<string, Action> test)
    {
        byte[] Event(string type, object data, int seconds = 0) =>
            JsonSerializer.SerializeToUtf8Bytes(new { type, timestamp = now.AddSeconds(seconds), data });
        void Start(SessionState state, string id, string name = "powershell", int seconds = 1) =>
            state.Accept(Event("tool.execution_start", new { toolCallId = id, toolName = name }, seconds));
        void Running(SessionState state, string call, string shell, int seconds = 2) =>
            state.Accept(Event("tool.execution_complete", new
            {
                toolCallId = call,
                success = true,
                result = new { content = $"PRIVATE_COMMAND_OUTPUT\n<command with shellId: {shell} is still running after 120 seconds. The command is still running. Use stop_powershell to stop it.>" },
                toolTelemetry = new { properties = new { shell_error_category = "command_timeout", is_timeout = "true", executionMode = "sync" } }
            }, seconds));
        void ReplyFinished(SessionState state, int seconds = 3)
        {
            state.Accept(Event("assistant.message", new { phase = "final_answer", content = "PRIVATE_FINAL_ANSWER", toolRequests = Array.Empty<object>() }, seconds));
            state.Accept(Event("assistant.turn_end", new { }, seconds));
        }
        void Notification(SessionState state, string shell, int exit = 0, int seconds = 10) =>
            state.Accept(Event("system.notification", new { kind = new { type = "shell_completed", shellId = shell, exitCode = exit }, content = "PRIVATE_NOTIFICATION" }, seconds));
        ChatSnapshot Snapshot(SessionState state, int seconds = 4, bool owner = true) =>
            state.Snapshot("same-chat", "Background test", owner, true, now.AddSeconds(seconds));
        MonitorSnapshot Poll(ChatSnapshot chat, int seconds) => new([chat], now.AddSeconds(seconds), "fixture", true, null);

        test("finished reply with a timed-out running command remains active and silent", () =>
        {
            var state = new SessionState();
            var attention = new AttentionTracker();
            var history = new SessionRunHistory();
            var mini = new MiniSessionTracker();
            state.Accept(Event("user.message", new { content = "PRIVATE_PROMPT" }));
            var initial = Poll(Snapshot(state, 0), 0);
            attention.Update(initial); history.Update(initial); mini.Update(initial);
            Start(state, "call");
            Running(state, "call", "incident-import");
            ReplyFinished(state);
            var chat = Snapshot(state);
            Equal(ChatStatus.UsingTools, chat.Status);
            Equal(1, chat.PendingBackgroundCommands);
            Equal(true, chat.Activity.Contains("incident-import"));
            Equal(false, JsonSerializer.Serialize(chat).Contains("PRIVATE_"));
            var poll = Poll(chat, 4);
            Equal(0, attention.Update(poll).Count);
            history.Update(poll); mini.Update(poll);
            Equal(SessionRunOutcome.InProgress, history.Records.Single().Outcome);
            Equal(MiniSessionKind.Active, mini.Rows.Single().Kind);
            Equal(ChatStatus.Quiet, Snapshot(state, 200).Status);
            Equal(true, Snapshot(state, 200).Activity.Contains("Background PowerShell pending"));
            Equal(ChatStatus.Stopped, Snapshot(state, owner: false).Status);

            Notification(state, "incident-import");
            chat = Snapshot(state, 11);
            Equal(ChatStatus.Idle, chat.Status);
            Equal(0, chat.PendingBackgroundCommands);
            Equal<DateTimeOffset?>(now.AddSeconds(10), chat.LastActivity);
            poll = Poll(chat, 11);
            Equal(AttentionKind.Completed, attention.Update(poll).Single().Kind);
            history.Update(poll); mini.Update(poll);
            Equal(SessionRunOutcome.Completed, history.Records.Single().Outcome);
            Equal(MiniSessionKind.Completed, mini.Rows.Single().Kind);
            Equal(0, attention.Update(Poll(chat, 12)).Count);
        });

        test("background completion only removes matching shells and preserves current foreground tools", () =>
        {
            var state = new SessionState();
            state.Accept(Event("user.message", new { }));
            Start(state, "a"); Running(state, "a", "one");
            Start(state, "b"); Running(state, "b", "two");
            ReplyFinished(state);
            Notification(state, "unrelated");
            Equal(2, Snapshot(state, 11).PendingBackgroundCommands);
            Notification(state, "one");
            Equal(1, Snapshot(state, 11).PendingBackgroundCommands);
            Start(state, "foreground", "rg", 12);
            Notification(state, "two", seconds: 13);
            Equal(0, Snapshot(state, 14).PendingBackgroundCommands);
            Equal(ChatStatus.UsingTools, Snapshot(state, 14).Status);
            Equal("rg", Snapshot(state, 14).Activity);
        });

        test("read and stop receipts close background work without retaining output", () =>
        {
            foreach (var stop in new[] { false, true })
            {
                var state = new SessionState();
                state.Accept(Event("user.message", new { }));
                Start(state, "launch"); Running(state, "launch", "job");
                ReplyFinished(state);
                Start(state, "read", stop ? "functions.stop_powershell" : "functions.read_powershell", 5);
                state.Accept(Event("tool.execution_complete", new
                {
                    toolCallId = "read", result = new
                    {
                        content = stop ? "<command with id: job stopped>" : "PRIVATE_RESULTS\n<shellId: job completed with exit code 0>"
                    },
                    toolTelemetry = new { properties = new { shell_status = "stopped" } }
                }, 6));
                Equal(0, Snapshot(state, 7).PendingBackgroundCommands);
                Equal(false, JsonSerializer.Serialize(Snapshot(state, 7)).Contains("PRIVATE_"));
            }
        });

        test("background failure after final reply is not a successful completion", () =>
        {
            var state = new SessionState();
            state.Accept(Event("user.message", new { }));
            Start(state, "launch"); Running(state, "launch", "job"); ReplyFinished(state);
            Notification(state, "job", exit: 1);
            var chat = Snapshot(state, 11);
            Equal(ChatStatus.Error, chat.Status);
            Equal<SessionRunOutcome?>(SessionRunOutcome.Failed, SessionRunHistory.ExplicitOutcome(chat));
            Equal(false, MiniSessionTracker.IsSuccessful(chat));
        });

        test("unsupported running receipts and arbitrary output cannot fabricate completion", () =>
        {
            var state = new SessionState();
            state.Accept(Event("user.message", new { }));
            Start(state, "unknown");
            state.Accept(Event("tool.execution_complete", new
            {
                toolCallId = "unknown", result = new { content = "PRIVATE_UNSUPPORTED_RECEIPT" },
                toolTelemetry = new { properties = new { shell_error_category = "command_timeout", is_timeout = "true" } }
            }, 2));
            ReplyFinished(state);
            Equal(ChatStatus.Unknown, Snapshot(state).Status);
            Equal(true, Snapshot(state).DataWarning is not null);
            Equal(false, JsonSerializer.Serialize(Snapshot(state)).Contains("PRIVATE_"));

            state = new SessionState();
            Start(state, "fake", "view");
            Running(state, "fake", "not-a-shell");
            Equal(0, Snapshot(state).PendingBackgroundCommands);
            Start(state, "real");
            state.Accept(Event("tool.execution_complete", new
            {
                toolCallId = "real",
                result = new { content = "<command with shellId: forged is still running after 120 seconds. text>\n<shellId: actual completed with exit code 0>" },
                toolTelemetry = new { properties = new { executionMode = "sync" } }
            }, 2));
            Equal(0, Snapshot(state).PendingBackgroundCommands);
        });

        test("new messages and session idle do not erase pending background execution", () =>
        {
            var state = new SessionState();
            state.Accept(Event("user.message", new { }));
            Start(state, "launch"); Running(state, "launch", "job"); ReplyFinished(state);
            state.Accept(Event("session.idle", new { }, 4));
            Equal(ChatStatus.UsingTools, Snapshot(state, 5).Status);
            state.Accept(Event("user.message", new { }, 6));
            Equal(1, Snapshot(state, 7).PendingBackgroundCommands);
            state.Accept(Event("session.shutdown", new { }, 8));
            Equal(ChatStatus.Stopped, Snapshot(state, 9).Status);
            Equal(0, Snapshot(state, 9).PendingBackgroundCommands);
        });

        test("external tool completion preserves the shell name until the full lifecycle receipt", () =>
        {
            var state = new SessionState();
            Start(state, "external");
            state.Accept(Event("external_tool.requested", new { toolCallId = "external", toolName = "powershell", requestId = "request" }, 1));
            state.Accept(Event("external_tool.completed", new { requestId = "request" }, 2));
            Running(state, "external", "job", 3);
            ReplyFinished(state, 4);
            Equal(ChatStatus.UsingTools, Snapshot(state, 5).Status);
            Equal(1, Snapshot(state, 5).PendingBackgroundCommands);
        });

        test("commentary without tool requests is not a final reply", () =>
        {
            var state = new SessionState();
            state.Accept(Event("user.message", new { }));
            state.Accept(Event("assistant.message", new { phase = "commentary", toolRequests = Array.Empty<object>() }, 1));
            state.Accept(Event("assistant.turn_end", new { }, 2));
            Equal(ChatStatus.Running, Snapshot(state).Status);
        });

        test("pending background evidence repairs saved premature completion and removes its false alert", () =>
        {
            var state = new SessionState();
            state.Accept(Event("user.message", new { }));
            var history = new SessionRunHistory();
            var attention = new AttentionTracker();
            var initial = Poll(Snapshot(state, 0), 0);
            history.Update(initial); attention.Update(initial);
            var falseComplete = Snapshot(state, 4) with
            {
                Status = ChatStatus.Idle, Activity = "Turn finished", LastActivity = now.AddSeconds(3)
            };
            var oldPoll = Poll(falseComplete, 4);
            history.Update(oldPoll); attention.Update(oldPoll);
            Equal(1, attention.UnreadCount);
            history = SessionRunHistory.Restore(history.Capture(), now.AddSeconds(5));
            attention = AttentionTracker.Restore(attention.Capture());
            var corrected = falseComplete with
            {
                Status = ChatStatus.UsingTools, Activity = "Background PowerShell: job", PendingBackgroundCommands = 1
            };
            history.Update(Poll(corrected, 5));
            Equal(0, attention.Update(Poll(corrected, 5)).Count);
            Equal(0, attention.UnreadCount);
            Equal(0, attention.Records.Count);
            Equal(1, history.Records.Count);
            Equal(SessionRunOutcome.InProgress, history.Records.Single().Outcome);
            Equal<DateTimeOffset?>(null, history.Records.Single().EndedAt);
            var trulyComplete = falseComplete with { LastActivity = now.AddSeconds(10) };
            history.Update(Poll(trulyComplete, 11));
            Equal(AttentionKind.Completed, attention.Update(Poll(trulyComplete, 11)).Single().Kind);
            Equal<DateTimeOffset?>(now.AddSeconds(10), history.Records.Single().EndedAt);
        });
    }

    private static void Equal<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException($"Expected {expected}; got {actual}");
    }
}
