namespace AgentSessionMonitor.Core;

public static class SessionNavigation
{
    public static (string Label, string Description) Describe(ChatSnapshot chat) => chat.Source switch
    {
        "Scout" when chat.ScoutSessionId is not null =>
            ("Switch to chat", "Find this exact, uniquely named Scout chat using its sidebar. If it is unavailable or ambiguous, show an error rather than open another chat."),
        "GitHub Copilot" => ("Open Copilot", "Open GitHub Copilot. Select this title in its chat list; this version has no verified external session link."),
        "Copilot CLI" => ("Show session files", "Open this CLI session's local folder. Does not start another runtime or submit a prompt."),
        "VS Code" or "VS Code Insiders" => ("Open VS Code", "Bring VS Code forward. Select this title in chat history; remote and multiple-window sessions may need manual selection."),
        _ => ("Open Scout", "Bring Scout forward. This runtime has no mapped Scout chat ID for exact selection.")
    };

    public static string ResolveScoutTitle(ChatSnapshot chat)
    {
        if (chat.Source != "Scout" || chat.ScoutSessionId is null)
            throw new InvalidOperationException("This chat has no mapped Scout session identity.");
        var store = ScoutTitleIndex.ForCurrentUser();
        var index = store.Read();
        if (!index.TryGetValue(chat.Id, out var title) || title.SessionId != chat.ScoutSessionId)
            throw new InvalidOperationException("Scout's session mapping changed. Refresh the monitor before switching.");
        if (store.AllTitles.Count(name => string.Equals(name, title.Name, StringComparison.Ordinal)) != 1)
            throw new InvalidOperationException("More than one Scout chat has this title. Select it manually in Scout; no chat was selected automatically.");
        if (store.AllTitles.Any(name => name != title.Name &&
            (ScoutChatNavigation.MatchesRow($"{name} More actions", title.Name) ||
             ScoutChatNavigation.MatchesRow($"{title.Name} More actions", name))))
            throw new InvalidOperationException("This Scout title overlaps another chat's navigation label. Select it manually; no chat was selected automatically.");
        return title.Name;
    }

    public static bool IsScoutSessionSelected(ChatSnapshot chat)
    {
        var index = ScoutTitleIndex.ForCurrentUser();
        index.Read();
        return chat.ScoutSessionId is not null && index.ActiveSessionId == chat.ScoutSessionId;
    }
}
