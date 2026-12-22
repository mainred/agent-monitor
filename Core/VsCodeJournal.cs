using System.Text.Json;

namespace AgentSessionMonitor.Core;

internal sealed class VsCodeJournal : IDisposable
{
    private readonly JsonLineReader reader;
    private readonly List<RequestMetadata> requests = [];
    private bool initialized;
    private bool malformed;
    private string? sessionId;
    private DateTime flatWrite;
    private long flatLength = -1;
    public bool HasPartialRecord => reader.HasPartialRecord;

    internal VsCodeJournal() => reader = new(Accept, Reset);

    internal void Read(string path, string expectedId)
    {
        if (path.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase))
            reader.Read(path);
        else
        {
            var info = new FileInfo(path);
            if (info.Length != flatLength || info.LastWriteTimeUtc != flatWrite)
            {
                if (info.Length > 64 * 1024 * 1024)
                    throw new InvalidDataException("VS Code chat record exceeds the 64 MB safety limit.");
                Reset();
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var document = JsonDocument.Parse(stream);
                ReadSnapshot(document.RootElement);
                flatWrite = info.LastWriteTimeUtc;
                flatLength = info.Length;
            }
        }
        if (!initialized || malformed || !string.Equals(sessionId, expectedId, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("VS Code's session records are incomplete, malformed, or do not match their index.");
    }

    internal ChatSnapshot Apply(ChatSnapshot chat, DateTimeOffset now)
    {
        if (requests.Count == 0)
            return chat with { Status = ChatStatus.Idle, Activity = "No request in the saved session" };
        var request = requests[^1];
        var state = request.State ?? (request.Cancelled ? 2 : request.HasResult ? 1 : -1);
        var status = state switch
        {
            0 => ChatStatus.Running,
            1 => request.Error ? request.CancelledError ? ChatStatus.Stopped : ChatStatus.Error : ChatStatus.Idle,
            2 => ChatStatus.Stopped,
            3 => ChatStatus.Error,
            4 => ChatStatus.WaitingForInput,
            _ => ChatStatus.Unknown
        };
        var activity = status switch
        {
            ChatStatus.Running => "VS Code saved a request in progress",
            ChatStatus.WaitingForInput => "VS Code is waiting for confirmation or input",
            ChatStatus.Idle => "Last saved VS Code request completed",
            ChatStatus.Stopped => "Last saved VS Code request was cancelled",
            ChatStatus.Error => "Last saved VS Code request failed",
            _ => "Live status is not present in the saved VS Code record"
        };
        if (status is ChatStatus.Running or ChatStatus.WaitingForInput && !chat.OwnerRunning)
        {
            status = ChatStatus.Stopped;
            activity = "VS Code is not running; unfinished saved request";
        }
        else if (status == ChatStatus.Running && (request.Started is null || now - request.Started > TimeSpan.FromMinutes(3)))
        {
            status = ChatStatus.Quiet;
            activity = "Saved request is unfinished; no live heartbeat is available";
        }
        return chat with
        {
            Status = status, Activity = activity, Model = request.Model ?? chat.Model,
            TurnStarted = request.Started,
            LastActivity = request.Completed ?? request.Started ?? chat.LastActivity
        };
    }

    private void Reset()
    {
        requests.Clear();
        initialized = false;
        malformed = false;
        sessionId = null;
    }

    private void ReadSnapshot(JsonElement snapshot)
    {
        if (snapshot.ValueKind != JsonValueKind.Object || VsCodeJson.Number(snapshot, "version") != 3 ||
            !snapshot.TryGetProperty("requests", out var items) || items.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("Unsupported VS Code session snapshot.");
        requests.Clear();
        foreach (var item in items.EnumerateArray())
            requests.Add(RequestMetadata.Parse(item));
        sessionId = VsCodeJson.String(snapshot, "sessionId");
        initialized = true;
    }

    private void Accept(ReadOnlyMemory<byte> bytes)
    {
        try
        {
            using var document = JsonDocument.Parse(bytes);
            var record = document.RootElement;
            var kind = VsCodeJson.Number(record, "kind");
            if (kind == 0)
            {
                Reset();
                ReadSnapshot(record.GetProperty("v"));
                return;
            }
            if (!initialized || kind is not (1 or 2 or 3) ||
                !record.TryGetProperty("k", out var path) || path.ValueKind != JsonValueKind.Array || path.GetArrayLength() == 0)
                throw new InvalidDataException("Invalid VS Code session update.");
            var value = record.TryGetProperty("v", out var found) ? found : default;
            if (path[0].ValueKind != JsonValueKind.String)
                throw new InvalidDataException("Invalid VS Code session update path.");
            if (path[0].GetString() == "sessionId" && path.GetArrayLength() == 1)
            {
                sessionId = kind == 3 ? null : value.GetString();
                return;
            }
            if (path[0].GetString() != "requests")
                return;
            if (path.GetArrayLength() == 1)
            {
                if (kind is 1 or 3)
                    requests.Clear();
                if (kind == 2 && VsCodeJson.Number(record, "i") is { } length)
                {
                    if (length < 0 || length > requests.Count)
                        throw new InvalidDataException("Invalid VS Code request truncation.");
                    requests.RemoveRange(length, requests.Count - length);
                }
                if (kind != 3 && value.ValueKind != JsonValueKind.Undefined)
                {
                    if (value.ValueKind != JsonValueKind.Array)
                        throw new InvalidDataException("Invalid VS Code requests array.");
                    foreach (var item in value.EnumerateArray())
                        requests.Add(RequestMetadata.Parse(item));
                }
                return;
            }
            if (!path[1].TryGetInt32(out var index) || index < 0 || index >= requests.Count)
                throw new InvalidDataException("Invalid VS Code request index.");
            if (path.GetArrayLength() == 2)
            {
                if (kind != 1)
                    throw new InvalidDataException("Unsupported VS Code request replacement.");
                requests[index] = RequestMetadata.Parse(value);
                return;
            }
            var field = path[2].GetString();
            if (field is not ("timestamp" or "modelId" or "modelState" or "isCanceled" or "result"))
                return;
            if (path.GetArrayLength() != 3 || kind is not (1 or 3))
                throw new InvalidDataException("Unsupported VS Code lifecycle update.");
            requests[index].Set(field, kind == 3 ? default : value);
        }
        catch (Exception exception) when (exception is JsonException or InvalidDataException or InvalidOperationException
            or KeyNotFoundException or FormatException or ArgumentOutOfRangeException)
        {
            malformed = true;
        }
    }

    public void Dispose() => reader.Dispose();

    private sealed class RequestMetadata
    {
        internal DateTimeOffset? Started;
        internal DateTimeOffset? Completed;
        internal string? Model;
        internal int? State;
        internal bool Cancelled, HasResult, Error, CancelledError;

        internal static RequestMetadata Parse(JsonElement value)
        {
            if (value.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("Invalid VS Code request metadata.");
            var request = new RequestMetadata();
            foreach (var name in new[] { "timestamp", "modelId", "modelState", "isCanceled", "result" })
                if (value.TryGetProperty(name, out var property))
                    request.Set(name, property);
            return request;
        }

        internal void Set(string field, JsonElement value)
        {
            var missing = value.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null;
            switch (field)
            {
                case "timestamp": Started = missing ? null : VsCodeJson.Time(value); break;
                case "modelId": Model = missing ? null : value.GetString(); break;
                case "isCanceled": Cancelled = !missing && value.GetBoolean(); break;
                case "modelState":
                    State = missing ? null : VsCodeJson.Number(value, "value");
                    Completed = missing ? null : VsCodeJson.Time(value, "completedAt");
                    break;
                case "result":
                    HasResult = !missing;
                    Error = !missing && value.TryGetProperty("errorDetails", out var error) && error.ValueKind == JsonValueKind.Object;
                    CancelledError = Error && VsCodeJson.String(value.GetProperty("errorDetails"), "code") == "canceled";
                    break;
            }
        }
    }
}

internal static class VsCodeJson
{
    internal static string? String(JsonElement value, string name) =>
        value.TryGetProperty(name, out var property) && property.ValueKind != JsonValueKind.Null ? property.GetString() : null;

    internal static int? Number(JsonElement value, string name) =>
        value.TryGetProperty(name, out var property) && property.ValueKind != JsonValueKind.Null ? property.GetInt32() : null;

    internal static DateTimeOffset? Time(JsonElement value, string name) =>
        value.TryGetProperty(name, out var property) && property.ValueKind != JsonValueKind.Null ? Time(property) : null;

    internal static DateTimeOffset Time(JsonElement value) => DateTimeOffset.FromUnixTimeMilliseconds(value.GetInt64());
}
