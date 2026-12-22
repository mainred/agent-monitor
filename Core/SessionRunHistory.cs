namespace AgentSessionMonitor.Core;

public enum SessionRunOutcome
{
    InProgress,
    Completed,
    Failed,
    Cancelled,
    Unconfirmed
}

public sealed record SessionRunRecord(
    long Key,
    ChatSnapshot Chat,
    DateTimeOffset? StartedAt,
    DateTimeOffset? EndedAt,
    SessionRunOutcome Outcome,
    DateTimeOffset FirstObservedAt,
    DateTimeOffset LastSeenAt,
    bool FromSavedMetadata,
    DateTimeOffset? StaleSince = null)
{
    public bool IsStale => StaleSince is not null;
    public bool IsTerminal => EndedAt is not null;
}

public sealed record RunHistoryState(int Version, long NextKey, DateTimeOffset? EvictedThrough,
    SessionRunRecord[] Runs);

/// <summary>
/// Bounded, metadata-only history of observed turns and explicit last-saved outcomes.
/// Missing sessions never imply completion. Time is supplied by the caller; no I/O or timers.
/// </summary>
public sealed class SessionRunHistory
{
    public const int MaximumRecords = 200;
    public static readonly TimeSpan StaleRetention = TimeSpan.FromHours(1);
    private readonly List<SessionRunRecord> _records = [];
    private DateTimeOffset _now;
    private DateTimeOffset? _evictedThrough;
    private long _nextKey;

    public IReadOnlyList<SessionRunRecord> Records { get; private set; } = Array.Empty<SessionRunRecord>();

    public RunHistoryState Capture() => new(1, _nextKey, _evictedThrough, _records.ToArray());

    public static SessionRunHistory Restore(RunHistoryState state, DateTimeOffset now)
    {
        if (state.Version != 1 || state.NextKey < 0 || state.NextKey == long.MaxValue ||
            state.Runs is null || state.Runs.Length > MaximumRecords ||
            state.Runs.Any(r => r?.Chat is null || string.IsNullOrWhiteSpace(r.Chat.Id) ||
                string.IsNullOrWhiteSpace(r.Chat.Source) || r.Chat.Title is null ||
                r.Key <= 0 || r.Key > state.NextKey || !Enum.IsDefined(r.Outcome) ||
                r.IsTerminal != (r.Outcome is SessionRunOutcome.Completed or SessionRunOutcome.Cancelled or SessionRunOutcome.Failed) ||
                r.IsTerminal && r.IsStale || r.EndedAt < r.StartedAt) ||
            state.Runs.Select(r => r.Key).Distinct().Count() != state.Runs.Length)
            throw new InvalidDataException("Invalid session history.");

        var history = new SessionRunHistory { _nextKey = state.NextKey, _evictedThrough = state.EvictedThrough };
        // Matching depends on insertion order, not the visible sort order.
        foreach (var run in state.Runs.OrderBy(r => r.Key))
        {
            if (run.StaleSince is { } since && now - since >= StaleRetention)
                continue;
            history._records.Add(run.Outcome == SessionRunOutcome.InProgress
                ? run with { Outcome = SessionRunOutcome.Unconfirmed }
                : run);
        }
        history.SortRecords();
        return history;
    }

    public void MarkSourceUnavailable(DateTimeOffset observedAt) =>
        Update(new MonitorSnapshot([], observedAt, "", false, null));

