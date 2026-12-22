using System.Drawing;
using AgentSessionMonitor;
using AgentSessionMonitor.Core;

internal static class StatusPaletteTests
{
    internal static void Run(Action<string, Action> test)
    {
        test("status palette gives every state a distinct row color, including selection", () =>
        {
            var colors = Enum.GetValues<ChatStatus>().Select(StatusPalette.For).ToArray();
            if (colors.Select(color => color.Background).Distinct().Count() != colors.Length ||
                colors.Select(color => color.SelectedBackground).Distinct().Count() != colors.Length)
                throw new InvalidOperationException("Status colors must remain distinct when selected or unselected.");
            foreach (var color in colors)
            {
                if (color.Background == color.SelectedBackground)
                    throw new InvalidOperationException("Selection must be distinguishable from the normal row.");
                if (Contrast(color.Foreground, color.Background) < 4.5 ||
                    Contrast(color.Foreground, color.SelectedBackground) < 4.5)
                    throw new InvalidOperationException("Status text must meet 4.5:1 contrast on both row backgrounds.");
            }
        });
    }

    private static double Contrast(Color foreground, Color background)
    {
        static double Linear(byte channel)
        {
            var value = channel / 255d;
            return value <= .04045 ? value / 12.92 : Math.Pow((value + .055) / 1.055, 2.4);
        }
        static double Luminance(Color color) => .2126 * Linear(color.R) + .7152 * Linear(color.G) + .0722 * Linear(color.B);
        var first = Luminance(foreground);
        var second = Luminance(background);
        return (Math.Max(first, second) + .05) / (Math.Min(first, second) + .05);
    }
}
