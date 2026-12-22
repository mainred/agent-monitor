using System.Security.Cryptography;
using System.Text;
using AgentSessionMonitor;
using AgentSessionMonitor.Core;

internal static class AttentionSoundsTests
{
    internal static void Run(Action<string, Action> test)
    {
        test("attention categories have distinct bounded valid PCM chimes", () =>
        {
            var hashes = new HashSet<string>();
            foreach (var kind in Enum.GetValues<AttentionKind>())
            {
                var wave = AttentionSounds.CreateWave(kind);
                if (Encoding.ASCII.GetString(wave, 0, 4) != "RIFF" ||
                    Encoding.ASCII.GetString(wave, 8, 8) != "WAVEfmt " ||
                    Encoding.ASCII.GetString(wave, 36, 4) != "data" ||
                    BitConverter.ToInt32(wave, 4) != wave.Length - 8 ||
                    BitConverter.ToInt32(wave, 40) != wave.Length - 44 ||
                    BitConverter.ToInt16(wave, 20) != 1 || BitConverter.ToInt16(wave, 22) != 1 ||
                    BitConverter.ToInt16(wave, 34) != 16)
                    throw new InvalidOperationException("Invalid mono PCM WAV header.");
                var rate = BitConverter.ToInt32(wave, 24);
                var duration = (wave.Length - 44) / (2d * rate);
                if (duration < .3 || duration > .75)
                    throw new InvalidOperationException("Attention chime duration must be short and bounded.");
                var max = 0;
                for (var offset = 44; offset < wave.Length; offset += 2)
                    max = Math.Max(max, Math.Abs((int)BitConverter.ToInt16(wave, offset)));
                if (max < 1000 || max > 6000 || BitConverter.ToInt16(wave, 44) != 0 ||
                    BitConverter.ToInt16(wave, wave.Length - 2) != 0)
                    throw new InvalidOperationException("Audio amplitude/fade is invalid.");
                if (!hashes.Add(Convert.ToHexString(SHA256.HashData(wave))))
                    throw new InvalidOperationException("Different attention statuses must use different sounds.");
            }
        });
    }
}
