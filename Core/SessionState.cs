using System.Text.Json;

namespace AgentSessionMonitor.Core;

internal sealed class SessionState
{
    private readonly Dictionary<string, (string Name, DateTimeOffset Started)> tools = [];
    private readonly Dictionary<string, string> externalRequests = [];
    private readonly HashSet<string> permissions = [];
    private readonly HashSet<string> questions = [];
    private readonly HashSet<string> backgroundShells = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> shellCalls = [];
    private bool unidentifiedBackground;
    private bool active;
    private bool? roundHasTools;
    private bool compacting;
    private bool activeBeforeCompaction;
    private bool uncertain;
    private ChatStatus settledStatus = ChatStatus.Idle;
    private string settledActivity = "No turn recorded";
    private int malformedRecords;

    public string Model { get; private set; } = "Unknown";
    public DateTimeOffset? LastActivity { get; private set; }
    public DateTimeOffset? TurnStarted { get; private set; }
    public bool HasConversation { get; private set; }

    public void Accept(ReadOnlyMemory<byte> line)
    {
        try
        {
            using var document = JsonDocument.Parse(line);
            var root = document.RootElement;
            var type = Text(root, "type");
            if (type is null || !root.TryGetProperty("timestamp", out var timestamp)
                || !timestamp.TryGetDateTimeOffset(out var time))
            {
                MarkMalformed();
                return;
            }

            var data = root.TryGetProperty("data", out var value) ? value : default;
            if (data.ValueKind != JsonValueKind.Object)
            {
                MarkMalformed();
                return;
            }
            // Only lifecycle fields are selected. Content, arguments and tool results are never retained.
            switch (type)
            {
                case "session.start":
                    Model = Text(data, "selectedModel") ?? Model;
                    LastActivity = time;
                    break;
                case "session.model_change":
                case "session.metadata_updated":
                    Model = Text(data, "newModel") ?? Text(data, "model") ?? Model;
                    break;
                case "session.resume":
                    Settle(ChatStatus.Idle, "Session resumed");
                    LastActivity = time;
                    break;
                case "user.message":
                    HasConversation = true;
                    if (!active)
                    {
                        ClearPending();
                        TurnStarted = time;
                        uncertain = false;
                    }
                    active = true;
                    roundHasTools = null;
                    LastActivity = time;
                    break;
                case "assistant.turn_start":
                    HasConversation = true;
                    if (!active)
                        TurnStarted = time;
                    active = true;
                    TurnStarted ??= time;
                    roundHasTools = null;
                    LastActivity = time;
                    break;
                case "assistant.message":
                    HasConversation = true;
                    if (!active)
                        TurnStarted = time;
                    active = true;
                    TurnStarted ??= time;
                    roundHasTools = data.ValueKind == JsonValueKind.Object
                        && data.TryGetProperty("toolRequests", out var requests)
                        && requests.ValueKind == JsonValueKind.Array
                        && requests.GetArrayLength() > 0;
                    if (Text(data, "phase") == "commentary" && roundHasTools == false)
                        roundHasTools = null;
                    Model = Text(data, "model") ?? Model;
                    LastActivity = time;
                    break;
                case "assistant.turn_end":
                    // turn_end also ends tool-calling rounds; it is not itself a finished chat turn.
                    if (roundHasTools == false && tools.Count == 0)
                        Settle(ChatStatus.Idle, "Turn finished");
                    LastActivity = time;
                    break;
                case "session.idle":
                    Settle(ChatStatus.Idle, "Turn finished");
                    LastActivity = time;
                    break;
                case "session.task_complete":
                    if (!data.TryGetProperty("success", out var success) ||
                        success.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    {
                        MarkMalformed();
                        break;
                    }
                    HasConversation = true;
                    Settle(success.GetBoolean() ? ChatStatus.Idle : ChatStatus.Error,
                        success.GetBoolean() ? "Task finished" : "Task reported failure; inspect the source app");
                    LastActivity = time;
                    break;
                case "tool.execution_start":
                case "external_tool.requested":
                    var callId = Text(data, "toolCallId");
                    var name = Text(data, "toolName");
                    if (callId is not null && name is not null)
                    {
                        HasConversation = true;
                        if (name.Split('.').Last() is "powershell" or "read_powershell" or "stop_powershell")
                            shellCalls[callId] = name;
                        if (!tools.ContainsKey(callId))
                            tools[callId] = (name, time);
                        if (type == "external_tool.requested" && Text(data, "requestId") is { } request)
                            externalRequests[request] = callId;
                        if (!active)
                            TurnStarted = time;
                        active = true;
                        TurnStarted ??= time;
                    }
                    LastActivity = time;
                    break;
                case "external_tool.completed":
                    if (Text(data, "requestId") is { } completedRequest
                        && externalRequests.Remove(completedRequest, out var completedTool))
                        tools.Remove(completedTool);
                    LastActivity = time;
                    break;
                case "tool.execution_complete":
                    if (Text(data, "toolCallId") is { } completedId)
                    {
                        if (shellCalls.Remove(completedId, out var shellTool))
                            ObserveShellReceipt(ShellExecutionReceipt.Read(shellTool, data), time);
                        tools.Remove(completedId);
                    }
                    LastActivity = time;
                    break;
                case "system.notification":
                    if (data.TryGetProperty("kind", out var notification) &&
                        Text(notification, "type") == "shell_completed" &&
                        Text(notification, "shellId") is { } shell &&
                        notification.TryGetProperty("exitCode", out var code) && code.TryGetInt32(out var exitCode))
                        ObserveShellReceipt(new(ShellReceiptKind.Completed, shell, exitCode), time);
                    break;
                case "permission.requested":
                    HasConversation = true;
                    if (Text(data, "requestId") is { } permission)
                        permissions.Add(permission);
                    if (!active)
                        TurnStarted = time;
                    active = true;
                    LastActivity = time;
                    break;
                case "permission.completed":
                    if (Text(data, "requestId") is { } granted)
                        permissions.Remove(granted);
                    LastActivity = time;
                    break;
                case "user_input.requested":
                    HasConversation = true;
                    if (Text(data, "requestId") is { } question)
                        questions.Add(question);
                    if (!active)
                        TurnStarted = time;
                    active = true;
                    LastActivity = time;
                    break;
                case "user_input.completed":
                    if (Text(data, "requestId") is { } answered)
                        questions.Remove(answered);
                    LastActivity = time;
                    break;
                case "session.compaction_start":
                    activeBeforeCompaction = active;
                    compacting = true;
                    active = true;
                    LastActivity = time;
                    break;
                case "session.compaction_complete":
                    compacting = false;
                    active = activeBeforeCompaction;
                    LastActivity = time;
                    break;
                case "abort":
                    Settle(ChatStatus.Stopped, "Turn stopped");
                    LastActivity = time;
                    break;
                case "session.shutdown":
                    if (active || backgroundShells.Count > 0 || unidentifiedBackground)
                        Settle(ChatStatus.Stopped, backgroundShells.Count > 0 || unidentifiedBackground
                            ? "Session closed before background work completed" : "Session closed before a final response");
                    backgroundShells.Clear();
                    unidentifiedBackground = false;
                    LastActivity = time;
                    break;
                case "session.error":
                    Settle(ChatStatus.Error, "Session reported an error; inspect the source app");
                    LastActivity = time;
                    break;
                case "assistant.message_delta":
                case "assistant.reasoning_delta":
                case "tool.execution_progress":
                    LastActivity = time;
                    break;
            }
        }
        catch (JsonException)
        {
            MarkMalformed();
        }
        catch (InvalidOperationException)
        {
            MarkMalformed();
        }
    }

    public ChatSnapshot Snapshot(string id, string title, bool ownerRunning, bool scoutRunning,
        DateTimeOffset now, string? readWarning = null, string applicationName = "Scout")
    {
        var warning = malformedRecords > 0
            ? $"{malformedRecords} malformed journal record(s); some activity may be missing."
            : null;
        if (readWarning is not null)
            warning = warning is null ? readWarning : warning + " " + readWarning;
        if (unidentifiedBackground)
            warning = (warning is null ? "" : warning + " ") +
                "A shell call is running in the background, but its lifecycle receipt is unsupported. Completion is not confirmed.";

        ChatStatus status;
        string activity;
        if (readWarning is not null || uncertain || unidentifiedBackground)
        {
            status = ChatStatus.Unknown;
            activity = "Status unavailable; see data warning";
        }
        else if (!active && (backgroundShells.Count == 0 || settledStatus is ChatStatus.Error or ChatStatus.Stopped))
        {
            status = settledStatus;
            activity = settledActivity;
        }
        else if (!scoutRunning || !ownerRunning)
        {
            status = ChatStatus.Stopped;
            activity = !scoutRunning ? $"{applicationName} is not running" : "Session process is no longer running";
        }
        else if (permissions.Count > 0 || tools.Values.Any(t => IsConsentTool(t.Name)))
        {
            status = ChatStatus.WaitingForApproval;
            activity = $"Approval requested in {applicationName}";
        }
        else if (questions.Count > 0 || tools.Values.Any(t => IsQuestionTool(t.Name)))
        {
            status = ChatStatus.WaitingForInput;
            activity = $"Waiting for your answer in {applicationName}";
        }
        else if (LastActivity is { } last && now - last > TimeSpan.FromMinutes(3))
        {
            status = ChatStatus.Quiet;
            activity = backgroundShells.Count > 0
                ? $"Background PowerShell pending: {BackgroundSummary()}; no completion observed"
                : "No lifecycle events for 3+ min; may still be working";
        }
        else if (compacting)
        {
            status = ChatStatus.Running;
            activity = "Compacting context";
        }
        else if (tools.Count > 0 || backgroundShells.Count > 0)
        {
            status = ChatStatus.UsingTools;
            var names = tools.Values.OrderBy(t => t.Started).Select(t => t.Name).ToList();
            activity = names.Count == 0 ? $"Background PowerShell: {BackgroundSummary()}"
                : names[0] + (names.Count > 1 ? $" (+{names.Count - 1} more)" : "") +
                    (backgroundShells.Count > 0 ? $" · {backgroundShells.Count} background command(s)" : "");
        }
        else
        {
            status = ChatStatus.Running;
            activity = "Thinking / generating";
        }

        return new(id, title, Model, status, activity, LastActivity, TurnStarted, ownerRunning, warning)
        {
            PendingBackgroundCommands = backgroundShells.Count + (unidentifiedBackground ? 1 : 0),
            EvidenceNote = backgroundShells.Count > 0
                ? "The reply ended or continued while PowerShell work remained pending. Only a matching shell completion/stop receipt clears it; process presence is not a command heartbeat."
                : null
        };
    }

    private string BackgroundSummary() => string.Join(", ", backgroundShells.Order(StringComparer.Ordinal).Take(3))
        + (backgroundShells.Count > 3 ? $" (+{backgroundShells.Count - 3} more)" : "");

    private void ObserveShellReceipt(ShellExecutionReceipt? receipt, DateTimeOffset time)
    {
        if (receipt is null)
            return;
        if (receipt.Kind == ShellReceiptKind.UnrecognizedRunning)
        {
            unidentifiedBackground = true;
            LastActivity = time;
        }
        else if (receipt.Kind == ShellReceiptKind.Running && receipt.Id is { } running)
        {
            backgroundShells.Add(running);
            LastActivity = time;
        }
        else if (receipt.Id is { } ended && backgroundShells.Remove(ended))
        {
            LastActivity = time;
            if (!active && settledStatus == ChatStatus.Idle)
            {
                if (receipt.Kind == ShellReceiptKind.Stopped)
                {
                    settledStatus = ChatStatus.Stopped;
                    settledActivity = "Background command stopped";
                }
                else if (receipt.ExitCode != 0)
                {
                    settledStatus = ChatStatus.Error;
                    settledActivity = "Background command failed; inspect the source app";
                }
            }
        }
    }

    private void MarkMalformed()
    {
        malformedRecords++;
        uncertain = true;
    }

    private void Settle(ChatStatus status, string activity)
    {
        active = false;
        uncertain = false;
        settledStatus = status;
        settledActivity = activity;
        ClearPending();
    }

    private void ClearPending()
    {
        tools.Clear();
        permissions.Clear();
        questions.Clear();
        externalRequests.Clear();
        shellCalls.Clear();
        compacting = false;
        roundHasTools = null;
    }

    private static bool IsQuestionTool(string name) =>
        name is "ask_user" or "m_ask_user"
        || name.EndsWith(".m_ask_user", StringComparison.Ordinal)
        || name.EndsWith("__m_ask_user", StringComparison.Ordinal);

    private static bool IsConsentTool(string name) =>
        name.EndsWith("m_request_permission_escalation", StringComparison.Ordinal)
        || name.EndsWith("m_accept_workiq_eula", StringComparison.Ordinal);

    private static string? Text(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var field)
        && field.ValueKind == JsonValueKind.String ? field.GetString() : null;
}
