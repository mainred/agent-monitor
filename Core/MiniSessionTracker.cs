namespace AgentSessionMonitor.Core;

public enum MiniSessionKind
{
    Active,
    Attention,
    Completed
}

public sealed record MiniSessionRow(
    ChatSnapshot Chat,
    MiniSessionKind Kind,
    DateTimeOffset LastSeenAt,
    DateTimeOffset? CompletedAt,
    bool IsStale,
    DateTimeOffset? StaleSince = null);

/// <summary>
/// Keeps recent, explicitly successful turns, not general idle history. All time comes
/// from Update's snapshot; this class performs no I/O and owns no timers.
/// </summary>
public sealed class MiniSessionTracker
{
    public const int MaximumCompleted = 20;
    public static readonly TimeSpan SeedAge = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan Retention = TimeSpan.FromHours(1);

    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private DateTimeOffset _now;

    public IReadOnlyList<MiniSessionRow> Rows { get; private set; } = Array.Empty<MiniSessionRow>();
    public IReadOnlyList<MiniSessionRow> VisibleRows =>
        Rows.Where(row => row.IsStale || row.Chat.Status != ChatStatus.Unknown).ToArray();

    public void MarkSourceUnavailable(DateTimeOffset observedAt) =>
        Update(new MonitorSnapshot([], observedAt, "", false, null));

    public void Update(MonitorSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        // An older poll must not resurrect a previous turn or advance a dismissal backwards.
        if (_now != default && snapshot.ObservedAt < _now)
            return;
        _now = snapshot.ObservedAt;
        var present = new HashSet<string>(StringComparer.Ordinal);
        foreach (var chat in snapshot.Sessions)
        {
            if (!present.Add(chat.Id))
                continue;

            var isNew = !_entries.TryGetValue(chat.Id, out var entry);
            if (isNew)
            {
                // Ordinary idle history needs neither a row nor a retained entry.
                if (!chat.IsActive && !IsAttention(chat) && !CanSeed(chat))
                    continue;
                entry = new Entry(chat, _now);
                _entries.Add(chat.Id, entry);
            }

            var previous = entry!;
            var previousActivity = previous.LatestEvidenceAt;
            previous.LatestEvidenceAt = Latest(previousActivity, Latest(chat.LastActivity, chat.TurnStarted));
            var wasRelevant = previous.AwaitingCompletion || previous.CompletedAt is not null
                || previous.Attention;
            previous.Chat = chat;
            previous.LastSeenAt = _now;
            previous.StaleSince = null;
            if (chat.TurnStarted is { } start && previous.HandledCompletion is { } handled && start > handled.At)
            {
                previous.CompletedAt = null;
                previous.CompletionSuppressed = true;
            }

            if (chat.IsActive)
            {
                previous.CompletedAt = null;
                previous.CompletionSuppressed = true;
                previous.Attention = false;
                previous.AwaitingCompletion = true;
                var evidence = Latest(chat.TurnStarted, chat.LastActivity) ?? _now;
                previous.ActiveEvidenceAt = Latest(previous.ActiveEvidenceAt, evidence);
            }
            else if (IsSuccessful(chat) && chat.LastActivity is { } completedAt)
            {
                var signature = new CompletionEvidence(completedAt, chat.TurnStarted);
                var freshEvidence = previous.HandledCompletion != signature;
                var restoresKnownCompletion = !freshEvidence && !previous.CompletionSuppressed;
                var afterActive = previous.AwaitingCompletion
                    && completedAt >= previous.ActiveEvidenceAt;
                // A short turn can occur entirely between polls. Seed only genuinely newer
                // explicit evidence, never a dismissed record or a pre-resume completion.
                var canSeed = CanSeed(chat) && (isNew || !previous.AwaitingCompletion
                    && completedAt > (Latest(previousActivity, previous.HandledCompletion?.At) ?? DateTimeOffset.MinValue));
                if ((freshEvidence && (afterActive || canSeed) || restoresKnownCompletion)
                    && completedAt <= _now
                    && (chat.TurnStarted is null || chat.TurnStarted <= completedAt)
                    && _now - completedAt <= Retention)
                {
                    previous.CompletedAt = completedAt;
                    previous.HandledCompletion = signature;
                    previous.CompletionSuppressed = false;
                    previous.AwaitingCompletion = false;
                    previous.ActiveEvidenceAt = null;
                }
                previous.Attention = !string.IsNullOrWhiteSpace(chat.DataWarning)
                    && previous.CompletedAt is null;
            }
            else
            {
                // Resume, unknown, failure and cancellation are never successful turn evidence.
                previous.CompletedAt = null;
                previous.Attention = IsAttention(chat)
                    || wasRelevant && chat.Status is ChatStatus.Error or ChatStatus.Stopped or ChatStatus.Unknown;
                if (chat.Status != ChatStatus.Unknown)
                {
                    previous.CompletionSuppressed = true;
                    previous.AwaitingCompletion = false;
                    previous.ActiveEvidenceAt = null;
                }
            }
        }

        foreach (var pair in _entries.ToArray())
        {
            var entry = pair.Value;
            if (!present.Contains(pair.Key))
            {
                entry.StaleSince ??= _now;
                if (_now - entry.StaleSince >= Retention)
                    _entries.Remove(pair.Key);
            }
            else
            {
                if (entry.CompletedAt is { } completedAt && _now - completedAt > Retention)
                    entry.CompletedAt = null;
                if (!entry.Chat.IsActive && !entry.Attention && entry.CompletedAt is null
                && !entry.AwaitingCompletion && !CanSeed(entry.Chat)
                && (entry.Chat.LastActivity is null || _now - entry.Chat.LastActivity > SeedAge))
                {
                    // Also retain recent resume evidence so an older successful turn cannot be reseeded.
                    _entries.Remove(pair.Key);
                }
            }
        }

        foreach (var entry in _entries.Values.Where(e => e.CompletedAt is not null)
            .OrderByDescending(e => e.CompletedAt).ThenBy(e => e.Chat.Id, StringComparer.Ordinal)
            .Skip(MaximumCompleted))
        {
            entry.CompletedAt = null;
            entry.CompletionSuppressed = true;
        }
        PublishRows();
    }

