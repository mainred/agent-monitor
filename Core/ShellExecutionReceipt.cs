using System.Text.Json;
using System.Text.RegularExpressions;

namespace AgentSessionMonitor.Core;

internal enum ShellReceiptKind { Running, Completed, Stopped, UnrecognizedRunning }
internal sealed record ShellExecutionReceipt(ShellReceiptKind Kind, string? Id, int? ExitCode = null)
{
    internal static ShellExecutionReceipt? Read(string toolName, JsonElement data)
    {
        var name = toolName.Split('.').Last();
        if (name is not ("powershell" or "read_powershell" or "stop_powershell"))
            return null;
        var properties = data.TryGetProperty("toolTelemetry", out var telemetry) &&
            telemetry.ValueKind == JsonValueKind.Object && telemetry.TryGetProperty("properties", out var found)
            && found.ValueKind == JsonValueKind.Object ? found : default;
        var timedOut = Text(properties, "shell_error_category") == "command_timeout"
            && Text(properties, "is_timeout") == "true";
        var asynchronous = Text(properties, "executionMode") == "async";
        var content = data.TryGetProperty("result", out var result) ? Text(result, "content") : null;
        if (content is null)
            return timedOut || asynchronous ? new(ShellReceiptKind.UnrecognizedRunning, null) : null;

        // Only the tool harness's terminal lifecycle marker is selected. Command output,
        // arguments and results are never retained, nor searched for arbitrary running text.
        var tail = content.AsSpan().TrimEnd();
        var last = tail[(tail.LastIndexOf('\n') + 1)..].Trim();
        if (last.Length > 1024)
            return timedOut || asynchronous ? new(ShellReceiptKind.UnrecognizedRunning, null) : null;
        var lastLine = last.ToString();
        var running = Regex.Match(lastLine,
            @"^<command with shellId: (?<id>[^<>\r\n]{1,128}?) is still running after \d+ seconds\..*>$",
            RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
        if (running.Success && timedOut)
            return new(ShellReceiptKind.Running, running.Groups["id"].Value);
        var completed = Regex.Match(lastLine,
            @"^<shellId: (?<id>[^<>\r\n]{1,128}?) completed with exit code (?<exit>-?\d+)>$",
            RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
        if (completed.Success && int.TryParse(completed.Groups["exit"].Value, out var exit))
            return new(ShellReceiptKind.Completed, completed.Groups["id"].Value, exit);
        var stopped = Regex.Match(lastLine, @"^<command with id: (?<id>[^<>\r\n]{1,128}?) stopped>$",
            RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
        if (name == "stop_powershell" && Text(properties, "shell_status") == "stopped" && stopped.Success)
            return new(ShellReceiptKind.Stopped, stopped.Groups["id"].Value);
        return timedOut || asynchronous ? new(ShellReceiptKind.UnrecognizedRunning, null) : null;
    }

    private static string? Text(JsonElement value, string property) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(property, out var item) &&
        item.ValueKind == JsonValueKind.String ? item.GetString() : null;
}
