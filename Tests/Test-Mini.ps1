param([string]$Executable = (Join-Path $PSScriptRoot '..\publish\AgentSessionMonitor.exe'))

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class MiniWindowTest {
    [StructLayout(LayoutKind.Sequential)] public struct Rect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr window, out Rect rect);
    [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr window, int index);
    [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr window);
    [DllImport("user32.dll")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll")] public static extern bool MoveWindow(IntPtr window, int x, int y, int width, int height, bool repaint);
}
'@
$fixture = Join-Path ([IO.Path]::GetTempPath()) ('AgentSessionMonitor-mini-' + [guid]::NewGuid())
$session = Join-Path $fixture ([guid]::NewGuid().ToString())
$utf8 = New-Object Text.UTF8Encoding($false)
$process = $null
$output = Join-Path $fixture 'smoke'
$sha = [Security.Cryptography.SHA256]::Create()
try { $hash = [BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($fixture.ToUpperInvariant() + "`0`0"))).Replace('-', '') }
finally { $sha.Dispose() }
$historyFile = Join-Path $env:LOCALAPPDATA "AgentSessionMonitor\history-$hash.dat"
$attentionFile = Join-Path $env:LOCALAPPDATA "AgentSessionMonitor\attention-$hash.dat"

function Wait-Until([scriptblock]$condition, [string]$message) {
    $deadline = [DateTime]::UtcNow.AddSeconds(20)
    do {
        if (& $condition) { return }
        Start-Sleep -Milliseconds 100
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Timed out: $message"
}

function Find-Control($window, [string]$name) {
    $condition = New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::NameProperty, $name)
    return $window.FindFirst([Windows.Automation.TreeScope]::Descendants, $condition)
}

function Find-Window([string]$childName) {
    $condition = New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::ProcessIdProperty, $process.Id)
    foreach ($window in [Windows.Automation.AutomationElement]::RootElement.FindAll([Windows.Automation.TreeScope]::Children, $condition)) {
        if ($null -ne (Find-Control $window $childName)) { return $window }
    }
    return $null
}

function Event-Line([string]$type, $data = @{}) {
    @{type=$type;timestamp=[DateTimeOffset]::UtcNow.ToString('o');data=$data} | ConvertTo-Json -Depth 8 -Compress
}

function Status($grid) {
    $grid.GetItem(0, 2).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value
}

