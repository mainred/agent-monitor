using System.Security.Cryptography;
using System.Text.Json;
using AgentSessionMonitor.Core;

namespace AgentSessionMonitor;

internal sealed class RunHistoryStore
{
    private readonly ProtectedStateFile _file;
    private RunHistoryState? _saved;
    private bool _readFailed;
    public string? Warning { get; private set; }

    public RunHistoryStore(string? scout, string? code, string? copilot)
        => _file = new("history", scout, code, copilot);

    public SessionRunHistory Load()
    {
        try
        {
            _saved = _file.Read<RunHistoryState>();
            return SessionRunHistory.Restore(_saved, DateTimeOffset.UtcNow);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return new();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
            or CryptographicException or JsonException)
        {
            _readFailed = true;
            Warning = $"Cannot load history. Original file preserved; new runs are memory only. {ex.Message}";
            return new();
        }
    }

    public void Save(SessionRunHistory history, bool closing = false)
    {
        if (_readFailed)
            return;
        var state = history.Capture();
        // A poll advances LastSeenAt even when nothing else changed. Flush it on exit.
        if (!_file.NeedsMigration && (_saved is null && state.NextKey == 0 ||
            _saved is not null && state.NextKey == _saved.NextKey && state.EvictedThrough == _saved.EvictedThrough &&
            state.Runs.Length == _saved.Runs.Length && state.Runs.Zip(_saved.Runs).All(pair =>
                pair.First == pair.Second || !closing && pair.First == (pair.Second with { LastSeenAt = pair.First.LastSeenAt }))))
        {
            Warning = null;
            return;
        }
        try
        {
            _file.Write(state);
            _saved = state;
            Warning = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        {
            Warning = $"Cannot save history. {ex.Message}";
        }
    }
}
