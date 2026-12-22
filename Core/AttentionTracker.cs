namespace AgentSessionMonitor.Core;

public enum AttentionKind
{
    Completed,
    Approval,
    Input,
    Failed
}

public sealed record AttentionEvent(
    long Key, ChatSnapshot Chat, AttentionKind Kind, DateTimeOffset OccurredAt, bool Seen);

public sealed record AttentionSessionState(
    string Id,
    string Source,
    DateTimeOffset LastSeenAt,
    DateTimeOffset? TurnStarted,
    DateTimeOffset? LatestEvidenceAt,
    DateTimeOffset? ActiveEvidenceAt,
    DateTimeOffset? TerminalAt,
    AttentionKind? LastOutcome,
    AttentionKind? WaitingFor,
    bool BaselineRequired);

public sealed record AttentionState(
    int Version, long NextKey, DateTimeOffset? ObservedAt,
    AttentionEvent[] Events, AttentionSessionState[] Sessions);

/// <summary>
/// Bounded, metadata-only notifications inferred from trustworthy observed transitions.
/// Startup and each restored session's first trustworthy poll are silent. Later first-seen
/// sessions alert only when explicit start/end timestamps place the whole turn since the
/// preceding poll. Imported, undated and initially unknown sessions baseline silently.
/// Unknown, malformed and missing records preserve latches, not evidence of progress.
/// A wholly missed successful turn is reported only after a completed baseline, with
/// a strictly newer start and end, and a start after the preceding monitor poll.
/// No I/O, clocks, timers or conversation content are owned by this tracker.
/// </summary>
public sealed class AttentionTracker
{
    public const int MaximumRecords = 100;
    public const int MaximumSessions = 512;
    private readonly Dictionary<(string Source, string Id), AttentionSessionState> _sessions = [];
    private readonly List<AttentionEvent> _events = [];
    private DateTimeOffset? _observedAt;
    private AttentionState? _captured;
    private bool _firstPoll = true;
    private long _nextKey;

    public IReadOnlyList<AttentionEvent> Records { get; private set; } = Array.Empty<AttentionEvent>();
    public int UnreadCount => _events.Count(item => !item.Seen);
    public bool CapacityExceeded { get; private set; }

