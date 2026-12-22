<#
.SYNOPSIS
Captures the real Agent Session Monitor UI using isolated, fictional sessions.
.DESCRIPTION
Run on an unlocked Windows desktop after building the release executable and
quitting every interactive monitor. Scout itself must already be running: its
process-presence check is part of the real Scout status calculation. No Scout,
Copilot or VS Code session is opened, and no default source or AppState is used.

The fixture has eight sessions, including a saved VS Code completion. An observed
running baseline precedes four unread attention transitions. Removing one observed
journal produces a stale mini/history row, not a fabricated completion. Dashboard
shows seven current sessions; mini/history retain eight; Attention contains four.
The --silent diagnostic warning is intentional. Timestamps, DPI and application
process-presence indicators reflect this run, so output is not byte-identical.

Only the fixture HWND is rendered with PrintWindow, never the desktop. Native
window sizes are dashboard/history 1920x1100, mini 760x650 and attention 1320x720,
in physical pixels at the window's existing position/DPI. Each PNG uses that same
canvas size, fitting the unmodified capture above a caption without cropping.
Overview fits the four real captures into a labeled 2000x1460, 2x2 layout.

Existing output is refused unless -Force is supplied. Only overview.png,
mini-window.png, dashboard.png, session-history.png and attention-alerts.png can
be overwritten. Review the resulting images for privacy before publishing them.
.EXAMPLE
.\Tests\Capture-Screenshots.ps1
.EXAMPLE
.\Tests\Capture-Screenshots.ps1 -Executable .\publish\AgentSessionMonitor.exe -Version 1.1.0 -Force
#>
[CmdletBinding()]
param(
    [string]$Executable,
    [string]$OutputDirectory,
    [ValidatePattern('^\d+\.\d+\.\d+(?:-[A-Za-z0-9.-]+)?$')]
    [string]$Version = '1.1.0',
    [switch]$Force
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if (-not $PSBoundParameters.ContainsKey('Executable')) {
    $Executable = Join-Path $PSScriptRoot '..\publish\AgentSessionMonitor.exe'
}
if (-not $PSBoundParameters.ContainsKey('OutputDirectory')) {
    $OutputDirectory = Join-Path $PSScriptRoot '..\docs\screenshots'
}
if ($env:OS -ne 'Windows_NT') { throw 'Capture requires an interactive Windows desktop.' }
$Executable = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Executable)
$OutputDirectory = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
$names = @('overview.png', 'mini-window.png', 'dashboard.png', 'session-history.png', 'attention-alerts.png')
$caption = "Agent Session Monitor $Version | Fictional demo sessions - no personal data"

function Assert-MonitorStopped {
    $account = [Security.Principal.WindowsIdentity]::GetCurrent()
    try {
        $name = 'Local\AgentMonitor.Desktop.{0}.{1}.Instance' -f $account.User.Value,
            [Diagnostics.Process]::GetCurrentProcess().SessionId
    }
    finally { $account.Dispose() }
    $existing = $null
    try {
        if ([Threading.Mutex]::TryOpenExisting($name, [ref]$existing)) {
            throw 'quit monitor before capture: an Agent Session Monitor instance is already running.'
        }
    }
    catch [UnauthorizedAccessException] {
        throw 'quit monitor before capture: the existing monitor singleton cannot be inspected.'
    }
    finally { if ($null -ne $existing) { $existing.Dispose() } }
}

function Test-OutputLink($item) {
    # OneDrive placeholders also have ReparsePoint set; inspect actual link metadata instead.
    $linkType = $item.PSObject.Properties['LinkType']
    if ($null -ne $linkType -and $linkType.Value -in @('SymbolicLink', 'Junction', 'HardLink')) { return $true }
    $target = $item.PSObject.Properties['Target']
    if ($null -ne $target) {
        foreach ($value in $target.Value) {
            if (-not [string]::IsNullOrWhiteSpace([string]$value)) { return $true }
        }
    }
    return $false
}

function Assert-OutputTargets {
    if (Test-Path -LiteralPath $OutputDirectory) {
        $directory = Get-Item -LiteralPath $OutputDirectory
        if (-not $directory.PSIsContainer -or (Test-OutputLink $directory)) {
            throw 'OutputDirectory must be a regular directory, not a file or directory link.'
        }
    }
    foreach ($name in $names) {
        $path = Join-Path $OutputDirectory $name
        if (Test-Path -LiteralPath $path) {
            $item = Get-Item -LiteralPath $path
            if ($item.PSIsContainer -or (Test-OutputLink $item)) {
                throw "Refusing a non-regular output target: $name"
            }
            if (-not $Force) { throw "Output already exists: $name. Use -Force to overwrite only the five known PNGs." }
        }
    }
}

