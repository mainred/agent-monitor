param([string]$Executable = (Join-Path $PSScriptRoot '..\publish\AgentSessionMonitor.exe'))

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class SingletonWindowTest {
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr window, int command);
    [DllImport("user32.dll", SetLastError = true)] public static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
}
'@

$user = [Security.Principal.WindowsIdentity]::GetCurrent()
try { $identity = 'AgentMonitor.Desktop.{0}.{1}' -f $user.User.Value, (Get-Process -Id $PID).SessionId }
finally { $user.Dispose() }
$lockName = 'Local\' + $identity + '.Instance'
$existing = $null
if ([Threading.Mutex]::TryOpenExisting($lockName, [ref]$existing)) {
    $existing.Dispose()
    throw 'Quit the running Agent Session Monitor before this desktop integration test.'
}

$fixture = Join-Path ([IO.Path]::GetTempPath()) ('AgentSessionMonitor-singleton-' + [guid]::NewGuid())
$scout = Join-Path $fixture 'scout'
$other = Join-Path $fixture 'other-source'
$copilot = Join-Path $fixture 'copilot'
$session = Join-Path $copilot ([guid]::NewGuid().ToString())
$alias = Join-Path $fixture 'AgentMonitor.exe'
$output = Join-Path $fixture 'smoke'
$processes = New-Object 'Collections.Generic.List[Diagnostics.Process]'
$utf8 = New-Object Text.UTF8Encoding($false)
$primary = $null
$sourceArguments = '--root "{0}" --copilot-root "{1}"' -f $scout, $copilot

function Wait-Until([scriptblock]$condition, [string]$message) {
    $deadline = [DateTime]::UtcNow.AddSeconds(25)
    do {
        if (& $condition) { return }
        Start-Sleep -Milliseconds 100
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Timed out: $message"
}

function Start-Monitor([string]$path, [string]$arguments) {
    $process = Start-Process -FilePath $path -ArgumentList $arguments -PassThru
    $processes.Add($process)
    return $process
}

function Find-Control($window, [string]$name) {
    return $window.FindFirst([Windows.Automation.TreeScope]::Descendants,
        (New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::NameProperty, $name)))
}

function Find-View([string]$childName) {
    $condition = New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::ProcessIdProperty, $primary.Id)
    foreach ($window in [Windows.Automation.AutomationElement]::RootElement.FindAll([Windows.Automation.TreeScope]::Children, $condition)) {
        if (-not $window.Current.IsOffscreen -and $null -ne (Find-Control $window $childName)) { return $window }
    }
    return $null
}

function Assert-Secondary($process) {
    if (-not $process.WaitForExit(20000)) { throw "Duplicate process $($process.Id) did not exit" }
    if ($process.ExitCode -ne 0) { throw "Duplicate activation exited with code $($process.ExitCode)" }
    $primary.Refresh()
    if ($primary.HasExited) { throw 'Activation replaced or closed the original monitor' }
    $survivors = @($processes | Where-Object { -not $_.HasExited })
    if ($survivors.Count -ne 1 -or $survivors[0].Id -ne $primary.Id) { throw 'More than one interactive monitor survived' }
}

function Close-Primary($window) {
    if (-not [SingletonWindowTest]::PostMessage([IntPtr]$window.Current.NativeWindowHandle, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero)) {
        throw 'Could not request normal monitor shutdown'
    }
    if (-not $primary.WaitForExit(10000) -or $primary.ExitCode -ne 0) { throw 'Normal singleton shutdown failed' }
}