    public IReadOnlyList<AttentionEvent> Update(MonitorSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(snapshot.Sessions);
        if (_observedAt is { } previous && snapshot.ObservedAt <= previous)
            return Array.Empty<AttentionEvent>();

        var previousPoll = _observedAt;
        var startup = _firstPoll;
        _firstPoll = false;
        _observedAt = snapshot.ObservedAt;
        CapacityExceeded = false;
        var present = snapshot.Sessions.Where(HasIdentity)
            .Select(chat => (chat.Source, chat.Id)).ToHashSet();
        var visited = new HashSet<(string Source, string Id)>();
        var added = new List<AttentionEvent>();
        foreach (var chat in snapshot.Sessions.Where(HasIdentity)
            .OrderBy(chat => chat.Source, StringComparer.Ordinal)
            .ThenBy(chat => chat.Id, StringComparer.Ordinal))
        {
            var identity = (chat.Source, chat.Id);
            if (!visited.Add(identity))
                continue;
            var correctsCompletion = chat.PendingBackgroundCommands > 0 && chat.IsActive &&
                chat.TurnStarted is not null && IsTrustworthy(chat, snapshot.ObservedAt);
            if (correctsCompletion && _events.RemoveAll(item => item.Kind == AttentionKind.Completed &&
                item.Chat.Source == chat.Source && item.Chat.Id == chat.Id &&
                item.Chat.TurnStarted == chat.TurnStarted && item.OccurredAt <= chat.LastActivity) > 0)
                _captured = null;
            var firstSeen = !_sessions.TryGetValue(identity, out var state);
            if (firstSeen)
            {
                if (_sessions.Count == MaximumSessions)
                {
                    var absent = _sessions.Values.Where(item => !present.Contains((item.Source, item.Id)))
                        .OrderBy(item => item.LastSeenAt)
                        .ThenBy(item => item.Source, StringComparer.Ordinal)
                        .ThenBy(item => item.Id, StringComparer.Ordinal).FirstOrDefault();
                    // Never evict a present session and lose its latch. At saturation,
                    // additional sessions remain untracked (and silent) until a slot opens.
                    if (absent is null)
                    {
                        CapacityExceeded = true;
                        continue;
                    }
                    _sessions.Remove((absent.Source, absent.Id));
                }
                state = new(chat.Id, chat.Source, snapshot.ObservedAt,
                    null, null, null, null, null, null, true);
                _captured = null;
            }

            state = state! with { LastSeenAt = snapshot.ObservedAt };
            if (correctsCompletion && state.TerminalAt is { } wrongEnd &&
                state.TurnStarted == chat.TurnStarted && chat.LastActivity >= wrongEnd)
            {
                state = state with { TerminalAt = null, LastOutcome = null, ActiveEvidenceAt = chat.LastActivity };
                _captured = null;
            }
            _sessions[identity] = state;
            if (!IsTrustworthy(chat, snapshot.ObservedAt)
                || chat.LastActivity < state.LatestEvidenceAt
                || chat.TurnStarted < state.TurnStarted)
                continue;

            var outcome = Outcome(chat);
            if (outcome is not null && (chat.LastActivity is null
                || chat.LastActivity < state.ActiveEvidenceAt))
                continue;

            var evidence = Latest(chat.LastActivity, chat.TurnStarted);
            if (chat.IsActive && state.TerminalAt is { } terminal
                && (chat.TurnStarted is { } start ? start <= terminal : evidence is null || evidence <= terminal))
                continue;

            var newTurn = chat.TurnStarted is { } turn
                && turn > (state.TurnStarted ?? state.LatestEvidenceAt ?? DateTimeOffset.MaxValue);
            var freshFirstTurn = firstSeen && !startup && previousPoll is { } priorPoll
                && chat.TurnStarted is { } firstStart && chat.LastActivity is { } firstEnd
                && firstStart >= priorPoll && firstEnd >= firstStart;
            var progress = evidence is { } at
                && (state.LatestEvidenceAt is null || at > state.LatestEvidenceAt);
            var waiting = newTurn ? null : state.WaitingFor;
            var active = state.ActiveEvidenceAt;
            var ended = state.TerminalAt;
            AttentionKind? lastOutcome = null;
            AttentionKind? notification = null;

            if (chat.IsActive)
            {
                active = Latest(active, evidence ?? snapshot.ObservedAt);
                if (chat.Status is ChatStatus.Running or ChatStatus.UsingTools)
                {
                    // A stale running label is not evidence that an approval was acted on.
                    if (newTurn || progress)
                        waiting = null;
                }
                else if (chat.Status is ChatStatus.WaitingForApproval or ChatStatus.WaitingForInput)
                {
                    var kind = chat.Status == ChatStatus.WaitingForApproval
                        ? AttentionKind.Approval : AttentionKind.Input;
                    if (waiting != kind)
                        notification = kind;
                    waiting = kind;
                }
            }
            else if (outcome is { } kind)
            {
                var end = chat.LastActivity!.Value;
                var afterActive = active is not null && end >= active;
                var missedShortTurn = kind == AttentionKind.Completed
                    && state.LastOutcome == AttentionKind.Completed && newTurn
                    && state.TerminalAt is { } priorEnd && chat.TurnStarted > priorEnd
                    && previousPoll is { } poll && chat.TurnStarted > poll
                    && end > state.LatestEvidenceAt;
                if ((state.TerminalAt is null || end > state.TerminalAt)
                    && (afterActive || missedShortTurn || freshFirstTurn))
                    notification = kind;
                ended = Latest(ended, end);
                active = null;
                waiting = null;
                lastOutcome = kind;
            }
            else
            {
                // Resume, idle and process loss do not close an observed turn successfully.
                active = null;
            }

            if (notification is { } attention && (!state.BaselineRequired || freshFirstTurn))
            {
                if (_nextKey >= long.MaxValue - 1)
                    throw new InvalidOperationException("Attention event keys are exhausted.");
                var item = new AttentionEvent(++_nextKey, chat, attention,
                    chat.LastActivity ?? snapshot.ObservedAt, false);
                added.Add(item);
                _events.Add(item);
            }
            var updated = state with
            {
                TurnStarted = Latest(state.TurnStarted, chat.TurnStarted),
                LatestEvidenceAt = Latest(state.LatestEvidenceAt, evidence),
                ActiveEvidenceAt = active,
                TerminalAt = ended,
                LastOutcome = lastOutcome,
                WaitingFor = waiting,
                BaselineRequired = false
            };
            if (updated != state)
                _captured = null;
            _sessions[identity] = updated;
        }

        Publish();
        return Array.AsReadOnly(Ordered(added).ToArray());
    }

    public bool MarkSeen(long key)
    {
        var index = _events.FindIndex(item => item.Key == key);
        if (index < 0 || _events[index].Seen)
            return false;
        _events[index] = _events[index] with { Seen = true };
        _captured = null;
        Publish();
        return true;
    }

    public void MarkAllSeen()
    {
        if (_events.Any(item => !item.Seen))
            _captured = null;
        for (var index = 0; index < _events.Count; index++)
            _events[index] = _events[index] with { Seen = true };
        Publish();
    }

    /// <summary>
    /// Unchanged polls reuse the checkpoint watermark, avoiding writes merely because time
    /// passed. Live poll ordering and eviction recency still advance on every accepted poll.
    /// </summary>
    public AttentionState Capture()
    {
        _captured ??= new(1, _nextKey, _observedAt, _events.ToArray(),
            _sessions.Values.OrderBy(item => item.Source, StringComparer.Ordinal)
                .ThenBy(item => item.Id, StringComparer.Ordinal).ToArray());
        return _captured with { Events = _captured.Events.ToArray(), Sessions = _captured.Sessions.ToArray() };
    }

