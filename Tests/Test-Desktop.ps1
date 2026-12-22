param(
    [string]$Executable,
    [Parameter(Mandatory = $true)][string]$OutputDirectory
)

$ErrorActionPreference = 'Stop'
if (-not $Executable) {
    $Executable = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\publish\AgentSessionMonitor.exe'))
}
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class MonitorWindowTest {
    [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr window, int index);
    [DllImport("user32.dll")] public static extern bool MoveWindow(IntPtr window, int x, int y, int width, int height, bool repaint);
    [DllImport("user32.dll")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr window);
}
'@

$fixture = Join-Path ([IO.Path]::GetTempPath()) ('AgentSessionMonitor-desktop-' + [guid]::NewGuid())
$utf8 = New-Object Text.UTF8Encoding($false)
$created = New-Object 'Collections.Generic.List[string]'
$folders = New-Object 'Collections.Generic.List[string]'
$process = $null
$states = @('Running', 'UsingTools', 'WaitingForApproval', 'WaitingForInput', 'Quiet', 'Idle', 'Stopped', 'Error', 'Unknown')
$now = [DateTimeOffset]::UtcNow
$runningFile = $null

function Assert-Equal($expected, $actual, [string]$message) {
    if ($expected -ne $actual) { throw "$message`: expected $expected, got $actual" }
}

function Event-Line([string]$type, $data = @{}, [DateTimeOffset]$time = $now) {
    @{ type = $type; timestamp = $time.ToString('o'); data = $data } | ConvertTo-Json -Depth 6 -Compress
}

function Find-Control($window, [string]$name) {
    $condition = New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::NameProperty, $name)
    $result = $window.FindFirst([Windows.Automation.TreeScope]::Descendants, $condition)
    if ($null -eq $result) { throw "Control not found: $name" }
    return $result
}

