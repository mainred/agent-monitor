namespace AgentSessionMonitor.Core;

public enum ChatStatus
{
    Running,
    UsingTools,
    WaitingForApproval,
    WaitingForInput,
    Quiet,
    Idle,
    Stopped,
    Error,
    Unknown
}

public sealed record ChatSnapshot(
    string Id,
    string Title,
    string Model,
    ChatStatus Status,
    string Activity,
    DateTimeOffset? LastActivity,
    DateTimeOffset? TurnStarted,
    bool OwnerRunning,
    string? DataWarning)
{
    public string? ScoutSessionId { get; init; }
    public string TitleSource { get; init; } = "Runtime label (not mapped to a Scout title)";
    public string Source { get; init; } = "Scout";
    public string? SourceSessionId { get; init; }
    public string? Workspace { get; init; }
    public string? EvidenceNote { get; init; }
    public string? LocalSessionDirectory { get; init; }
    public int PendingBackgroundCommands { get; init; }

    public bool IsActive => Status is ChatStatus.Running or ChatStatus.UsingTools
        or ChatStatus.WaitingForApproval or ChatStatus.WaitingForInput or ChatStatus.Quiet;

    public bool NeedsAttention => Status is ChatStatus.WaitingForApproval
        or ChatStatus.WaitingForInput or ChatStatus.Error or ChatStatus.Quiet;
}

public sealed record MonitorSnapshot(
    IReadOnlyList<ChatSnapshot> Sessions,
    DateTimeOffset ObservedAt,
    string RootPath,
    bool IsScoutRunning,
    string? Error)
{
    public string? TitleWarning { get; init; }
    public string? ActiveScoutSessionId { get; init; }
    public bool IncludesVsCode { get; init; }
    public bool IsVsCodeRunning { get; init; }
    public string? VsCodeWarning { get; init; }
    public bool IncludesCopilot { get; init; }
    public bool HasLiveCopilotOwner { get; init; }
    public string? CopilotWarning { get; init; }
}
