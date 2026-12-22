namespace AgentSessionMonitor.Core;

internal sealed class JournalReader : IDisposable
{
    private readonly JsonLineReader reader;
    public SessionState State { get; private set; } = new();
    public bool HasPartialRecord => reader.HasPartialRecord;

    public JournalReader() => reader = new(bytes => State.Accept(bytes), () => State = new());
    public void Read(string path) => reader.Read(path);
    public void Dispose() => reader.Dispose();
}