Assert-MonitorStopped
Assert-OutputTargets
if (-not [IO.File]::Exists($Executable)) { throw 'Release executable not found. Build it before capture.' }
$scoutProcesses = @([Diagnostics.Process]::GetProcessesByName('scout'))
try {
    if (-not @($scoutProcesses | Where-Object { -not $_.HasExited }).Count) {
        throw 'Scout must already be running for fictional Scout sessions to report Running. No source sessions will be read.'
    }
}
finally { foreach ($item in $scoutProcesses) { $item.Dispose() } }

Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing
if ($null -eq ('DemoCapture.Native' -as [type])) {
    $references = @('System', 'System.Core', 'System.Drawing')
    if ($PSVersionTable.PSEdition -eq 'Core') {
        # Explicit references replace PowerShell 7's defaults; retain its reference assemblies.
        $referenceDirectory = Join-Path $PSHOME 'ref'
        if (-not [IO.Directory]::Exists($referenceDirectory)) { throw 'PowerShell reference assemblies are unavailable; use Windows PowerShell 5.1.' }
        $references = @([IO.Directory]::GetFiles($referenceDirectory, '*.dll')) +
            @([Drawing.Bitmap].Assembly.Location)
    }
    Add-Type -ReferencedAssemblies $references -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;

namespace DemoCapture {
    public static class Native {
        [StructLayout(LayoutKind.Sequential)]
        public struct Rect { public int Left, Top, Right, Bottom; }
        private delegate bool EnumWindow(IntPtr window, IntPtr parameter);
        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindow callback, IntPtr parameter);
        [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr parent, EnumWindow callback, IntPtr parameter);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr window, StringBuilder text, int length);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out Rect rect);
        [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr window);
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);
        [DllImport("user32.dll")] private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool PrintWindow(IntPtr window, IntPtr dc, uint flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr SendMessageTimeout(IntPtr window, uint message, IntPtr w, StringBuilder text,
            uint flags, uint timeout, out IntPtr result);
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool PostMessage(IntPtr window, uint message, IntPtr w, IntPtr l);
        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_open_v2([MarshalAs(UnmanagedType.LPUTF8Str)] string path, out IntPtr database, int flags, IntPtr vfs);
        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_exec(IntPtr database, [MarshalAs(UnmanagedType.LPUTF8Str)] string sql,
            IntPtr callback, IntPtr data, IntPtr error);
        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int sqlite3_close_v2(IntPtr database);

        private static void Owns(IntPtr window, int pid) {
            uint actual;
            if (window == IntPtr.Zero || GetWindowThreadProcessId(window, out actual) == 0 || actual != (uint)pid)
                throw new InvalidOperationException("Window does not belong to the fixture process.");
        }
        private static Rect Bounds(IntPtr window) {
            Rect rect;
            if (!GetWindowRect(window, out rect)) throw new InvalidOperationException("Cannot read fixture window bounds.");
            return rect;
        }
        private static IntPtr DpiContext() {
            IntPtr previous = SetThreadDpiAwarenessContext(new IntPtr(-4));
            if (previous == IntPtr.Zero) throw new InvalidOperationException("Per-monitor DPI awareness is unavailable.");
            return previous;
        }
        public static void Resize(IntPtr window, int pid, int width, int height) {
            Owns(window, pid);
            IntPtr previous = DpiContext();
            try {
                if (!IsWindowVisible(window) || IsIconic(window)) throw new InvalidOperationException("Fixture window is not visible.");
                Rect before = Bounds(window);
                uint dpi = GetDpiForWindow(window);
                IntPtr monitor = MonitorFromWindow(window, 2);
                // Preserve both position and z-order; do not force the window onto a different monitor.
                if (dpi == 0 || !SetWindowPos(window, IntPtr.Zero, before.Left, before.Top, width, height, 0x14))
                    throw new InvalidOperationException("Cannot resize fixture window.");
                Rect after = Bounds(window);
                if (before.Left != after.Left || before.Top != after.Top || after.Right - after.Left != width ||
                    after.Bottom - after.Top != height || GetDpiForWindow(window) != dpi || MonitorFromWindow(window, 2) != monitor)
                    throw new InvalidOperationException("Requested size cannot be kept at the current position/DPI. Capture aborted.");
            }
            finally { SetThreadDpiAwarenessContext(previous); }
        }
        public static string Text(IntPtr window, int pid) {
            Owns(window, pid);
            var text = new StringBuilder(32768);
            IntPtr result;
            if (SendMessageTimeout(window, 0x000D, new IntPtr(text.Capacity), text, 0x22, 1000, out result) == IntPtr.Zero)
                throw new TimeoutException("Fixture text inspection timed out.");
            if (result.ToInt64() >= text.Capacity - 1) throw new InvalidOperationException("Fixture text exceeded the privacy inspection limit.");
            return text.ToString();
        }
        public static string[] VisibleText(IntPtr window, int pid) {
            Owns(window, pid);
            var handles = new List<IntPtr> { window };
            EnumChildWindows(window, delegate(IntPtr child, IntPtr unused) {
                if (IsWindowVisible(child)) handles.Add(child);
                return true;
            }, IntPtr.Zero);
            var texts = new List<string>();
            foreach (IntPtr handle in handles) texts.Add(Text(handle, pid));
            return texts.ToArray();
        }
        public static bool CloseParent(int pid) {
            IntPtr parent = IntPtr.Zero;
            EnumWindows(delegate(IntPtr window, IntPtr unused) {
                uint actual;
                GetWindowThreadProcessId(window, out actual);
                if (actual != (uint)pid) return true;
                var text = new StringBuilder(256);
                GetWindowText(window, text, text.Capacity);
                string caption = text.ToString();
                if (caption == "Agent Session Monitor" || caption == "Agent Session Monitor \u2014 Session history") {
                    parent = window;
                    return false;
                }
                return true;
            }, IntPtr.Zero);
            if (parent == IntPtr.Zero) return false;
            Owns(parent, pid);
            return PostMessage(parent, 0x0010, IntPtr.Zero, IntPtr.Zero);
        }
        public static void CreateIndex(string path, string json) {
            IntPtr db = IntPtr.Zero;
            try {
                if (sqlite3_open_v2(path, out db, 6, IntPtr.Zero) != 0)
                    throw new IOException("Cannot create the fictional VS Code SQLite index.");
                string sql = "PRAGMA journal_mode=DELETE; CREATE TABLE ItemTable (key TEXT UNIQUE, value BLOB); " +
                    "INSERT INTO ItemTable VALUES ('chat.ChatSessionStore.index','" + json.Replace("'", "''") + "');";
                if (sqlite3_exec(db, sql, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero) != 0)
                    throw new IOException("Cannot write the fictional VS Code SQLite index.");
            }
            finally {
                if (db != IntPtr.Zero && sqlite3_close_v2(db) != 0)
                    throw new IOException("Cannot close the fictional VS Code SQLite index.");
            }
        }
        private static byte[] Png(Bitmap bitmap) {
            using (var stream = new MemoryStream()) {
                bitmap.Save(stream, ImageFormat.Png);
                return stream.ToArray();
            }
        }
        public static byte[] Capture(IntPtr window, int pid, int width, int height) {
            // A hung PrintWindow cannot indefinitely block the script or produce an output file.
            Task<byte[]> task = Task.Run(() => {
                Owns(window, pid);
                IntPtr previous = DpiContext();
                try {
                    Rect rect = Bounds(window);
                    if (!IsWindowVisible(window) || IsIconic(window) || rect.Right - rect.Left != width || rect.Bottom - rect.Top != height)
                        throw new InvalidOperationException("Fixture window bounds changed before capture.");
                    using (var bitmap = new Bitmap(width, height, PixelFormat.Format24bppRgb)) {
                        using (Graphics graphics = Graphics.FromImage(bitmap)) {
                            graphics.Clear(Color.FromArgb(13, 23, 38));
                            IntPtr dc = graphics.GetHdc();
                            try {
                                if (!PrintWindow(window, dc, 2))
                                    throw new InvalidOperationException("PrintWindow failed; desktop capture is never used as a fallback.");
                            }
                            finally { graphics.ReleaseHdc(dc); }
                        }
                        var colors = new HashSet<int>();
                        for (int y = height / 5; y < height * 4 / 5; y += 11)
                            for (int x = width / 10; x < width * 9 / 10; x += 13)
                                colors.Add(bitmap.GetPixel(x, y).ToArgb());
                        if (colors.Count < 8) throw new InvalidOperationException("PrintWindow returned an apparently blank image.");
                        return Png(bitmap);
                    }
                }
                finally { SetThreadDpiAwarenessContext(previous); }
            });
            if (!task.Wait(10000)) throw new TimeoutException("PrintWindow exceeded ten seconds; fixture will be stopped.");
            return task.GetAwaiter().GetResult();
        }
        private static void Fit(Graphics graphics, byte[] png, Rectangle area) {
            using (var stream = new MemoryStream(png))
            using (var image = Image.FromStream(stream)) {
                double scale = Math.Min((double)area.Width / image.Width, (double)area.Height / image.Height);
                int width = Math.Max(1, (int)Math.Round(image.Width * scale));
                int height = Math.Max(1, (int)Math.Round(image.Height * scale));
                graphics.DrawImage(image, new Rectangle(area.X + (area.Width - width) / 2,
                    area.Y + (area.Height - height) / 2, width, height));
            }
        }
        private static void Label(Graphics graphics, string text, Rectangle area, float size) {
            using (var font = new Font("Segoe UI", size, FontStyle.Regular, GraphicsUnit.Pixel))
            using (var brush = new SolidBrush(Color.FromArgb(229, 239, 248)))
            using (var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center }) {
                graphics.DrawString(text, font, brush, area, format);
            }
        }
        public static byte[] Captioned(byte[] png, int width, int height, string caption) {
            using (var bitmap = new Bitmap(width, height, PixelFormat.Format24bppRgb))
            using (var graphics = Graphics.FromImage(bitmap)) {
                graphics.Clear(Color.FromArgb(13, 23, 38));
                graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                Fit(graphics, png, new Rectangle(0, 0, width, height - 48));
                Label(graphics, caption, new Rectangle(8, height - 48, width - 16, 48), 16);
                return Png(bitmap);
            }
        }
        public static byte[] Overview(byte[][] pngs, string caption) {
            if (pngs.Length != 4) throw new ArgumentException("Overview requires exactly four real captures.");
            string[] labels = { "Dashboard", "Mini window", "Session history", "Attention alerts" };
            using (var bitmap = new Bitmap(2000, 1460, PixelFormat.Format24bppRgb))
            using (var graphics = Graphics.FromImage(bitmap)) {
                graphics.Clear(Color.FromArgb(13, 23, 38));
                graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                for (int i = 0; i < 4; i++) {
                    int x = 24 + (i % 2) * 988;
                    int y = 16 + (i / 2) * 692;
                    Label(graphics, labels[i], new Rectangle(x, y, 964, 40), 24);
                    Fit(graphics, pngs[i], new Rectangle(x, y + 44, 964, 628));
                }
                Label(graphics, caption, new Rectangle(24, 1408, 1952, 44), 22);
                return Png(bitmap);
            }
        }
    }
}
'@
}

