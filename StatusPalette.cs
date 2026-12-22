using System.Drawing;
using AgentSessionMonitor.Core;

namespace AgentSessionMonitor;

internal readonly record struct StatusAppearance(Color Foreground, Color Background, Color SelectedBackground);

internal static class StatusPalette
{
    internal const string Legend = "Blue: running; cyan: tools; amber: approval; purple: input; slate: quiet; green: completed/idle; red: error; gray: stopped/unknown.";

    internal static StatusAppearance For(ChatStatus status) => status switch
    {
        ChatStatus.Running => new(Color.FromArgb(147, 197, 253), Color.FromArgb(20, 42, 69), Color.FromArgb(29, 58, 91)),
        ChatStatus.UsingTools => new(Color.FromArgb(103, 232, 249), Color.FromArgb(13, 47, 57), Color.FromArgb(20, 67, 79)),
        ChatStatus.WaitingForApproval => new(Color.FromArgb(255, 211, 128), Color.FromArgb(57, 43, 20), Color.FromArgb(79, 58, 28)),
        ChatStatus.WaitingForInput => new(Color.FromArgb(216, 180, 254), Color.FromArgb(44, 30, 61), Color.FromArgb(62, 42, 83)),
        ChatStatus.Quiet => new(Color.FromArgb(180, 194, 218), Color.FromArgb(35, 42, 55), Color.FromArgb(49, 59, 76)),
        ChatStatus.Idle => new(Color.FromArgb(134, 239, 172), Color.FromArgb(18, 48, 34), Color.FromArgb(25, 68, 46)),
        ChatStatus.Error => new(Color.FromArgb(253, 164, 175), Color.FromArgb(60, 27, 38), Color.FromArgb(81, 37, 49)),
        ChatStatus.Stopped => new(Color.FromArgb(203, 213, 225), Color.FromArgb(36, 40, 46), Color.FromArgb(53, 59, 67)),
        _ => new(Color.FromArgb(174, 184, 199), Color.FromArgb(29, 32, 38), Color.FromArgb(43, 48, 56))
    };
}