try {
    [IO.Directory]::CreateDirectory($session) | Out-Null
    [IO.File]::WriteAllText((Join-Path $session 'workspace.yaml'), "client_name: Microsoft Scout/mini-test`nname: Mini test agent`n", $utf8)
    [IO.File]::WriteAllText((Join-Path $session "inuse.$PID.lock"), "$PID", $utf8)
    $events = Join-Path $session 'events.jsonl'
    [IO.File]::WriteAllText($events, (Event-Line 'user.message') + "`n", $utf8)
    $smoke = Start-Process -FilePath $Executable -ArgumentList ('--mini --root "{0}" --smoke-test "{1}"' -f $fixture, $output) -PassThru
    try {
        if (-not $smoke.WaitForExit(30000) -or $smoke.ExitCode -ne 0) { throw 'Mini smoke capture failed' }
    } finally { if (-not $smoke.HasExited) { Stop-Process -Id $smoke.Id }; $smoke.Dispose() }
    $summary = Get-Content -LiteralPath (Join-Path $output 'agent-session-monitor.json') -Raw | ConvertFrom-Json
    if (-not $summary.miniMode -or -not $summary.miniSize.topMost) { throw 'Mini mode was not enabled' }
    $logicalWidth = $summary.miniSize.clientWidth * 96 / $summary.miniSize.dpi
    $logicalHeight = $summary.miniSize.clientHeight * 96 / $summary.miniSize.dpi
    if ($logicalWidth -lt 350 -or $logicalWidth -gt 460 -or $logicalHeight -lt 220 -or $logicalHeight -gt 400) {
        throw ("Mini client exceeds the compact logical size bounds: " + ($summary.miniSize | ConvertTo-Json -Compress))
    }
    $process = Start-Process -FilePath $Executable -ArgumentList ('--silent --mini --root "{0}"' -f $fixture) -PassThru
    Wait-Until { $script:mini = Find-Window 'Mini agent sessions'; $null -ne $script:mini } 'floating mini window'
    $grid = (Find-Control $mini 'Mini agent sessions').GetCurrentPattern([Windows.Automation.GridPattern]::Pattern)
    Wait-Until { $grid.Current.RowCount -eq 1 } 'active agent'
    if ((Status $grid) -notmatch 'Running') { throw 'Active session missing from mini window' }
    $handle = [IntPtr]$mini.Current.NativeWindowHandle
    if (([MiniWindowTest]::GetWindowLong($handle, -20) -band 8) -eq 0) { throw 'Mini window is not always on top' }
    $nativeBounds = New-Object MiniWindowTest+Rect
    if (-not [MiniWindowTest]::GetWindowRect($handle, [ref]$nativeBounds)) { throw 'Mini window bounds unavailable' }
    $open = Find-Control $mini 'Open session'
    if ($null -eq $open -or -not $open.Current.IsEnabled) { throw 'Session action is unavailable' }

    [IO.File]::AppendAllText($events, "{invalid-record}`n", $utf8)
    Wait-Until { $grid.Current.RowCount -eq 0 } 'unknown session hidden'
    if ($open.Current.IsEnabled) { throw 'Hidden unknown session can still be opened' }
    [IO.File]::WriteAllText($events, (Event-Line 'user.message') + "`n", $utf8)
    Wait-Until { $grid.Current.RowCount -eq 1 -and (Status $grid) -match 'Running' } 'unknown session recovery'
    [IO.File]::Delete($events)
    Wait-Until { $grid.Current.RowCount -eq 1 -and (Status $grid) -match 'stale' } 'missing session retained as stale'
    [IO.File]::WriteAllText($events, (Event-Line 'user.message') + "`n", $utf8)
    Wait-Until { $grid.Current.RowCount -eq 1 -and (Status $grid) -match 'Running' } 'stale session recovery'

    [IO.File]::AppendAllText($events, (Event-Line 'tool.execution_start' @{toolCallId='background';toolName='powershell'}) + "`n", $utf8)
    [IO.File]::AppendAllText($events, (Event-Line 'tool.execution_complete' @{
        toolCallId='background'
        result=@{content='<command with shellId: fixture-job is still running after 120 seconds. The command is still running.>'}
        toolTelemetry=@{properties=@{shell_error_category='command_timeout';is_timeout='true';executionMode='sync'}}
    }) + "`n", $utf8)
    [IO.File]::AppendAllText($events, (Event-Line 'assistant.message' @{phase='final_answer';toolRequests=@()}) + "`n" +
        (Event-Line 'assistant.turn_end') + "`n", $utf8)
    Wait-Until { $grid.Current.RowCount -eq 1 -and (Status $grid) -eq 'Background work' } 'finished reply retains background work'
    [IO.File]::AppendAllText($events, (Event-Line 'system.notification' @{
        kind=@{type='shell_completed';shellId='fixture-job';exitCode=0};content='PRIVATE_NOTIFICATION'
    }) + "`n", $utf8)
    Wait-Until { (Status $grid) -match 'Completed' } 'completed session retained'
    Start-Sleep -Seconds 3
    if ($grid.Current.RowCount -ne 1 -or (Status $grid) -notmatch 'Completed') { throw 'Completion vanished or duplicated on refresh' }
    [MiniWindowTest]::MoveWindow($handle, $nativeBounds.Left, $nativeBounds.Top, 350, 240, $true) | Out-Null
    foreach ($name in @('Dashboard', 'Open session', 'Hide mini window')) {
        $control = Find-Control $mini $name
        if ($null -eq $control -or $control.Current.IsOffscreen) { throw "Mini control clipped at minimum size: $name" }
    }
    (Find-Control $mini 'Dashboard').GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
    Wait-Until { $script:dashboard = Find-Window 'Monitored chats'; $null -ne $script:dashboard } 'full dashboard'
    (Find-Control $dashboard 'Mini window').GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
    Wait-Until { $null -ne (Find-Window 'Mini agent sessions') } 'return to mini'
    if ($grid.Current.RowCount -ne 1 -or (Status $grid) -notmatch 'Completed') { throw 'Toggling dashboard lost completion history' }
    $dismiss = Find-Control $mini 'Dismiss completed'
    if ($null -eq $dismiss) { throw 'Completion dismiss action missing' }
    $dismiss.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
    Wait-Until { $grid.Current.RowCount -eq 0 } 'dismissed completion'
    [IO.File]::AppendAllText($events, (Event-Line 'user.message') + "`n", $utf8)
    Wait-Until { $grid.Current.RowCount -eq 1 -and (Status $grid) -match 'Running' } 'new turn reappears'
    (Find-Control $mini 'Dashboard').GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
    Wait-Until { $process.Refresh(); $process.MainWindowHandle -ne [IntPtr]::Zero } 'main window'
    $process.CloseMainWindow() | Out-Null
    if (-not $process.WaitForExit(5000) -or $process.ExitCode -ne 0) { throw 'Dashboard shutdown did not close the companion cleanly' }
    Write-Output 'PASS mini size, unknown/stale recovery, background work versus completion, actions, dismissal, dashboard and shutdown'
}
finally {
    if ($null -ne $process) {
        if (-not $process.HasExited) { Stop-Process -Id $process.Id }
        $process.Dispose()
    }
    [IO.File]::Delete($historyFile)
    [IO.File]::Delete($attentionFile)
    foreach ($file in @('workspace.yaml', 'events.jsonl', "inuse.$PID.lock")) { [IO.File]::Delete((Join-Path $session $file)) }
    foreach ($file in @('agent-session-monitor.json', 'agent-session-monitor.png')) { [IO.File]::Delete((Join-Path $output $file)) }
    if ([IO.Directory]::Exists($output)) { [IO.Directory]::Delete($output) }
    if ([IO.Directory]::Exists($session)) { [IO.Directory]::Delete($session) }
    if ([IO.Directory]::Exists($fixture)) { [IO.Directory]::Delete($fixture) }
}