try {
    foreach ($directory in @($scout, $other, $session)) { [IO.Directory]::CreateDirectory($directory) | Out-Null }
    Copy-Item -LiteralPath $Executable -Destination $alias
    [IO.File]::WriteAllText((Join-Path $session 'workspace.yaml'), "client_name: github/autopilot`nname: Singleton fixture`n", $utf8)
    [IO.File]::WriteAllText((Join-Path $session "inuse.$PID.lock"), "$PID", $utf8)
    $event = @{type='user.message';timestamp=[DateTimeOffset]::UtcNow.ToString('o');data=@{}} | ConvertTo-Json -Compress
    $events = Join-Path $session 'events.jsonl'
    [IO.File]::WriteAllText($events, $event + "`n", $utf8)

    foreach ($index in 1..4) { $null = Start-Monitor $Executable ($sourceArguments + ' --mini') }
    Wait-Until { @($processes | Where-Object { -not $_.HasExited }).Count -eq 1 } 'one survivor from simultaneous startup'
    $primary = $processes | Where-Object { -not $_.HasExited } | Select-Object -First 1
    foreach ($process in $processes) {
        if ($process.Id -ne $primary.Id) {
            $process.WaitForExit()
            if ($process.ExitCode -ne 0) { throw 'Concurrent duplicate did not exit successfully' }
        }
    }
    Wait-Until { $script:mini = Find-View 'Mini agent sessions'; $null -ne $script:mini } 'initial mini view'
    $grid = (Find-Control $mini 'Mini agent sessions').GetCurrentPattern([Windows.Automation.GridPattern]::Pattern)
    Wait-Until { $grid.Current.RowCount -eq 1 } 'initial source data'
    Write-Output 'PASS simultaneous launches leave exactly one monitor'

    $done = @{type='session.task_complete';timestamp=[DateTimeOffset]::UtcNow.ToString('o');data=@{success=$true}} | ConvertTo-Json -Compress
    [IO.File]::AppendAllText($events, $done + "`n", $utf8)
    Wait-Until {
        $grid.GetItem(0, 2).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value -match 'Completed'
    } 'completion before activation'
    (Find-Control $mini 'Hide mini window').GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
    Wait-Until { $null -eq (Find-View 'Mini agent sessions') } 'mini hidden in tray'
    $duplicate = Start-Monitor $alias ('--root "{0}"' -f $other)
    Assert-Secondary $duplicate
    Wait-Until { $null -ne (Find-View 'Mini agent sessions') } 'same mini restored by compatibility executable'
    if ($grid.Current.RowCount -ne 1 -or
        $grid.GetItem(0, 1).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value -ne 'Singleton fixture' -or
        $grid.GetItem(0, 2).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value -notmatch 'Completed') {
        throw 'Second launch changed the primary sources or completion history'
    }
    Write-Output 'PASS renamed executable restores mini without changing sources or completion history'

    (Find-Control $mini 'Dashboard').GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
    Wait-Until { $script:dashboard = Find-View 'Monitored chats'; $null -ne $script:dashboard } 'dashboard'
    [SingletonWindowTest]::ShowWindow([IntPtr]$dashboard.Current.NativeWindowHandle, 6) | Out-Null
    Wait-Until { $null -eq (Find-View 'Monitored chats') } 'dashboard minimized to tray'
    $duplicate = Start-Monitor $Executable ($sourceArguments + ' --mini')
    Assert-Secondary $duplicate
    Wait-Until { $script:dashboard = Find-View 'Monitored chats'; $null -ne $script:dashboard } 'dashboard restored without mode change'
    if ($null -ne (Find-View 'Mini agent sessions')) { throw 'Duplicate --mini unexpectedly changed the current view' }
    Write-Output 'PASS dashboard tray restoration preserves the selected view'

    $snapshot = & $Executable --root $scout --copilot-root $copilot --snapshot-json | Out-String | ConvertFrom-Json
    if ($LASTEXITCODE -ne 0 -or $snapshot.sessions.Count -ne 1) { throw 'Diagnostic snapshot was blocked by the interactive instance' }
    $smoke = Start-Monitor $Executable ('{0} --smoke-test "{1}"' -f $sourceArguments, $output)
    if (-not $smoke.WaitForExit(35000) -or $smoke.ExitCode -ne 0) { throw 'Bounded diagnostic smoke test failed beside primary' }
    if (-not (Test-Path -LiteralPath (Join-Path $output 'agent-session-monitor.json'))) { throw 'Smoke output missing' }
    $primary.Refresh()
    if ($primary.HasExited) { throw 'Diagnostic command closed the interactive monitor' }
    Write-Output 'PASS snapshots and bounded diagnostics remain independent'

    Stop-Process -Id $primary.Id
    $primary.WaitForExit()
    $primary = Start-Monitor $alias ($sourceArguments + ' --mini')
    Wait-Until { $script:mini = Find-View 'Mini agent sessions'; $null -ne $script:mini } 'recovery after crash'
    $duplicate = Start-Monitor $Executable $sourceArguments
    Assert-Secondary $duplicate
    (Find-Control $mini 'Dashboard').GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
    Wait-Until { $script:dashboard = Find-View 'Monitored chats'; $null -ne $script:dashboard } 'recovered dashboard'
    Close-Primary $dashboard
    $primary = Start-Monitor $Executable $sourceArguments
    Wait-Until { $script:dashboard = Find-View 'Monitored chats'; $null -ne $script:dashboard } 'relaunch after normal quit'
    Close-Primary $dashboard
    Write-Output 'PASS crash recovery and normal quit release the single-instance lock'
}
finally {
    foreach ($process in $processes) {
        if (-not $process.HasExited) { Stop-Process -Id $process.Id }
        $process.Dispose()
    }
    foreach ($file in @('workspace.yaml', 'events.jsonl', "inuse.$PID.lock")) { [IO.File]::Delete((Join-Path $session $file)) }
    foreach ($file in @('agent-session-monitor.json', 'agent-session-monitor.png')) { [IO.File]::Delete((Join-Path $output $file)) }
    [IO.File]::Delete($alias)
    foreach ($directory in @($session, $copilot, $scout, $other, $output, $fixture)) {
        if ([IO.Directory]::Exists($directory)) { [IO.Directory]::Delete($directory) }
    }
}
