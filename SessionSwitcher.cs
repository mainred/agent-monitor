using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using AgentSessionMonitor.Core;

namespace AgentSessionMonitor;

internal static class SessionSwitcher
{
    internal static async Task SwitchScoutAsync(ChatSnapshot chat)
    {
        // Use the foreground permission from the user's click before awaiting metadata I/O.
        var handle = FocusScoutWindow();
        var title = await Task.Run(() => SessionNavigation.ResolveScoutTitle(chat));
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                await Task.Run(() => SelectScoutChat(title, handle));
            }
            catch (Exception exception) when (IsTransientAutomationFailure(exception) && attempt < 2)
            {
                await Task.Delay(200);
                continue;
            }
            catch (Exception exception) when (IsTransientAutomationFailure(exception))
            {
                throw new InvalidOperationException("Scout's chat list kept changing during navigation. Try again once its search finishes.", exception);
            }
            var deadline = DateTime.UtcNow.AddSeconds(8);
            do
            {
                if (await Task.Run(() => SessionNavigation.IsScoutSessionSelected(chat)))
                    return;
                await Task.Delay(150);
            } while (DateTime.UtcNow < deadline);
            // Search and scrolling can replace a sidebar row while Invoke is queued.
            // Resolve the unique row again within the bounded retry count.
        }
        throw new InvalidOperationException("Scout received the chat selection, but its active-session metadata did not confirm the switch. Check the selected chat in Scout.");
    }

    private static void SelectScoutChat(string title, IntPtr handle)
    {
        var window = AutomationElement.FromHandle(handle);
        ShowSidebar(window);
        var existingSearch = Find(window, ControlType.Edit, "Search chats");
        if (existingSearch is not null && existingSearch.TryGetCurrentPattern(ValuePattern.Pattern, out var existingValue) &&
            !string.IsNullOrEmpty(((ValuePattern)existingValue).Current.Value))
        {
            // Scout ranks message contents and returns only ten search hits, so even a full
            // title can exclude its own chat. Prefer the unfiltered title list.
            ((ValuePattern)existingValue).SetValue("");
            var deadline = DateTime.UtcNow.AddSeconds(4);
            do
            {
                if (FindChatButtons(window, title).Count > 0)
                    break;
                Thread.Sleep(100);
            } while (DateTime.UtcNow < deadline);
        }
        var matches = FindChatButtons(window, title);
        if (matches.Count == 0)
        {
            var input = Find(window, ControlType.Edit, "Search chats");
            if (input is null)
            {
                var searchButton = Find(window, ControlType.Button, "Search chats");
                if (searchButton is null)
                    throw NotFound();
                if (searchButton.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out var expand))
                    ((ExpandCollapsePattern)expand).Expand();
                else
                    Invoke(searchButton);
                input = WaitFor(() => Find(window, ControlType.Edit, "Search chats"));
            }
            if (input is null || !input.TryGetCurrentPattern(ValuePattern.Pattern, out var value))
                throw NotFound();
            ((ValuePattern)value).SetValue(title);
            var deadline = DateTime.UtcNow.AddSeconds(4);
            do
            {
                matches = FindChatButtons(window, title);
                if (matches.Count > 0)
                    break;
                Thread.Sleep(100);
            } while (DateTime.UtcNow < deadline);
        }
        if (matches.Count != 1)
            throw new InvalidOperationException(matches.Count == 0
                ? "Scout is open, but this chat was not found in its sidebar/search results. Select the title manually; no other chat was opened."
                : "Scout shows multiple matching chats. Select the correct one manually; no chat was opened automatically.");
        var target = matches[0];
        if (target.TryGetCurrentPattern(ScrollItemPattern.Pattern, out var scroll))
            ((ScrollItemPattern)scroll).ScrollIntoView();
        Invoke(target);
    }

    private static IntPtr FocusScoutWindow()
    {
        var processes = Process.GetProcessesByName("scout");
        try
        {
            var windows = processes.Where(process => !process.HasExited && process.MainWindowHandle != IntPtr.Zero)
                .Select(process => process.MainWindowHandle).ToArray();
            if (windows.Length != 1)
                throw new InvalidOperationException("Open the main Scout window, then try Switch to chat again.");
            var handle = windows[0];
            ShowWindow(handle, IsIconic(handle) ? 9 : 5);
            if (!SetForegroundWindow(handle) && GetForegroundWindow() != handle)
                throw new InvalidOperationException("Windows blocked switching to Scout. Select Scout from the taskbar and try again.");
            return handle;
        }
        finally { foreach (var process in processes) process.Dispose(); }
    }

    private static List<AutomationElement> FindChatButtons(AutomationElement window, string title)
    {
        var deadline = DateTime.UtcNow.AddSeconds(4);
        while (true)
        {
            try
            {
                return ReadChatButtons(window, title);
            }
            catch (Exception exception) when (IsTransientAutomationFailure(exception) && DateTime.UtcNow < deadline)
            {
                Thread.Sleep(100);
            }
        }
    }

    private static bool IsTransientAutomationFailure(Exception exception) =>
        exception is ElementNotAvailableException ||
        exception is COMException { HResult: unchecked((int)0x80040201) };

    private static List<AutomationElement> ReadChatButtons(AutomationElement window, string title)
    {
        var cache = new CacheRequest();
        cache.Add(AutomationElement.NameProperty);
        AutomationElementCollection buttons;
        using (cache.Activate())
            buttons = window.FindAll(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button));
        var result = new List<AutomationElement>();
        foreach (AutomationElement button in buttons)
        {
            var name = button.Cached.Name;
            if (ScoutChatNavigation.MatchesRow(name, title))
                result.Add(button);
        }
        return result;
    }

    private static void ShowSidebar(AutomationElement window)
    {
        var button = Find(window, ControlType.Button, "Show sidebar");
        if (button is not null)
        {
            Invoke(button);
            WaitFor(() => Find(window, ControlType.Edit, "Search chats") ?? Find(window, ControlType.Button, "Search chats"));
        }
        var chats = Find(window, ControlType.Button, "Chats");
        if (chats is not null && chats.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out var pattern))
        {
            var group = (ExpandCollapsePattern)pattern;
            if (group.Current.ExpandCollapseState == ExpandCollapseState.Collapsed)
                group.Expand();
        }
    }

    private static AutomationElement? Find(AutomationElement window, ControlType type, string name) =>
        window.FindFirst(TreeScope.Descendants,
            new AndCondition(new PropertyCondition(AutomationElement.ControlTypeProperty, type),
                new PropertyCondition(AutomationElement.NameProperty, name)));

    private static AutomationElement? WaitFor(Func<AutomationElement?> find)
    {
        var deadline = DateTime.UtcNow.AddSeconds(3);
        do
        {
            var result = find();
            if (result is not null)
                return result;
            Thread.Sleep(100);
        } while (DateTime.UtcNow < deadline);
        return null;
    }

    private static void Invoke(AutomationElement element)
    {
        if (!element.Current.IsEnabled || !element.TryGetCurrentPattern(InvokePattern.Pattern, out var action))
            throw new InvalidOperationException("This Scout navigation control is not available. Select the chat manually.");
        ((InvokePattern)action).Invoke();
    }

    private static InvalidOperationException NotFound() =>
        new("Scout's chat search is unavailable in this version. Select the chat manually in Scout.");

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr window, int command);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr window);
}
