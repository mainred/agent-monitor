using System.Diagnostics;
using System.Text.RegularExpressions;

namespace AgentSessionMonitor.Core;

internal sealed class SessionOwners
{
    private readonly Dictionary<int, DateTimeOffset?> processes = [];

    internal void Refresh() => processes.Clear();

    internal bool IsRunning(string directory)
    {
        foreach (var path in Directory.EnumerateFiles(directory, "inuse.*.lock"))
        {
            var match = Regex.Match(Path.GetFileName(path), @"^inuse\.(\d+)\.lock$");
            if (!match.Success || !int.TryParse(match.Groups[1].Value, out var pid))
                continue;
            if (!processes.TryGetValue(pid, out var started))
            {
                try
                {
                    using var process = Process.GetProcessById(pid);
                    started = process.HasExited ? null : new DateTimeOffset(process.StartTime.ToUniversalTime());
                }
                catch (ArgumentException)
                {
                    started = null;
                }
                catch (InvalidOperationException)
                {
                    started = null;
                }
                processes[pid] = started;
            }
            // A stale lock must not attach to a later process that happens to reuse its PID.
            if (started is not null && started <= new DateTimeOffset(File.GetLastWriteTimeUtc(path)).AddSeconds(2))
                return true;
        }
        return false;
    }
}
