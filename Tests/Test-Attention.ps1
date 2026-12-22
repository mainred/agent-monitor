param([string]$Executable = (Join-Path $PSScriptRoot '..\publish\AgentSessionMonitor.exe'))

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class AttentionWindowTest {
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr window, uint message, IntPtr w, IntPtr l);
}
'@
$fixture = Join-Path ([IO.Path]::GetTempPath()) ('AgentSessionMonitor-attention-' + [guid]::NewGuid())
$scout = Join-Path $fixture 'scout'
$copilot = Join-Path $fixture 'copilot'
$scope = $scout.ToUpperInvariant() + "`0`0" + $copilot.ToUpperInvariant()
$sha = [Security.Cryptography.SHA256]::Create()
try { $hash = [BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($scope))).Replace('-', '') }
finally { $sha.Dispose() }
$historyFile = Join-Path $env:LOCALAPPDATA "AgentSessionMonitor\history-$hash.dat"
$attentionFile = Join-Path $env:LOCALAPPDATA "AgentSessionMonitor\attention-$hash.dat"
$directories = @{}
$utf8 = New-Object Text.UTF8Encoding($false)
$process = $null

function Wait-Until([scriptblock]$condition, [string]$message) {
    $deadline = [DateTime]::UtcNow.AddSeconds(20)
    do {
        if (& $condition) { return }
        Start-Sleep -Milliseconds 100
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Timed out: $message"
}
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
function Emit([string]$title, [string]$type, $data = @{}) {
    $line = @{type=$type; timestamp=[DateTimeOffset]::UtcNow.ToString('o'); data=$data} | ConvertTo-Json -Compress -Depth 5
    [IO.File]::AppendAllText((Join-Path $directories[$title] 'events.jsonl'), $line + "`n", $utf8)
}
function Grid() {
    return (Find-Control $script:attention 'Attention events').GetCurrentPattern([Windows.Automation.GridPattern]::Pattern)
}
function Cell([int]$row, [int]$column) {
    return (Grid).GetItem($row, $column).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value
}
function Start-Monitor() {
    $script:process = Start-Process -FilePath $Executable -ArgumentList ('--silent --mini --root "{0}" --copilot-root "{1}"' -f $scout, $copilot) -PassThru
    Wait-Until { $script:mini = Find-View 'Mini agent sessions'; $null -ne $script:mini } 'mini view'
}
function Show-Attention() {
    (Find-Control $script:mini 'Attention').GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
    Wait-Until { $script:attention = Find-View 'Attention events'; $null -ne $script:attention } 'attention list'
}
function Close-Monitor() {
    (Find-Control $script:attention 'Back from attention').GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
    Wait-Until { $script:mini = Find-View 'Mini agent sessions'; $null -ne $script:mini } 'return to mini'
    (Find-Control $script:mini 'Dashboard').GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
    Wait-Until { $script:dashboard = Find-View 'Monitored chats'; $null -ne $script:dashboard } 'dashboard'
    if (-not [AttentionWindowTest]::PostMessage([IntPtr]$script:dashboard.Current.NativeWindowHandle, 16, [IntPtr]::Zero, [IntPtr]::Zero) -or
        -not $script:process.WaitForExit(10000) -or $script:process.ExitCode -ne 0) { throw 'Monitor did not close cleanly' }
    $script:process.Dispose()
    $script:process = $null
}

try {
    [IO.Directory]::CreateDirectory($scout) | Out-Null
    foreach ($title in @('Approval fixture', 'Completion fixture', 'Failure fixture')) {
        $directory = Join-Path $copilot ([guid]::NewGuid().ToString())
        [IO.Directory]::CreateDirectory($directory) | Out-Null
        $directories[$title] = $directory
        [IO.File]::WriteAllText((Join-Path $directory 'workspace.yaml'), "client_name: github/autopilot`nname: $title`n", $utf8)
        [IO.File]::WriteAllText((Join-Path $directory "inuse.$PID.lock"), "$PID", $utf8)
        Emit $title 'user.message'
    }
    Start-Monitor
    $miniGrid = (Find-Control $mini 'Mini agent sessions').GetCurrentPattern([Windows.Automation.GridPattern]::Pattern)
    Wait-Until { $miniGrid.Current.RowCount -eq 3 } 'baseline sessions'
    Show-Attention
    if ((Grid).Current.RowCount -ne 0) { throw 'Historical startup state produced alerts' }
    (Find-Control $attention 'Back from attention').GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
    Wait-Until { $null -ne (Find-View 'Mini agent sessions') } 'mini again'
    Emit 'Approval fixture' 'permission.requested' @{requestId='approval'}
    Wait-Until {
        $notice = Find-Control $mini 'Latest unread attention'
        $null -ne $notice -and -not $notice.Current.IsOffscreen
    } 'unread session banner'
    if ($null -ne (Find-View 'Attention events')) { throw 'Alert stole focus by opening a window automatically' }
    Show-Attention
    Wait-Until { (Grid).Current.RowCount -eq 1 } 'approval alert'
    if ((Cell 0 1) -ne 'Approval fixture' -or (Cell 0 2) -ne 'Needs approval' -or (Cell 0 0) -ne 'NEW') { throw 'Approval was not attributed correctly' }
    Start-Sleep -Seconds 4
    if ((Grid).Current.RowCount -ne 1) { throw 'Repeated polls duplicated the wait alert' }
    Emit 'Completion fixture' 'session.task_complete' @{success=$true; summary='PRIVATE_SUMMARY'}
    Emit 'Failure fixture' 'session.error' @{message='PRIVATE_ERROR'}
    Emit 'Approval fixture' 'permission.completed' @{requestId='approval'}
    Emit 'Approval fixture' 'tool.execution_start' @{toolCallId='question';toolName='ask_user'}
    Wait-Until { (Grid).Current.RowCount -eq 4 } 'four attention categories'
    $reasons = @(0..3 | ForEach-Object { Cell $_ 2 })
    foreach ($reason in @('Completed', 'Needs approval', 'Needs your input', 'Failed')) {
        if ($reason -notin $reasons) { throw "Missing alert type: $reason" }
    }
    $sounds = (Find-Control $attention 'Sound alerts').GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern)
    $sounds.Toggle()
    if ($sounds.Current.ToggleState -ne [Windows.Automation.ToggleState]::Off) { throw 'Mute setting did not change' }
    Emit 'Approval fixture' 'tool.execution_complete' @{toolCallId='question'}
    Start-Sleep -Seconds 3
    Emit 'Approval fixture' 'permission.requested' @{requestId='approval-again'}
    Wait-Until { (Grid).Current.RowCount -eq 5 } 'muted alerts still recorded'
    (Grid).GetItem(0, 1).GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
    (Find-Control $attention 'Mark alert seen').GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
    Wait-Until { @(0..4 | Where-Object { (Cell $_ 0) -eq 'Seen' }).Count -eq 1 } 'explicit acknowledgment'
    Close-Monitor
    if (-not [IO.File]::Exists($attentionFile)) { throw 'Attention log was not persisted' }
    $encrypted = [Text.Encoding]::UTF8.GetString([IO.File]::ReadAllBytes($attentionFile))
    if ($encrypted.Contains('Approval fixture') -or $encrypted.Contains('PRIVATE_')) { throw 'Attention storage exposes plaintext metadata' }
    Start-Monitor
    Wait-Until {
        $notice = Find-Control $mini 'Latest unread attention'
        $null -ne $notice -and -not $notice.Current.IsOffscreen
    } 'unread banner restored'
    Show-Attention
    Wait-Until { (Grid).Current.RowCount -eq 5 } 'saved alerts restored'
    Start-Sleep -Seconds 4
    if ((Grid).Current.RowCount -ne 5) { throw 'Restart replayed an existing alert' }
    if (@(0..4 | Where-Object { (Cell $_ 0) -eq 'Seen' }).Count -ne 1) { throw 'Read state was not preserved' }
    if ((Find-Control $attention 'Sound alerts').GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Current.ToggleState -ne [Windows.Automation.ToggleState]::Off) {
        throw 'Sound preference did not persist'
    }
    (Find-Control $attention 'Mark all alerts seen').GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
    Wait-Until { @(0..4 | Where-Object { (Cell $_ 0) -ne 'Seen' }).Count -eq 0 } 'mark all read'
    Close-Monitor
    Write-Output 'PASS distinct attention reasons, exact session attribution, no repeated alerts, unread banner, mute, acknowledgments, encrypted persistence and restart deduplication'
}
finally {
    if ($null -ne $process) { if (-not $process.HasExited) { Stop-Process -Id $process.Id }; $process.Dispose() }
    [IO.File]::Delete($historyFile)
    [IO.File]::Delete($attentionFile)
    foreach ($directory in $directories.Values) {
        foreach ($file in @('workspace.yaml', 'events.jsonl', "inuse.$PID.lock")) { [IO.File]::Delete((Join-Path $directory $file)) }
        if ([IO.Directory]::Exists($directory)) { [IO.Directory]::Delete($directory) }
    }
    foreach ($directory in @($copilot, $scout, $fixture)) { if ([IO.Directory]::Exists($directory)) { [IO.Directory]::Delete($directory) } }
}