    public bool Dismiss(string chatId)
    {
        if (!_entries.TryGetValue(chatId, out var entry) || entry.CompletedAt is null)
            return false;
        entry.CompletedAt = null;
        entry.CompletionSuppressed = true;
        PublishRows();
        return true;
    }

    public static bool IsSuccessful(ChatSnapshot chat) =>
        chat.PendingBackgroundCommands == 0 && chat.Status == ChatStatus.Idle && chat.Activity is
            "Turn finished" or "Task finished" or "Last saved VS Code request completed";

    private bool CanSeed(ChatSnapshot chat) =>
        IsSuccessful(chat) && chat.LastActivity is { } completedAt
        && completedAt <= _now && _now - completedAt <= SeedAge
        && (chat.TurnStarted is null || chat.TurnStarted <= completedAt);

    private static bool IsAttention(ChatSnapshot chat) =>
        chat.Status == ChatStatus.Error || !string.IsNullOrWhiteSpace(chat.DataWarning);

    private static DateTimeOffset? Latest(DateTimeOffset? first, DateTimeOffset? second) =>
        first is null ? second : second is null || first >= second ? first : second;

    private void PublishRows()
    {
        Rows = _entries.Values
            .Where(e => e.Chat.IsActive || e.Attention || e.CompletedAt is not null)
            .Select(e => new MiniSessionRow(e.Chat,
                e.CompletedAt is not null ? MiniSessionKind.Completed
                    : e.Chat.IsActive ? MiniSessionKind.Active : MiniSessionKind.Attention,
                e.LastSeenAt, e.CompletedAt, e.StaleSince is not null, e.StaleSince))
            .OrderBy(e => e.IsStale)
            .ThenBy(e => e.Kind)
            .ThenByDescending(e => e.Kind == MiniSessionKind.Completed ? e.CompletedAt : null)
            .ThenBy(e => e.Chat.Id, StringComparer.Ordinal)
            .ToArray();
    }

    private sealed class Entry(ChatSnapshot chat, DateTimeOffset now)
    {
        public ChatSnapshot Chat = chat;
        public DateTimeOffset LastSeenAt = now;
        public DateTimeOffset? LatestEvidenceAt;
        public DateTimeOffset? ActiveEvidenceAt;
        public DateTimeOffset? CompletedAt;
        public CompletionEvidence? HandledCompletion;
        public bool CompletionSuppressed;
        public bool AwaitingCompletion;
        public bool Attention;
        public DateTimeOffset? StaleSince;
    }

    private readonly record struct CompletionEvidence(DateTimeOffset At, DateTimeOffset? TurnStarted);
}