function Wait-Until([scriptblock]$condition, [string]$message) {
    $deadline = [DateTime]::UtcNow.AddSeconds(20)
    do {
        if (& $condition) { return }
        Start-Sleep -Milliseconds 150
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Timed out: $message"
}

try {
    [IO.Directory]::CreateDirectory($fixture) | Out-Null
    foreach ($state in $states) {
        $directory = Join-Path $fixture ([guid]::NewGuid().ToString())
        [IO.Directory]::CreateDirectory($directory) | Out-Null
        $folders.Add($directory)
        $metadata = Join-Path $directory 'workspace.yaml'
        $lock = Join-Path $directory "inuse.$PID.lock"
        $events = Join-Path $directory 'events.jsonl'
        [IO.File]::WriteAllText($metadata, "client_name: Microsoft Scout/desktop-test`nname: UI Fixture $state`n", $utf8)
        [IO.File]::WriteAllText($lock, "$PID", $utf8)
        $at = $now
        if ($state -eq 'Quiet') { $at = $now.AddMinutes(-4) }
        $lines = @((Event-Line 'session.start' @{selectedModel = 'test-model'} $at), (Event-Line 'user.message' @{} $at))
        switch ($state) {
            'UsingTools' { $lines += Event-Line 'tool.execution_start' @{toolCallId = 't'; toolName = 'powershell'} }
            'WaitingForApproval' { $lines += Event-Line 'permission.requested' @{requestId = 'p'} }
            'WaitingForInput' { $lines += Event-Line 'tool.execution_start' @{toolCallId = 'q'; toolName = 'm_ask_user'} }
            'Idle' { $lines += Event-Line 'session.idle' }
            'Stopped' { $lines += Event-Line 'abort' }
            'Error' { $lines += Event-Line 'session.error' @{errorType = 'fixture'} }
            'Unknown' { $lines += '{invalid fixture record}' }
        }
        [IO.File]::WriteAllText($events, ($lines -join "`n") + "`n", $utf8)
        $created.Add($metadata); $created.Add($lock); $created.Add($events)
        if ($state -eq 'Running') { $runningFile = $events }
    }

    $arguments = '--root "{0}" --smoke-test "{1}"' -f $fixture, $OutputDirectory
    $process = Start-Process -FilePath $Executable -ArgumentList $arguments -PassThru
    if (-not $process.WaitForExit(35000)) { throw 'Fixture smoke test timed out' }
    Assert-Equal 0 $process.ExitCode 'Smoke exit code'
    $summary = Get-Content -LiteralPath (Join-Path $OutputDirectory 'agent-session-monitor.json') -Raw | ConvertFrom-Json
    Assert-Equal 9 $summary.totalRowCount 'All states discovered'
    Assert-Equal 7 $summary.visibleRowCount 'Active and attention rows visible'
    foreach ($state in $states) { Assert-Equal 1 $summary.stateCounts.$state "State count $state" }
    Assert-Equal 1120 $summary.size.width 'Default window width'
    Assert-Equal 720 $summary.size.height 'Default window height'
    foreach ($counter in $summary.countLayout) {
        if ($counter.bounds.height -lt $counter.preferredHeight -or $counter.bounds.height -gt $counter.parentHeight) {
            throw "Clipped counter: $($counter.accessibleName)"
        }
    }
    Write-Output 'PASS rendered all nine states and preserved the default window dimensions'
    $process.Dispose()

    $process = Start-Process -FilePath $Executable -ArgumentList ('--root "{0}"' -f $fixture) -PassThru
    Wait-Until { $process.Refresh(); $process.MainWindowHandle -ne [IntPtr]::Zero } 'desktop window'
    $window = [Windows.Automation.AutomationElement]::FromHandle($process.MainWindowHandle)
    $grid = Find-Control $window 'Monitored chats'
    $gridPattern = $grid.GetCurrentPattern([Windows.Automation.GridPattern]::Pattern)
    Wait-Until { $gridPattern.Current.RowCount -eq 7 } 'initial filtered rows'
    $activeOnly = Find-Control $window 'Active only'
    $activeOnly.GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Toggle()
    Wait-Until { $gridPattern.Current.RowCount -eq 9 } 'all rows after clearing active-only'
    $search = (Find-Control $window 'Search chat metadata').GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)
    $search.SetValue('UI Fixture Idle')
    Wait-Until { $gridPattern.Current.RowCount -eq 1 } 'search filter'
    $search.SetValue('this fixture does not exist')
    Wait-Until { $gridPattern.Current.RowCount -eq 0 } 'empty search state'
    $search.SetValue('')
    Wait-Until { $gridPattern.Current.RowCount -eq 9 } 'cleared search'
    Write-Output 'PASS active filter and live search'

    $onTop = (Find-Control $window 'Always on top').GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern)
    $onTop.Toggle()
    Assert-Equal 8 ([MonitorWindowTest]::GetWindowLong($process.MainWindowHandle, -20) -band 8) 'Always-on-top window flag'
    $onTop.Toggle()
    Assert-Equal 0 ([MonitorWindowTest]::GetWindowLong($process.MainWindowHandle, -20) -band 8) 'Restored normal window flag'
    $bounds = $window.Current.BoundingRectangle
    $automationScale = $bounds.Width / $summary.size.width
    $oldContext = [MonitorWindowTest]::SetThreadDpiAwarenessContext([IntPtr](-4))
    $scale = [MonitorWindowTest]::GetDpiForWindow($process.MainWindowHandle) / 96.0
    [MonitorWindowTest]::MoveWindow($process.MainWindowHandle, [int]$bounds.Left, [int]$bounds.Top, [int](850 * $scale), [int](550 * $scale), $true) | Out-Null
    [MonitorWindowTest]::SetThreadDpiAwarenessContext($oldContext) | Out-Null
    Start-Sleep -Milliseconds 200
    Assert-Equal (850 * $automationScale) $window.Current.BoundingRectangle.Width 'Minimum window width'
    Assert-Equal (550 * $automationScale) $window.Current.BoundingRectangle.Height 'Minimum window height'
    foreach ($name in @('Active only', 'Always on top', 'Refresh', 'Open Scout')) {
        $control = Find-Control $window $name
        Assert-Equal $false $control.Current.IsOffscreen "$name visible at minimum size"
    }
    Write-Output 'PASS always-on-top and minimum window sizing'

    $search.SetValue('UI Fixture Running')
    Wait-Until { $gridPattern.Current.RowCount -eq 1 } 'running fixture selected'
    Assert-Equal 'Running' $gridPattern.GetItem(0, 1).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value 'Initial running cell'
    [IO.File]::AppendAllText($runningFile, (Event-Line 'session.idle' @{} ([DateTimeOffset]::UtcNow)) + "`n", $utf8)
    Wait-Until { $gridPattern.GetItem(0, 1).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value -eq 'Idle' } 'automatic live completion update'
    Write-Output 'PASS automatic status transition without manual refresh'
    $process.CloseMainWindow() | Out-Null
    if (-not $process.WaitForExit(5000)) { throw 'Window did not quit when closed' }
    Assert-Equal 0 $process.ExitCode 'Normal close exit code'
    Write-Output 'PASS normal window close'
}
finally {
    if ($null -ne $process) {
        if (-not $process.HasExited) { Stop-Process -Id $process.Id -ErrorAction SilentlyContinue }
        $process.Dispose()
    }
    foreach ($path in $created) { [IO.File]::Delete($path) }
    foreach ($directory in $folders) { [IO.Directory]::Delete($directory) }
    if ([IO.Directory]::Exists($fixture)) { [IO.Directory]::Delete($fixture) }
}
