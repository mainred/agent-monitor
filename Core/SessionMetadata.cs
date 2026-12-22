using System.Text.Json;

namespace AgentSessionMonitor.Core;

internal sealed record SessionMetadata(string Title, string Client, string WorkingDirectory)
{
    internal static SessionMetadata Read(string path)
    {
        var lines = File.ReadAllLines(path);
        var title = Scalar(lines, "name");
        return new(string.IsNullOrWhiteSpace(title) ? Scalar(lines, "summary") : title,
            Scalar(lines, "client_name"), Scalar(lines, "cwd"));
    }

    private static string Scalar(string[] lines, string key)
    {
        var index = Array.FindIndex(lines, line => line.StartsWith(key + ":", StringComparison.Ordinal));
        if (index < 0)
            return "";
        var value = lines[index][(key.Length + 1)..].Trim();
        if (value is "|" or "|-" or ">" or ">-")
        {
            var parts = lines.Skip(index + 1).TakeWhile(line => line.Length == 0 || char.IsWhiteSpace(line[0]));
            return string.Join(" ", parts.Select(line => line.Trim())).Trim();
        }
        if (value.StartsWith('"') && value.EndsWith('"'))
            return JsonSerializer.Deserialize<string>(value) ?? "";
        if (value.StartsWith('\'') && value.EndsWith('\''))
            return value[1..^1].Replace("''", "'");
        var continuation = lines.Skip(index + 1)
            .TakeWhile(line => line.Length > 0 && char.IsWhiteSpace(line[0]))
            .Select(line => line.Trim());
        return string.Join(" ", new[] { value }.Concat(continuation)).Trim();
    }
}