    public void Update(MonitorSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (_now != default && snapshot.ObservedAt < _now)
            return;
        _now = snapshot.ObservedAt;
        var present = new HashSet<string>(StringComparer.Ordinal);
        foreach (var chat in snapshot.Sessions)
        {
            if (!present.Add(chat.Id) || chat.TurnStarted > _now || chat.LastActivity > _now)
                continue;
            var latest = _records.LastOrDefault(record => record.Chat.Id == chat.Id);
            if (latest is { Outcome: SessionRunOutcome.Completed } && chat.PendingBackgroundCommands > 0 &&
                chat.TurnStarted is not null && chat.TurnStarted == latest.StartedAt &&
                chat.IsActive && chat.LastActivity >= latest.EndedAt)
            {
                var corrected = latest with
                {
                    Chat = chat, EndedAt = null, Outcome = SessionRunOutcome.InProgress,
                    LastSeenAt = _now, StaleSince = null
                };
                Replace(latest, corrected);
                latest = corrected;
            }
            var outcome = ExplicitOutcome(chat);
            if (outcome is not null && chat.LastActivity is { } end
                && (chat.TurnStarted is null || chat.TurnStarted <= end))
            {
                // Replayed saved records must not close a newer observed turn.
                if (latest is not null && (end < latest.StartedAt
                    || !latest.IsTerminal && end < latest.Chat.LastActivity
                    || latest.IsTerminal && end < latest.EndedAt))
                    continue;
                var sameTurn = latest is not null && (latest.StartedAt is not null
                    && latest.StartedAt == chat.TurnStarted
                    || latest.IsTerminal && latest.EndedAt == end
                    || !latest.IsTerminal && (latest.StartedAt is null || chat.TurnStarted is null));
                if (sameTurn)
                {
                    Replace(latest!, latest! with
                    {
                        Chat = chat, StartedAt = latest.StartedAt ?? chat.TurnStarted,
                        EndedAt = latest.EndedAt ?? end,
                        Outcome = latest.IsTerminal ? latest.Outcome : outcome.Value,
                        LastSeenAt = _now, StaleSince = null
                    });
                }
                else if (_evictedThrough is null || end > _evictedThrough)
                {
                    MarkUnconfirmed(latest);
                    _records.Add(new(++_nextKey, chat, chat.TurnStarted, end, outcome.Value,
                        _now, _now, true));
                }
            }
            else if (chat.IsActive)
            {
                if (latest is not null && (chat.LastActivity < latest.Chat.LastActivity
                    || latest.IsTerminal && (chat.TurnStarted ?? chat.LastActivity) <= latest.EndedAt))
                    continue;
                if (latest is { IsTerminal: false } && (latest.StartedAt is null
                    || chat.TurnStarted is null || latest.StartedAt == chat.TurnStarted))
                {
                    Replace(latest, latest with
                    {
                        Chat = chat, StartedAt = latest.StartedAt ?? chat.TurnStarted,
                        Outcome = SessionRunOutcome.InProgress, LastSeenAt = _now, StaleSince = null
                    });
                }
                else
                {
                    MarkUnconfirmed(latest);
                    _records.Add(new(++_nextKey, chat, chat.TurnStarted, null,
                        SessionRunOutcome.InProgress, _now, _now, false));
                }
            }
            else if (latest is { IsTerminal: false }
                && (chat.LastActivity is null || chat.LastActivity >= latest.Chat.LastActivity))
            {
                Replace(latest, latest with
                {
                    Chat = chat, Outcome = SessionRunOutcome.Unconfirmed, LastSeenAt = _now,
                    StaleSince = null
                });
            }
        }

        foreach (var record in _records.ToArray())
            if (!record.IsTerminal && !present.Contains(record.Chat.Id))
                MarkUnconfirmed(record);
        _records.RemoveAll(record => record.StaleSince is { } since && _now - since >= StaleRetention);
        var ordered = _records.OrderByDescending(SortTime).ThenByDescending(record => record.Key).ToArray();
        foreach (var record in ordered.Skip(MaximumRecords))
        {
            if (record.EndedAt is { } end && (_evictedThrough is null || end > _evictedThrough))
                _evictedThrough = end;
            _records.Remove(record);
        }
        SortRecords();
    }

    private void SortRecords() => Records = _records.OrderBy(record => record.IsStale)
        .ThenByDescending(SortTime).ThenByDescending(record => record.Key).ToArray();

    public static SessionRunOutcome? ExplicitOutcome(ChatSnapshot chat) =>
        MiniSessionTracker.IsSuccessful(chat) ? SessionRunOutcome.Completed
        : chat.Status == ChatStatus.Error && chat.Activity is
            "Task reported failure; inspect the source app"
            or "Session reported an error; inspect the source app"
            or "Background command failed; inspect the source app"
            or "Last saved VS Code request failed" ? SessionRunOutcome.Failed
        : chat.Status == ChatStatus.Stopped && chat.Activity is
            "Turn stopped" or "Session closed before a final response"
            or "Background command stopped" or "Session closed before background work completed"
            or "Last saved VS Code request was cancelled" ? SessionRunOutcome.Cancelled
        : null;

    private static DateTimeOffset SortTime(SessionRunRecord record) =>
        record.EndedAt ?? record.StartedAt ?? record.FirstObservedAt;

    private void Replace(SessionRunRecord old, SessionRunRecord updated) =>
        _records[_records.IndexOf(old)] = updated;

    private void MarkUnconfirmed(SessionRunRecord? record)
    {
        if (record is { IsTerminal: false })
            Replace(record, record with
            {
                Outcome = SessionRunOutcome.Unconfirmed, StaleSince = record.StaleSince ?? _now
            });
    }
}