$fixture = Join-Path ([IO.Path]::GetTempPath()) ('AgentSessionMonitor-capture-' + [guid]::NewGuid().ToString('N'))
$scout = Join-Path $fixture 'scout'
$vscode = Join-Path $fixture 'vscode'
$copilot = Join-Path $fixture 'copilot'
$scope = $scout.ToUpperInvariant() + "`0" + $vscode.ToUpperInvariant() + "`0" + $copilot.ToUpperInvariant()
$sha = [Security.Cryptography.SHA256]::Create()
try { $hash = [BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($scope))).Replace('-', '') }
finally { $sha.Dispose() }
$stateDirectory = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'AgentSessionMonitor'
$stateFiles = @((Join-Path $stateDirectory "history-$hash.dat"), (Join-Path $stateDirectory "attention-$hash.dat"))
$ownedFiles = New-Object 'System.Collections.Generic.List[string]'
$ownedDirectories = New-Object 'System.Collections.Generic.List[string]'
$utf8 = New-Object Text.UTF8Encoding($false)
$process = $null
$ownsState = $false
$raw = @{}
$images = @{}
$rowDiagnostic = ''
$runClock = [Diagnostics.Stopwatch]::StartNew()
$sessions = @(
    @{ Title='Review API changes'; Source='Scout'; Root=$scout; State='Running'; Id='10000000-0000-4000-8000-000000000001' },
    @{ Title='Deploy preview'; Source='GitHub Copilot'; Root=$copilot; State='Approval'; Id='10000000-0000-4000-8000-000000000002' },
    @{ Title='Clarify API contract'; Source='Scout'; Root=$scout; State='Waiting for input'; Id='10000000-0000-4000-8000-000000000003' },
    @{ Title='Run regression tests'; Source='GitHub Copilot'; Root=$copilot; State='Using tools'; Id='10000000-0000-4000-8000-000000000004' },
    @{ Title='Write release notes'; Source='Scout'; Root=$scout; State='Completed'; Id='10000000-0000-4000-8000-000000000005' },
    @{ Title='Build desktop package'; Source='GitHub Copilot'; Root=$copilot; State='Error'; Id='10000000-0000-4000-8000-000000000006' },
    @{ Title='Index repository'; Source='GitHub Copilot'; Root=$copilot; State='Stale'; Id='10000000-0000-4000-8000-000000000007' },
    @{ Title='Refactor checkout flow'; Source='VS Code'; Root=$vscode; State='Completed'; Id='10000000-0000-4000-8000-000000000008' }
)
$byTitle = @{}
foreach ($session in $sessions) { $byTitle[$session.Title] = $session }
$reasons = @{
    'Deploy preview'='Needs approval'; 'Clarify API contract'='Needs your input'
    'Write release notes'='Completed'; 'Build desktop package'='Failed'
}