    public static AttentionTracker Restore(AttentionState state)
    {
        if (state is null || state.Version != 1 || state.NextKey < 0 || state.NextKey == long.MaxValue
            || state.Events is null || state.Events.Length > MaximumRecords
            || state.Sessions is null || state.Sessions.Length > MaximumSessions
            || state.ObservedAt is null && (state.NextKey != 0 || state.Events.Length != 0 || state.Sessions.Length != 0)
            || state.Events.Any(item => !ValidEvent(item, state.NextKey, state.ObservedAt))
            || state.Events.Select(item => item.Key).Distinct().Count() != state.Events.Length
            || state.Sessions.Any(item => !ValidSession(item, state.ObservedAt))
            || state.Sessions.Select(item => (item.Source, item.Id)).Distinct().Count() != state.Sessions.Length)
            throw new InvalidDataException("Invalid attention state.");

        var tracker = new AttentionTracker { _nextKey = state.NextKey, _observedAt = state.ObservedAt };
        tracker._events.AddRange(state.Events);
        foreach (var item in state.Sessions)
            tracker._sessions.Add((item.Source, item.Id), item with { BaselineRequired = true });
        tracker.Publish();
        return tracker;
    }

    private void Publish()
    {
        var retained = Ordered(_events).Take(MaximumRecords).ToArray();
        _events.Clear();
        _events.AddRange(retained);
        Records = Array.AsReadOnly(retained);
    }

    private static IOrderedEnumerable<AttentionEvent> Ordered(IEnumerable<AttentionEvent> events) =>
        events.OrderByDescending(item => item.OccurredAt).ThenByDescending(item => item.Key);

    private static bool HasIdentity(ChatSnapshot? chat) => chat is not null
        && !string.IsNullOrWhiteSpace(chat.Id) && !string.IsNullOrWhiteSpace(chat.Source);

    private static bool IsTrustworthy(ChatSnapshot chat, DateTimeOffset observedAt) =>
        HasIdentity(chat) && chat.Title is not null && chat.Model is not null && chat.Activity is not null
        && Enum.IsDefined(chat.Status) && chat.Status != ChatStatus.Unknown
        && string.IsNullOrWhiteSpace(chat.DataWarning)
        && !(chat.LastActivity > observedAt || chat.TurnStarted > observedAt
            || chat.TurnStarted > chat.LastActivity);

    private static AttentionKind? Outcome(ChatSnapshot chat) =>
        SessionRunHistory.ExplicitOutcome(chat) switch
        {
            SessionRunOutcome.Completed => AttentionKind.Completed,
            SessionRunOutcome.Failed => AttentionKind.Failed,
            _ => null
        };

    private static DateTimeOffset? Latest(DateTimeOffset? first, DateTimeOffset? second) =>
        first is null ? second : second is null || first >= second ? first : second;

    private static bool ValidEvent(AttentionEvent? item, long nextKey, DateTimeOffset? observedAt) =>
        item is not null && item.Chat is not null && observedAt is { } now
        && item.Key > 0 && item.Key <= nextKey && Enum.IsDefined(item.Kind)
        && item.OccurredAt <= now && IsTrustworthy(item.Chat, item.OccurredAt)
        && (item.Chat.LastActivity is null || item.Chat.LastActivity == item.OccurredAt)
        && (item.Kind switch
        {
            AttentionKind.Approval => item.Chat.Status == ChatStatus.WaitingForApproval,
            AttentionKind.Input => item.Chat.Status == ChatStatus.WaitingForInput,
            _ => Outcome(item.Chat) == item.Kind && item.Chat.LastActivity == item.OccurredAt
        });

    private static bool ValidSession(AttentionSessionState? item, DateTimeOffset? observedAt) =>
        item is not null && observedAt is { } now
        && !string.IsNullOrWhiteSpace(item.Id) && !string.IsNullOrWhiteSpace(item.Source)
        && item.LastSeenAt <= now
        && !(item.TurnStarted > item.LastSeenAt || item.LatestEvidenceAt > item.LastSeenAt
            || item.ActiveEvidenceAt > item.LastSeenAt || item.TerminalAt > item.LastSeenAt)
        && (item.TurnStarted is null || item.LatestEvidenceAt is not null
            && item.TurnStarted <= item.LatestEvidenceAt)
        && (item.TerminalAt is null || item.LatestEvidenceAt is not null
            && item.TerminalAt <= item.LatestEvidenceAt)
        && !(item.ActiveEvidenceAt < item.TurnStarted || item.ActiveEvidenceAt < item.LatestEvidenceAt)
        && !(item.ActiveEvidenceAt <= item.TerminalAt)
        && (item.LastOutcome is null or AttentionKind.Completed or AttentionKind.Failed)
        && (item.LastOutcome is null || item.TerminalAt is not null && item.ActiveEvidenceAt is null
            && item.LatestEvidenceAt == item.TerminalAt && item.WaitingFor is null)
        && (item.WaitingFor is null or AttentionKind.Approval or AttentionKind.Input);
}
