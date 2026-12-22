namespace AgentSessionMonitor.Core;

public sealed class ChatMonitor : IDisposable
{
    private readonly ScoutMonitor scout;
    private readonly VsCodeMonitor? vsCode;
    private readonly CopilotMonitor? copilot;
    public bool IncludesVsCode => vsCode is not null;
    public bool IncludesCopilot => copilot is not null;

    public ChatMonitor(string? scoutRoot = null, string? vsCodeRoot = null, string? copilotRoot = null)
    {
        scout = new(scoutRoot);
        if (scoutRoot is null || vsCodeRoot is not null)
            vsCode = new(vsCodeRoot);
        if (scoutRoot is null || copilotRoot is not null)
            copilot = new(copilotRoot);
    }

    public MonitorSnapshot Poll()
    {
        var snapshot = scout.Poll();
        if (vsCode is not null)
        {
            var code = vsCode.Poll();
            snapshot = snapshot with
            {
                Sessions = snapshot.Sessions.Concat(code.Sessions).ToList(),
                IncludesVsCode = true, IsVsCodeRunning = code.IsRunning, VsCodeWarning = code.Warning
            };
        }
        if (copilot is not null)
        {
            var localCopilot = copilot.Poll();
            snapshot = snapshot with
            {
                Sessions = snapshot.Sessions.Concat(localCopilot.Sessions).ToList(),
                IncludesCopilot = true, HasLiveCopilotOwner = localCopilot.HasLiveOwner, CopilotWarning = localCopilot.Warning
            };
        }
        return snapshot;
    }

    public void Dispose()
    {
        scout.Dispose();
        vsCode?.Dispose();
        copilot?.Dispose();
    }
}