function New-OwnedDirectory([string]$path) {
    if ($path -ne $fixture -and -not $path.StartsWith($fixture + '\', [StringComparison]::OrdinalIgnoreCase)) {
        throw 'Refusing to create a fixture directory outside the owned temporary root.'
    }
    if ($ownedDirectories.Contains($path)) { return }
    if ([IO.Directory]::Exists($path) -or [IO.File]::Exists($path)) { throw 'Fixture path already exists; nothing will be replaced.' }
    if ($path -ne $fixture) { New-OwnedDirectory ([IO.Path]::GetDirectoryName($path)) }
    [IO.Directory]::CreateDirectory($path) | Out-Null
    $ownedDirectories.Add($path)
}

function Write-OwnedFile([string]$path, [string]$text) {
    if (-not $ownedDirectories.Contains([IO.Path]::GetDirectoryName($path))) { throw 'File parent is not an owned fixture directory.' }
    $stream = [IO.File]::Open($path, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::Read)
    $ownedFiles.Add($path)
    try { $bytes = $utf8.GetBytes($text); $stream.Write($bytes, 0, $bytes.Length) }
    finally { $stream.Dispose() }
}

function Event-Line([string]$type, $data = @{}, [DateTimeOffset]$time = [DateTimeOffset]::UtcNow) {
    return (@{ type=$type; timestamp=$time.ToString('o'); data=$data } | ConvertTo-Json -Compress -Depth 10) + "`n"
}

function Emit([string]$title, [string]$type, $data = @{}) {
    $path = Join-Path (Join-Path $byTitle[$title].Root $byTitle[$title].Id) 'events.jsonl'
    if (-not $ownedFiles.Contains($path)) { throw 'Journal is not owned by this capture.' }
    [IO.File]::AppendAllText($path, (Event-Line $type $data), $utf8)
}

function Wait-Until([scriptblock]$condition, [string]$message) {
    $script:rowDiagnostic = ''
    $deadline = [DateTime]::UtcNow.AddSeconds(20)
    do {
        if ($runClock.Elapsed.TotalSeconds -gt 140) { throw 'Capture exceeded its 140-second fixture/UI deadline.' }
        if ($null -ne $process -and $process.HasExited) {
            throw 'Fixture monitor exited unexpectedly; quit monitor before capture and check the release executable.'
        }
        try { if (& $condition) { return } }
        catch [Windows.Automation.ElementNotAvailableException] { }
        Start-Sleep -Milliseconds 150
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Timed out waiting for $message. No screenshots will be published.`n$script:rowDiagnostic"
}

function Find-Control($window, [string]$name) {
    return $window.FindFirst([Windows.Automation.TreeScope]::Descendants,
        (New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::NameProperty, $name)))
}

function Find-View([string]$childName) {
    $condition = New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::ProcessIdProperty, $process.Id)
    foreach ($window in [Windows.Automation.AutomationElement]::RootElement.FindAll([Windows.Automation.TreeScope]::Children, $condition)) {
        if (-not $window.Current.IsOffscreen -and $null -ne (Find-Control $window $childName)) { return $window }
    }
    return $null
}

function Invoke-Control($window, [string]$name) {
    $control = Find-Control $window $name
    if ($null -eq $control -or -not $control.Current.IsEnabled) { throw "Fixture control unavailable: $name" }
    $control.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
}

function Read-Rows($window, [string]$name, [string[]]$columnNames) {
    $element = Find-Control $window $name
    if ($null -eq $element) { throw "Fixture grid unavailable: $name" }
    $grid = $element.GetCurrentPattern([Windows.Automation.GridPattern]::Pattern)
    if ($grid.Current.RowCount -gt 8) { throw 'Unexpected row count; refusing to inspect or capture non-fixture data.' }
    if ($grid.Current.ColumnCount -ne $columnNames.Count) { throw 'Unexpected UI grid column count; capture stopped.' }
    for ($row = 0; $row -lt $grid.Current.RowCount; $row++) {
        $cells = @{}
        for ($column = 0; $column -lt $grid.Current.ColumnCount; $column++) {
            $cell = $grid.GetItem($row, $column)
            $headers = $cell.GetCurrentPattern([Windows.Automation.TableItemPattern]::Pattern).Current.GetColumnHeaderItems()
            if ($headers.Count -ne 1 -or $headers[0].Current.Name -cnotin $columnNames) {
                throw 'Unexpected UI column header; capture stopped.'
            }
            $header = $headers[0].Current.Name
            if ($cells.ContainsKey($header)) { throw 'Duplicate UI column header; capture stopped.' }
            $cells[$header] = $cell.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value
        }
        # GridPattern uses display order, which differs from the dashboard's backing column indices.
        $values = @($columnNames | ForEach-Object { $cells[$_] })
        [pscustomobject]@{ Values=$values }
    }
}

function Test-Rows($window, [ValidateSet('Mini','Dashboard','History','Attention')] [string]$view,
    [switch]$Baseline, [switch]$BeforeDelete) {
    $gridName = if ($view -eq 'Mini') { 'Mini agent sessions' } elseif ($view -eq 'Attention') { 'Attention events' } else { 'Monitored chats' }
    $columnNames = switch ($view) {
        'Mini' { @('Source', 'Session', 'Status') }
        'Dashboard' { @('Status', 'Chat title', 'Activity', 'Model', 'Updated', 'Source') }
        'History' { @('Outcome', 'Chat title', 'Started', 'Ended', 'Record', 'Source') }
        'Attention' { @('Read', 'Session', 'Reason', 'Time', 'Source') }
    }
    $rows = @(Read-Rows $window $gridName $columnNames)
    $wantedCount = if ($view -eq 'Attention') { if ($Baseline) { 0 } else { 4 } } elseif ($view -eq 'Dashboard') { 7 } else { 8 }
    $seen = @{}
    $diagnostic = @("$view rows: expected $wantedCount; actual $($rows.Count).")
    $safeStates = @('Running', 'Approval', 'Waiting for approval', 'Waiting for input', 'Using tools',
        'Completed', 'Idle', 'Error', 'Failed', 'Stale', 'Quiet', 'Stopped', 'Unknown',
        ('Running ' + [char]0x00B7 + ' stale'))
    $ready = $rows.Count -eq $wantedCount
    foreach ($row in $rows) {
        $values = $row.Values
        $columns = if ($view -eq 'Mini') { 3 } elseif ($view -eq 'Attention') { 5 } else { 6 }
        if ($values.Count -ne $columns) { throw 'Unexpected UI grid schema; capture stopped.' }
        $title = $values[1]
        if (-not $byTitle.ContainsKey($title)) {
            throw "Unexpected session title in $view; capture stopped without exposing row contents."
        }
        # A live grid may reorder between UIA cell reads. Reject that sample, then poll again.
        if ($seen.ContainsKey($title)) { $ready = $false; $diagnostic += "$title | duplicate row during UI refresh" }
        $seen[$title] = $true
        $sourceIndex = if ($view -eq 'Mini') { 0 } elseif ($view -eq 'Attention') { 4 } else { 5 }
        if ($values[$sourceIndex] -cnotin @('Scout', 'GitHub Copilot', 'VS Code')) {
            throw "Unexpected source in $view; capture stopped without exposing cell contents."
        }
        if ($values[$sourceIndex] -cne $byTitle[$title].Source) {
            $ready = $false
            $diagnostic += "$title | expected source $($byTitle[$title].Source); actual $($values[$sourceIndex])"
        }
        if ($view -eq 'Attention') {
            if (-not $reasons.ContainsKey($title)) { throw 'Unexpected attention event; capture stopped.' }
            $actualReason = if ($values[2] -cin $reasons.Values) { $values[2] } else { '(unexpected reason)' }
            $actualRead = if ($values[0] -cin @('NEW', 'Seen')) { $values[0] } else { '(unexpected read state)' }
            $diagnostic += "$title | expected NEW / $($reasons[$title]); actual $actualRead / $actualReason"
            $ready = $ready -and $values[0] -ceq 'NEW' -and $values[2] -ceq $reasons[$title]
            continue
        }
        $state = $byTitle[$title].State
        if ($Baseline -and $byTitle[$title].Source -ne 'VS Code') { $state = 'Running' }
        if ($BeforeDelete -and $title -eq 'Index repository') { $state = 'Running' }
        if ($view -eq 'Dashboard' -and $title -eq 'Index repository') { $ready = $false }
        if ($view -eq 'Mini' -and $state -eq 'Approval') { $state = 'Waiting for approval' }
        if ($view -eq 'Mini' -and $state -eq 'Stale') { $state = 'Running ' + [char]0x00B7 + ' stale' }
        if ($view -eq 'Dashboard' -and $state -eq 'Completed') { $state = 'Idle' }
        if ($view -eq 'History' -and $state -eq 'Error') { $state = 'Failed' }
        $stateIndex = if ($view -eq 'Mini') { 2 } else { 0 }
        $actualState = if ($values[$stateIndex] -cin $safeStates) { $values[$stateIndex] } else { '(unexpected state)' }
        $diagnostic += "$title | expected $state; actual $actualState"
        $ready = $ready -and $values[$stateIndex] -ceq $state
        if ($view -eq 'History') {
            $record = if ($byTitle[$title].Source -eq 'VS Code') { 'Last saved' } else { 'Observed' }
            $ready = $ready -and $values[4] -ceq $record -and $values[2] -cne 'Not observed'
            $terminal = $byTitle[$title].State -in @('Completed', 'Error')
            $ready = $ready -and (($values[3] -cne 'Not observed') -eq $terminal)
        }
    }
    $script:rowDiagnostic = $diagnostic -join "`n"
    return $ready
}

function Assert-PrivateText([string]$text) {
    if ([string]::IsNullOrWhiteSpace($text)) { return }
    foreach ($privateValue in @($env:USERNAME, $env:USERPROFILE, $fixture)) {
        if (-not [string]::IsNullOrWhiteSpace($privateValue) -and
            $text.IndexOf($privateValue, [StringComparison]::OrdinalIgnoreCase) -ge 0) {
            throw 'Privacy validation rejected account or physical fixture-path text. No image will be published.'
        }
    }
    if ($text -match '(?i)[A-Z]:\\Users\\|[A-Z0-9._%+-]+@[A-Z0-9.-]+\.[A-Z]{2,}|Bearer\s+\S+|gh[pousr]_[A-Za-z0-9]+') {
        throw 'Privacy validation rejected potentially personal or credential-like text. No image will be published.'
    }
}

function Assert-View($window, [string]$view) {
    if (-not (Test-Rows $window $view)) { throw "Unexpected fixture rows in $view; capture stopped." }
    if ($view -eq 'Mini' -and $window.Current.Name -cne 'Agent Session Monitor mini window') {
        throw 'The mini window does not have the renamed accessibility identity.'
    }
    $visibleText = @([DemoCapture.Native]::VisibleText([IntPtr]$window.Current.NativeWindowHandle, $process.Id))
    foreach ($text in $visibleText) {
        Assert-PrivateText $text
    }
    $elements = $window.FindAll([Windows.Automation.TreeScope]::Descendants, [Windows.Automation.Condition]::TrueCondition)
    foreach ($element in $elements) {
        if ($element.Current.IsOffscreen) { continue }
        Assert-PrivateText $element.Current.Name
        $value = $null
        if ($element.TryGetCurrentPattern([Windows.Automation.ValuePattern]::Pattern, [ref]$value)) {
            Assert-PrivateText $value.Current.Value
        }
    }
    foreach ($warningName in @('Source error', 'Mini source warnings')) {
        $warning = Find-Control $window $warningName
        if ($null -ne $warning -and -not $warning.Current.IsOffscreen) { throw 'Unexpected source/storage warning; capture stopped.' }
    }
    if ($view -eq 'Attention') {
        $summary = Find-Control $window 'Attention summary'
        $sound = Find-Control $window 'Attention sound status'
        if ($null -eq $summary -or $null -eq $sound -or
            '4 unread attention event(s) - 4 recent alerts' -cnotin $visibleText -or
            'Sound playback is disabled for this diagnostic launch. Alerts are still listed.' -cnotin $visibleText) {
            throw 'Attention must show exactly four unread alerts and the expected --silent warning.'
        }
    }
}

function Capture-View($window, [string]$view, [int]$width, [int]$height) {
    $handle = [IntPtr]$window.Current.NativeWindowHandle
    [DemoCapture.Native]::Resize($handle, $process.Id, $width, $height)
    Start-Sleep -Milliseconds 350
    Assert-View $window $view
    $bytes = [DemoCapture.Native]::Capture($handle, $process.Id, $width, $height)
    Assert-View $window $view
    return ,$bytes
}

function Stop-Fixture {
    if ($null -eq $script:process) { return }
    try {
        if (-not $script:process.HasExited) {
            $posted = [DemoCapture.Native]::CloseParent($script:process.Id)
            if (-not $posted -or -not $script:process.WaitForExit(8000)) {
                Write-Warning 'Fixture dashboard did not close in time; terminating only the known fixture PID.'
                $script:process.Kill()
                if (-not $script:process.WaitForExit(5000)) { throw 'Fixture process did not terminate; cleanup cannot safely proceed.' }
            }
        }
    }
    finally {
        if ($script:process.HasExited) { $script:process.Dispose(); $script:process = $null }
    }
}

try {
    foreach ($path in $stateFiles) {
        if (Test-Path -LiteralPath $path) { throw 'Unexpected pre-existing state for the unique fixture; nothing will be replaced.' }
    }
    foreach ($directory in @($scout, $vscode, $copilot)) { New-OwnedDirectory $directory }
    $now = [DateTimeOffset]::UtcNow
    foreach ($session in $sessions | Where-Object { $_.Source -ne 'VS Code' }) {
        $directory = Join-Path $session.Root $session.Id
        New-OwnedDirectory $directory
        $client = if ($session.Source -eq 'Scout') { 'Microsoft Scout/demo' } else { 'github/autopilot' }
        Write-OwnedFile (Join-Path $directory 'workspace.yaml') "client_name: $client`nname: $($session.Title)`ncwd: C:\Projects\DemoApp`n"
        Write-OwnedFile (Join-Path $directory "inuse.$PID.lock") "$PID"
        $journal = (Event-Line 'session.start' @{ selectedModel='demo-model' } $now.AddSeconds(-21)) +
            (Event-Line 'user.message' @{} $now.AddSeconds(-20))
        Write-OwnedFile (Join-Path $directory 'events.jsonl') $journal
    }
    $codeStore = Join-Path $vscode 'User\workspaceStorage\demo-app'
    $codeChats = Join-Path $codeStore 'chatSessions'
    New-OwnedDirectory $codeChats
    Write-OwnedFile (Join-Path $codeStore 'workspace.json') '{"folder":"file:///C:/Projects/DemoApp"}'
    $codeId = $byTitle['Refactor checkout flow'].Id
    $entries = @{}
    $entries[$codeId] = @{ sessionId=$codeId; title='Refactor checkout flow'; lastMessageDate=$now.AddSeconds(-30).ToUnixTimeMilliseconds(); lastResponseState=1 }
    $index = @{ version=1; entries=$entries } | ConvertTo-Json -Depth 8 -Compress
    $database = Join-Path $codeStore 'state.vscdb'
    foreach ($suffix in @('', '-journal', '-wal', '-shm')) { $ownedFiles.Add($database + $suffix) }
    [DemoCapture.Native]::CreateIndex($database, $index)
    $codeRecord = @{
        kind=0; v=@{ version=3; sessionId=$codeId; requests=@(@{
            timestamp=$now.AddSeconds(-60).ToUnixTimeMilliseconds(); modelId='demo-model'
            modelState=@{ value=1; completedAt=$now.AddSeconds(-30).ToUnixTimeMilliseconds() }
        }) }
    } | ConvertTo-Json -Depth 10 -Compress
    Write-OwnedFile (Join-Path $codeChats "$codeId.jsonl") ($codeRecord + "`n")

    Assert-MonitorStopped
    $ownsState = $true
    $arguments = '--silent --mini --root "{0}" --vscode-root "{1}" --copilot-root "{2}"' -f $scout, $vscode, $copilot
    $process = Start-Process -FilePath $Executable -ArgumentList $arguments -WorkingDirectory $fixture -PassThru
    Wait-Until { $script:mini = Find-View 'Mini agent sessions'; $null -ne $script:mini } 'the renamed mini window'
    Wait-Until { Test-Rows $mini 'Mini' -Baseline } 'seven running sessions and the saved VS Code completion'
    Invoke-Control $mini 'Attention'
    Wait-Until { $script:attention = Find-View 'Attention events'; $null -ne $script:attention } 'baseline Attention'
    Wait-Until { Test-Rows $attention 'Attention' -Baseline } 'zero startup alerts'
    Invoke-Control $attention 'Back from attention'
    Wait-Until { $script:mini = Find-View 'Mini agent sessions'; $null -ne $script:mini } 'return to mini'

    Emit 'Deploy preview' 'permission.requested' @{ requestId='demo-approval' }
    Emit 'Clarify API contract' 'tool.execution_start' @{ toolCallId='demo-question'; toolName='ask_user' }
    Emit 'Run regression tests' 'tool.execution_start' @{ toolCallId='demo-tests'; toolName='powershell' }
    Emit 'Write release notes' 'session.task_complete' @{ success=$true }
    Emit 'Build desktop package' 'session.error' @{ message='Fictional package build failure' }
    Wait-Until { Test-Rows $mini 'Mini' -BeforeDelete } 'all observed demo transitions'
    [IO.File]::Delete((Join-Path (Join-Path $copilot $byTitle['Index repository'].Id) 'events.jsonl'))
    Wait-Until { Test-Rows $mini 'Mini' } 'the retained stale Index repository row'
    Invoke-Control $mini 'Attention'
    Wait-Until { $script:attention = Find-View 'Attention events'; $null -ne $script:attention } 'Attention transitions'
    Wait-Until { Test-Rows $attention 'Attention' } 'exactly four unread, correctly attributed alerts'
    Start-Sleep -Seconds 3
    Assert-View $attention 'Attention'
    Invoke-Control $attention 'Back from attention'
    Wait-Until { $script:mini = Find-View 'Mini agent sessions'; $null -ne $script:mini } 'mini capture view'
    $raw['mini-window.png'] = Capture-View $mini 'Mini' 760 650

    Invoke-Control $mini 'Dashboard'
    Wait-Until { $script:dashboard = Find-View 'Monitored chats'; $null -ne $script:dashboard } 'Dashboard'
    $filter = Find-Control $dashboard 'Active only'
    if ($null -eq $filter) { throw 'Dashboard Active only control is missing.' }
    $toggle = $filter.GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern)
    if ($toggle.Current.ToggleState -eq [Windows.Automation.ToggleState]::On) { $toggle.Toggle() }
    Wait-Until { Test-Rows $dashboard 'Dashboard' } 'seven current dashboard sessions with Active only cleared'
    $raw['dashboard.png'] = Capture-View $dashboard 'Dashboard' 1920 1100
    Invoke-Control $dashboard 'Session history'
    Wait-Until { $null -ne (Find-Control $dashboard 'Back to dashboard') -and (Test-Rows $dashboard 'History') } 'eight history records and their start/end evidence'
    $raw['session-history.png'] = Capture-View $dashboard 'History' 1920 1100
    Invoke-Control $dashboard 'Back to dashboard'
    Wait-Until { $null -ne (Find-Control $dashboard 'Session history') } 'Dashboard navigation'
    Invoke-Control $dashboard 'Attention'
    Wait-Until { $script:attention = Find-View 'Attention events'; $null -ne $script:attention } 'final Attention view'
    $raw['attention-alerts.png'] = Capture-View $attention 'Attention' 1320 720
    if (-not [DemoCapture.Native]::CloseParent($process.Id) -or -not $process.WaitForExit(10000) -or $process.ExitCode -ne 0) {
        throw 'The fixture dashboard did not exit cleanly; screenshots will not be published.'
    }
    $process.Dispose()
    $process = $null

    foreach ($spec in @(
        @{ Name='mini-window.png'; Width=760; Height=650 },
        @{ Name='dashboard.png'; Width=1920; Height=1100 },
        @{ Name='session-history.png'; Width=1920; Height=1100 },
        @{ Name='attention-alerts.png'; Width=1320; Height=720 }
    )) {
        $images[$spec.Name] = [DemoCapture.Native]::Captioned($raw[$spec.Name], $spec.Width, $spec.Height, $caption)
    }
    $panels = [byte[][]]@($raw['dashboard.png'], $raw['mini-window.png'], $raw['session-history.png'], $raw['attention-alerts.png'])
    $images['overview.png'] = [DemoCapture.Native]::Overview($panels, $caption)
}
finally {
    Stop-Fixture
    $cleanupErrors = New-Object 'System.Collections.Generic.List[string]'
    $cleanupPaths = $ownedFiles.ToArray()
    if ($ownsState) {
        $cleanupPaths += $stateFiles
        # A terminated writer may leave only its scope-specific GUID temporary file.
        if ([IO.Directory]::Exists($stateDirectory)) {
            foreach ($stateFile in $stateFiles) {
                foreach ($temp in [IO.Directory]::EnumerateFiles($stateDirectory, ([IO.Path]::GetFileName($stateFile) + '.*.tmp'))) {
                    if ([IO.Path]::GetFileName($temp) -match ('^' + [regex]::Escape([IO.Path]::GetFileName($stateFile)) + '\.[0-9a-f]{32}\.tmp$')) {
                        $cleanupPaths += $temp
                    }
                }
            }
        }
    }
    foreach ($path in $cleanupPaths) {
        try { [IO.File]::Delete($path) }
        catch { $cleanupErrors.Add("Owned fixture file could not be removed ($($_.Exception.GetType().Name)).") }
    }
    for ($i = $ownedDirectories.Count - 1; $i -ge 0; $i--) {
        try { [IO.Directory]::Delete($ownedDirectories[$i], $false) }
        catch { $cleanupErrors.Add("Owned fixture directory could not be removed ($($_.Exception.GetType().Name)); no recursive deletion attempted.") }
    }
    if ($cleanupErrors.Count -gt 0) { throw ($cleanupErrors -join ' ') }
    foreach ($path in @($cleanupPaths) + $ownedDirectories.ToArray()) {
        if (Test-Path -LiteralPath $path) { throw 'An owned fixture path remains after cleanup; screenshots will not be published.' }
    }
}

# Publish only after every view passed inspection and the fixture has been closed and removed.
Assert-OutputTargets
[IO.Directory]::CreateDirectory($OutputDirectory) | Out-Null
foreach ($name in $names) {
    $mode = if ($Force) { [IO.FileMode]::Create } else { [IO.FileMode]::CreateNew }
    $stream = [IO.File]::Open((Join-Path $OutputDirectory $name), $mode, [IO.FileAccess]::Write, [IO.FileShare]::None)
    try { $stream.Write($images[$name], 0, $images[$name].Length) }
    finally { $stream.Dispose() }
}
Write-Output "Created five fictional-demo PNGs in $OutputDirectory. Inspect privacy and layout before publishing."
