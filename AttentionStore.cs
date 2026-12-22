using System.Security.Cryptography;
using System.Text.Json;
using AgentSessionMonitor.Core;

namespace AgentSessionMonitor;

internal sealed record AttentionSavedState(int Version, bool SoundsEnabled, AttentionState Tracker);

internal sealed class AttentionStore(string? scout, string? code, string? copilot)
{
    private readonly ProtectedStateFile file = new("attention", scout, code, copilot);
    private byte[]? savedHash;
    private bool readFailed;
    internal string? Warning { get; private set; }

    internal (AttentionTracker Tracker, bool SoundsEnabled) Load()
    {
        try
        {
            var state = file.Read<AttentionSavedState>();
            if (state.Version != 1 || state.Tracker is null)
                throw new InvalidDataException("Unsupported attention state.");
            var tracker = AttentionTracker.Restore(state.Tracker);
            return (tracker, state.SoundsEnabled);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return (new(), true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException
            or CryptographicException or JsonException)
        {
            readFailed = true;
            Warning = $"Cannot load attention alerts. Original file preserved; alerts are memory only. {exception.Message}";
            return (new(), true);
        }
    }

    internal void Save(AttentionTracker tracker, bool soundsEnabled)
    {
        if (readFailed)
            return;
        var state = new AttentionSavedState(1, soundsEnabled, tracker.Capture());
        var bytes = JsonSerializer.SerializeToUtf8Bytes(state);
        byte[] hash;
        try { hash = SHA256.HashData(bytes); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
        if (savedHash is not null && hash.AsSpan().SequenceEqual(savedHash))
            return;
        try
        {
            file.Write(state);
            savedHash = hash;
            Warning = null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or CryptographicException)
        {
            Warning = $"Cannot save attention alerts. {exception.Message}";
        }
    }
}
