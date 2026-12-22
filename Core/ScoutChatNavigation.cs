using System.Text.RegularExpressions;

namespace AgentSessionMonitor.Core;

public static class ScoutChatNavigation
{
    public static bool MatchesRow(string accessibleName, string title)
    {
        if (string.IsNullOrWhiteSpace(title))
            return false;
        var name = accessibleName.StartsWith("Pinned: ", StringComparison.Ordinal)
            ? accessibleName["Pinned: ".Length..] : accessibleName;
        if (!name.StartsWith(title, StringComparison.Ordinal))
            return false;
        var suffix = name[title.Length..];
        // Older Scout versions add last-activity text; newer versions omit it. Match only
        // known metadata suffixes, never an arbitrary title prefix or another chat's text.
        return Regex.IsMatch(suffix,
            @"^(?: (?:\d+(?:s|m|h|d|w|mo|y) ago|Just now|Yesterday|\d{1,2}/\d{1,2}/\d{4}))?(?: Automation run)? More actions$",
            RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    }
}
