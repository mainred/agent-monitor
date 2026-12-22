using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace AgentSessionMonitor;

internal sealed class SingleInstance : NativeWindow, IDisposable
{
    private readonly Mutex mutex;
    private readonly string windowName;
    private readonly uint activationMessage;
    private bool ownsMutex;
    private Func<bool>? activate;
    private bool disposed;

    internal SingleInstance()
    {
        using var account = WindowsIdentity.GetCurrent();
        var user = account.User?.Value
            ?? throw new InvalidOperationException("The current Windows user could not be identified.");
        using var process = Process.GetCurrentProcess();
        var identity = $"{Program.AppUserModelId}.{user}.{process.SessionId}";
        windowName = identity + ".Activation";
        mutex = new Mutex(false, @"Local\" + identity + ".Instance");
        activationMessage = RegisterWindowMessage(windowName);
        if (activationMessage == 0)
        {
            mutex.Dispose();
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not register Agent Session Monitor activation.");
        }
    }

    internal bool EnterOrActivate()
    {
        var deadline = Stopwatch.StartNew();
        do
        {
            try
            {
                ownsMutex = mutex.WaitOne(0);
            }
            catch (AbandonedMutexException)
            {
                ownsMutex = true;
            }
            if (ownsMutex)
                return true;

            var window = FindWindowEx(new IntPtr(-3), IntPtr.Zero, null, windowName);
            if (window != IntPtr.Zero)
            {
                GetWindowThreadProcessId(window, out var owner);
                // A launch from the taskbar can grant its foreground permission to the existing UI.
                AllowSetForegroundWindow(owner);
                var delivered = SendMessageTimeout(window, activationMessage, IntPtr.Zero, IntPtr.Zero,
                    2, 1000, out var result);
                if (delivered != IntPtr.Zero && result == new IntPtr(1))
                    return false;
                if (delivered == IntPtr.Zero && Marshal.GetLastWin32Error() == 5)
                    throw new Win32Exception(5, "Agent Session Monitor is already running with different permissions. Open that instance instead.");
            }
            // The first instance may still be starting, or shutting down. Never bypass its mutex.
            Thread.Sleep(100);
        } while (deadline.Elapsed < TimeSpan.FromSeconds(15));

        throw new TimeoutException("Agent Session Monitor is already running but did not respond. No second monitor was started.");
    }

    internal void Listen(Func<bool> activation)
    {
        if (!ownsMutex || disposed || Handle != IntPtr.Zero)
            throw new InvalidOperationException("Only the primary Agent Session Monitor can listen for activation.");
        activate = activation;
        CreateHandle(new CreateParams { Caption = windowName, Parent = new IntPtr(-3) });
    }

    protected override void WndProc(ref Message message)
    {
        if (message.Msg == activationMessage)
        {
            message.Result = activate?.Invoke() == true ? new IntPtr(1) : IntPtr.Zero;
            return;
        }
        base.WndProc(ref message);
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        activate = null;
        if (Handle != IntPtr.Zero)
            DestroyHandle();
        if (ownsMutex)
        {
            mutex.ReleaseMutex();
            ownsMutex = false;
        }
        mutex.Dispose();
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint RegisterWindowMessage(string message);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string? className, string windowName);
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(uint processId);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SendMessageTimeout(IntPtr window, uint message, IntPtr wParam, IntPtr lParam,
        uint flags, uint timeout, out IntPtr result);
}
