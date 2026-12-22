using System.Runtime.InteropServices;
using System.Threading.Channels;
using AgentSessionMonitor.Core;

namespace AgentSessionMonitor;

internal sealed class AttentionSounds : IDisposable
{
    private readonly Channel<AttentionKind> queue = Channel.CreateUnbounded<AttentionKind>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
    private readonly HashSet<AttentionKind> pending = [];
    private readonly object gate = new();
    private readonly Task worker;
    private bool enabled = true;
    private bool disposed;

    internal event Action<string>? PlaybackFailed;

    internal AttentionSounds() => worker = Task.Run(PlayQueuedAsync);

    internal void SetEnabled(bool value)
    {
        lock (gate)
            enabled = value;
    }

    internal void Enqueue(IEnumerable<AttentionEvent> alerts)
    {
        lock (gate)
        {
            if (!enabled || disposed)
                return;
            foreach (var kind in alerts.Select(alert => alert.Kind).Distinct())
                if (pending.Add(kind) && !queue.Writer.TryWrite(kind))
                    pending.Remove(kind);
        }
    }

    private async Task PlayQueuedAsync()
    {
        await foreach (var kind in queue.Reader.ReadAllAsync())
        {
            bool play;
            lock (gate)
                play = enabled && !disposed;
            if (play && !PlaySound(CreateWave(kind), IntPtr.Zero, 0x0004 | 0x0002))
                PlaybackFailed?.Invoke("Windows could not play the attention sound. Check the output device and volume; the session alert is still listed.");
            lock (gate)
                pending.Remove(kind);
        }
    }

    internal static byte[] CreateWave(AttentionKind kind)
    {
        (double Frequency, double Seconds)[] notes = kind switch
        {
            AttentionKind.Completed => [(523.25, .12), (659.25, .12), (783.99, .22)],
            AttentionKind.Approval => [(880, .17), (0, .10), (880, .17)],
            AttentionKind.Input => [(659.25, .10), (0, .07), (659.25, .10), (0, .07), (659.25, .18)],
            AttentionKind.Failed => [(440, .15), (329.63, .15), (220, .24)],
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };
        const int rate = 22050;
        var samples = notes.Sum(note => (int)(note.Seconds * rate));
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write("RIFF"u8);
        writer.Write(36 + samples * 2);
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(rate);
        writer.Write(rate * 2);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(samples * 2);
        foreach (var note in notes)
        {
            var count = (int)(note.Seconds * rate);
            for (var index = 0; index < count; index++)
            {
                var envelope = Math.Min(1, Math.Min(index / (rate * .008), (count - index - 1) / (rate * .012)));
                writer.Write((short)(6000 * envelope * Math.Sin(2 * Math.PI * note.Frequency * index / rate)));
            }
        }
        return stream.ToArray();
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed)
                return;
            disposed = true;
            queue.Writer.TryComplete();
        }
        worker.GetAwaiter().GetResult();
    }

    [DllImport("winmm.dll", EntryPoint = "PlaySoundW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PlaySound(byte[] sound, IntPtr module, uint flags);
}
