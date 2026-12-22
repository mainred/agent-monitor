namespace AgentSessionMonitor.Core;

internal sealed class JsonLineReader(Action<ReadOnlyMemory<byte>> accept, Action reset) : IDisposable
{
    private const int MaxRecordBytes = 64 * 1024 * 1024;
    private readonly MemoryStream pending = new();
    private readonly byte[] buffer = new byte[64 * 1024];
    private long position;
    private DateTime lastWrite;
    private DateTime creation;
    private byte[] prefix = [];
    private byte[] tail = [];

    public bool HasPartialRecord => pending.Length > 0;

    public void Read(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete, buffer.Length, FileOptions.SequentialScan);
        var info = new FileInfo(path);
        var newPrefix = new byte[Math.Min(128, (int)Math.Min(file.Length, 128))];
        file.ReadExactly(newPrefix);
        var prefixMatches = prefix.AsSpan().SequenceEqual(newPrefix.AsSpan(0, Math.Min(prefix.Length, newPrefix.Length)));
        var tailMatches = file.Length >= position;
        if (tailMatches && tail.Length > 0)
        {
            file.Position = position - tail.Length;
            var previousTail = new byte[tail.Length];
            file.ReadExactly(previousTail);
            tailMatches = previousTail.AsSpan().SequenceEqual(tail);
        }
        if (file.Length < position || creation != default && creation != info.CreationTimeUtc
            || !prefixMatches || !tailMatches || file.Length == position && lastWrite != default && lastWrite != info.LastWriteTimeUtc)
        {
            reset();
            pending.SetLength(0);
            position = 0;
        }
        prefix = newPrefix;
        creation = info.CreationTimeUtc;
        lastWrite = info.LastWriteTimeUtc;
        file.Position = position;

        int read;
        while ((read = file.Read(buffer)) != 0)
        {
            var start = 0;
            for (var i = 0; i < read; i++)
            {
                if (buffer[i] != (byte)'\n')
                    continue;
                Append(buffer.AsSpan(start, i - start));
                if (pending.Length > 0)
                {
                    var length = (int)pending.Length;
                    if (pending.GetBuffer()[length - 1] == (byte)'\r')
                        length--;
                    if (length > 0)
                        accept(pending.GetBuffer().AsMemory(0, length));
                }
                pending.SetLength(0);
                start = i + 1;
            }
            Append(buffer.AsSpan(start, read - start));
            position += read;
        }
        tail = new byte[(int)Math.Min(128, position)];
        file.Position = position - tail.Length;
        file.ReadExactly(tail);
    }

    private void Append(ReadOnlySpan<byte> bytes)
    {
        if (pending.Length + bytes.Length > MaxRecordBytes)
            throw new InvalidDataException("A journal record exceeds the 64 MB safety limit.");
        pending.Write(bytes);
    }

    public void Dispose() => pending.Dispose();
}
