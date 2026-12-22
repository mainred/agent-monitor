using System.Text.Json;
using System.Text.Json.Serialization;
using System.Runtime.InteropServices;
using AgentSessionMonitor.Core;

namespace AgentSessionMonitor;

internal static class Program
{
    internal const string AppName = "Agent Session Monitor";
    // Keep the existing taskbar/singleton identity so upgraded and older launchers cannot duplicate the app.
    internal const string AppUserModelId = "AgentMonitor.Desktop";

    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    [STAThread]
    private static int Main(string[] args)
    {
        var unattended = args.Contains("--snapshot-json") || args.Contains("--smoke-test");
        try
        {
            var options = ParseArguments(args);
            if (options.Help)
            {
                const string help = """
                    Agent Session Monitor

                    AgentSessionMonitor.exe [--root <path>] [--vscode-root <path>] [--copilot-root <path>]
                    AgentSessionMonitor.exe [source options] --snapshot-json
                    AgentSessionMonitor.exe [source options] --smoke-test <absolute-output-directory>

                    --root           Isolate a Scout source; other sources require their explicit root options.
                    --vscode-root    Use an alternate VS Code user-data directory containing User.
                    --copilot-root   Use an alternate GitHub Copilot session-state directory.
                    --mini           Start in the floating, always-on-top mini window.
                    --silent         Disable sound playback for this launch; attention events still record.
                    --snapshot-json  Write one metadata snapshot to stdout and exit.
                    --smoke-test     Save agent-session-monitor.png and agent-session-monitor.json,
                                     then exit. Source errors or a 25-second timeout exit 1.
                    --help           Show this help.

                    Monitoring is read-only. Minimizing hides to the notification area.
                    The default source reads Scout's local title index under your Windows account.
                    VS Code and VS Code Insiders saved local chat metadata are included by default.
                    Windows GitHub Copilot desktop and CLI sessions are included from .copilot/session-state.
                    Session history and unread attention alerts are saved locally with Windows user protection.
                    Attention transitions have distinct sounds; mute them in Attention or the tray menu.
                    Closing the dashboard quits; closing the mini window hides it to the tray.
                    Only one interactive monitor is allowed per Windows user/session.
                    Additional launches show the existing view without changing its sources.
                    Help, snapshots and bounded smoke tests run independently.
                    No automatic session switching, startup registration, or outbound notifications.
                    """;
                Console.WriteLine(help);
                if (!Console.IsOutputRedirected)
                    MessageBox.Show(help, AppName, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return 0;
            }

            if (options.SnapshotJson)
            {
                using var monitor = new ChatMonitor(options.RootPath, options.VsCodeRoot, options.CopilotRoot);
                var snapshot = monitor.Poll();
                Console.WriteLine(JsonSerializer.Serialize(snapshot, JsonOptions));
                return string.IsNullOrWhiteSpace(snapshot.Error) && snapshot.TitleWarning is null && snapshot.VsCodeWarning is null
                    && snapshot.CopilotWarning is null
                    && !string.IsNullOrWhiteSpace(snapshot.RootPath) ? 0 : 1;
            }

            using var instance = options.SmokeOutputDirectory is null ? new SingleInstance() : null;
            if (instance is not null && !instance.EnterOrActivate())
                return 0;

            Marshal.ThrowExceptionForHR(SetCurrentProcessExplicitAppUserModelID(AppUserModelId));
            ApplicationConfiguration.Initialize();
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (_, e) =>
            {
                Environment.ExitCode = 1;
                Console.Error.WriteLine(e.Exception);
                if (!unattended)
                    MessageBox.Show(e.Exception.Message, $"{AppName} — unexpected error",
                        MessageBoxButtons.OK, MessageBoxIcon.Error);
                Application.Exit();
            };
            using var form = new MonitorForm(options.RootPath, options.SmokeOutputDirectory, options.VsCodeRoot, options.CopilotRoot, options.Mini, options.Silent);
            if (instance is not null)
                form.Shown += (_, _) => instance.Listen(form.ActivateExistingInstance);
            Application.Run(form);
            return Environment.ExitCode != 0 ? Environment.ExitCode : form.ExitCode;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(exception);
            if (unattended)
                Console.Out.WriteLine(JsonSerializer.Serialize(new { error = exception.Message }, JsonOptions));
            else
                MessageBox.Show(exception.Message, $"{AppName} — unable to start",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }

    private static Options ParseArguments(string[] args)
    {
        string? root = null;
        string? smoke = null;
        string? vsCodeRoot = null;
        string? copilotRoot = null;
        var json = false;
        var help = false;
        var mini = false;
        var silent = false;
        for (var index = 0; index < args.Length; index++)
        {
            switch (args[index])
            {
                case "--root":
                    root = ReadValue(args, ref index);
                    break;
                case "--vscode-root":
                    vsCodeRoot = ReadValue(args, ref index);
                    break;
                case "--copilot-root":
                    copilotRoot = ReadValue(args, ref index);
                    break;
                case "--smoke-test":
                    smoke = ReadValue(args, ref index);
                    if (!Path.IsPathFullyQualified(smoke))
                        throw new ArgumentException("--smoke-test requires an absolute output directory.");
                    break;
                case "--snapshot-json":
                    json = true;
                    break;
                case "--mini":
                    mini = true;
                    break;
                case "--silent":
                    silent = true;
                    break;
                case "--help":
                case "-h":
                    help = true;
                    break;
                default:
                    throw new ArgumentException($"Unknown argument: {args[index]}. Use --help for usage.");
            }
        }
        if (json && smoke is not null)
            throw new ArgumentException("--snapshot-json and --smoke-test cannot be combined.");
        return new Options(root, smoke, vsCodeRoot, copilotRoot, json, help, mini, silent);
    }

    private static string ReadValue(string[] args, ref int index)
    {
        var option = args[index];
        if (++index >= args.Length || string.IsNullOrWhiteSpace(args[index]) || args[index].StartsWith("--"))
            throw new ArgumentException($"{option} requires a value.");
        return args[index];
    }

    private sealed record Options(string? RootPath, string? SmokeOutputDirectory, string? VsCodeRoot,
        string? CopilotRoot, bool SnapshotJson, bool Help, bool Mini, bool Silent);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SetCurrentProcessExplicitAppUserModelID(string appId);
}
