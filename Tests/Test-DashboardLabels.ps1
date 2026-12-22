param([string]$Executable = (Join-Path $PSScriptRoot '..\publish\AgentSessionMonitor.exe'))

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class LabelWindowTest {
    [StructLayout(LayoutKind.Sequential)] public struct Rect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr window, out Rect rect);
    [DllImport("user32.dll")] public static extern bool MoveWindow(IntPtr window, int x, int y, int width, int height, bool repaint);
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr window, uint message, IntPtr w, IntPtr l);
}
'@
$fixture = Join-Path ([IO.Path]::GetTempPath()) ('AgentSessionMonitor-labels-' + [guid]::NewGuid())
$process = $null
$sha = [Security.Cryptography.SHA256]::Create()
try { $hash = [BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($fixture.ToUpperInvariant() + "`0`0"))).Replace('-', '') }
finally { $sha.Dispose() }
$historyFile = Join-Path $env:LOCALAPPDATA "AgentSessionMonitor\history-$hash.dat"
$attentionFile = Join-Path $env:LOCALAPPDATA "AgentSessionMonitor\attention-$hash.dat"

function Find-Control($window, [string]$name) {
    return $window.FindFirst([Windows.Automation.TreeScope]::Descendants,
        (New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::NameProperty, $name)))
}
function Find-View([string]$name) {
    $condition = New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::ProcessIdProperty, $process.Id)
    foreach ($window in [Windows.Automation.AutomationElement]::RootElement.FindAll([Windows.Automation.TreeScope]::Children, $condition)) {
        if (-not $window.Current.IsOffscreen -and $null -ne (Find-Control $window $name)) { return $window }
    }
    return $null
}
function Wait-Until([scriptblock]$condition, [string]$message) {
    $deadline = [DateTime]::UtcNow.AddSeconds(20)
    do {
        if (& $condition) { return }
        Start-Sleep -Milliseconds 100
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Timed out: $message"
}
function Assert-Labels($window, [bool]$history = $false) {
    $names = @($(if ($history) { 'Back to dashboard' } else { 'Session history' }), 'Mini window', 'Attention', 'Refresh', 'Open Scout')
    foreach ($name in $names) {
        $button = Find-Control $window $name
        if ($null -eq $button -or $button.Current.IsOffscreen) { throw "Button is not visible: $name" }
        $bounds = $button.Current.BoundingRectangle
        if ($bounds.Height -lt 15 -or $bounds.Width -lt 50) { throw "Button is too small for its label: $name ($bounds)" }
        $parent = [Windows.Automation.TreeWalker]::ControlViewWalker.GetParent($button)
        while ($null -ne $parent -and $parent.Current.ProcessId -eq $process.Id) {
            $clip = $parent.Current.BoundingRectangle
            if (-not $clip.IsEmpty -and $clip.Width -gt 0 -and $clip.Height -gt 0 -and
                ($bounds.Left -lt $clip.Left - 2 -or $bounds.Top -lt $clip.Top - 2 -or
                 $bounds.Right -gt $clip.Right + 2 -or $bounds.Bottom -gt $clip.Bottom + 2)) {
                throw "Button '$name' is clipped by its container: button=$bounds, parent=$clip"
            }
            if ($parent.Current.ControlType -eq [Windows.Automation.ControlType]::Window) { break }
            $parent = [Windows.Automation.TreeWalker]::ControlViewWalker.GetParent($parent)
        }
    }
}

try {
    [IO.Directory]::CreateDirectory($fixture) | Out-Null
    $process = Start-Process -FilePath $Executable -ArgumentList ('--silent --mini --root "{0}"' -f $fixture) -PassThru
    Wait-Until { $script:mini = Find-View 'Mini agent sessions'; $null -ne $script:mini } 'mini view'
    for ($iteration = 0; $iteration -lt 3; $iteration++) {
        (Find-Control $mini 'Dashboard').GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
        Wait-Until { $script:dashboard = Find-View 'Monitored chats'; $null -ne $script:dashboard } 'dashboard view'
        Assert-Labels $dashboard
        if ($iteration -eq 1) {
            $handle = [IntPtr]$dashboard.Current.NativeWindowHandle
            $bounds = New-Object LabelWindowTest+Rect
            if (-not [LabelWindowTest]::GetWindowRect($handle, [ref]$bounds)) { throw 'Window bounds unavailable' }
            [LabelWindowTest]::MoveWindow($handle, $bounds.Left, $bounds.Top, 850, 550, $true) | Out-Null
            Start-Sleep -Milliseconds 300
            Assert-Labels $dashboard
        }
        (Find-Control $dashboard 'Session history').GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
        Wait-Until { $null -ne (Find-Control $dashboard 'Back to dashboard') } 'history view'
        Assert-Labels $dashboard $true
        (Find-Control $dashboard 'Back to dashboard').GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
        Wait-Until { $null -ne (Find-Control $dashboard 'Session history') } 'dashboard return'
        Assert-Labels $dashboard
        (Find-Control $dashboard 'Mini window').GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
        Wait-Until { $script:mini = Find-View 'Mini agent sessions'; $null -ne $script:mini } 'mini return'
    }
    (Find-Control $mini 'Dashboard').GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
    Wait-Until { $script:dashboard = Find-View 'Monitored chats'; $null -ne $script:dashboard } 'final dashboard'
    if (-not [LabelWindowTest]::PostMessage([IntPtr]$dashboard.Current.NativeWindowHandle, 16, [IntPtr]::Zero, [IntPtr]::Zero) -or
        -not $process.WaitForExit(10000) -or $process.ExitCode -ne 0) { throw 'Monitor did not close cleanly' }
    Write-Output 'PASS dashboard/history header and filter buttons stay within visible containers through repeated mini switches and minimum sizing'
}
finally {
    if ($null -ne $process) { if (-not $process.HasExited) { Stop-Process -Id $process.Id }; $process.Dispose() }
    [IO.File]::Delete($historyFile)
    [IO.File]::Delete($attentionFile)
    if ([IO.Directory]::Exists($fixture)) { [IO.Directory]::Delete($fixture) }
}
