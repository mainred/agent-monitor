param([string]$Executable = (Join-Path $PSScriptRoot '..\publish\AgentSessionMonitor.exe'))

$ErrorActionPreference = 'Stop'
$account = [Security.Principal.WindowsIdentity]::GetCurrent()
try { $lockName = 'Local\AgentMonitor.Desktop.{0}.{1}.Instance' -f $account.User.Value, (Get-Process -Id $PID).SessionId }
finally { $account.Dispose() }
$existing = $null
if ([Threading.Mutex]::TryOpenExisting($lockName, [ref]$existing)) {
    $existing.Dispose()
    throw 'Quit Agent Session Monitor before running this interactive fixture test.'
}
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class HistoryWindowTest {
    [DllImport("user32.dll", SetLastError = true)] public static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
}
'@
$fixture = Join-Path ([IO.Path]::GetTempPath()) ('AgentSessionMonitor-history-' + [guid]::NewGuid())
$scout = Join-Path $fixture 'scout'
$copilot = Join-Path $fixture 'copilot'
$scope = $scout.ToUpperInvariant() + "`0`0" + $copilot.ToUpperInvariant()
$sha = [Security.Cryptography.SHA256]::Create()
try { $hash = [BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($scope))).Replace('-', '') }
finally { $sha.Dispose() }
$historyFile = Join-Path $env:LOCALAPPDATA "AgentSessionMonitor\history-$hash.dat"
$attentionFile = Join-Path $env:LOCALAPPDATA "AgentSessionMonitor\attention-$hash.dat"
$legacyHistoryFile = Join-Path $env:LOCALAPPDATA "AgentMonitor\history-$hash.dat"
$legacyAttentionFile = Join-Path $env:LOCALAPPDATA "AgentMonitor\attention-$hash.dat"
$createdLegacy = $false
$session = Join-Path $copilot ([guid]::NewGuid().ToString())
$stale = Join-Path $copilot ([guid]::NewGuid().ToString())
$utf8 = New-Object Text.UTF8Encoding($false)
$process = $null

function Wait-Until([scriptblock]$condition, [string]$message) {
    $deadline = [DateTime]::UtcNow.AddSeconds(20)
    do {
        if ($null -ne $script:dashboard) {
            $element = Find-Control $script:dashboard 'Monitored chats'
            if ($null -ne $element) { $script:grid = $element.GetCurrentPattern([Windows.Automation.GridPattern]::Pattern) }
        }
        if (& $condition) { return }
        Start-Sleep -Milliseconds 100
    } while ([DateTime]::UtcNow -lt $deadline)
    if ($null -ne $script:grid) {
        Write-Output "History grid row count: $($script:grid.Current.RowCount)"
        for ($row = 0; $row -lt $script:grid.Current.RowCount; $row++) {
            Write-Output ("History row ${row}: " + ((0..5 | ForEach-Object { Cell $script:grid $row $_ }) -join ' | '))
        }
        if ($null -ne $script:search) { Write-Output ("Search: " + $script:search.Current.Value) }
        $diagnostic = & $Executable --root $scout --copilot-root $copilot --snapshot-json | Out-String | ConvertFrom-Json
        $diagnostic.sessions | Select-Object title, status, activity, turnStarted, lastActivity, dataWarning | Format-List | Out-String | Write-Output
    }
    throw "Timed out: $message"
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

function Event-Line([string]$type, $data = @{}) {
    @{type=$type; timestamp=[DateTimeOffset]::UtcNow.ToString('o'); data=$data} | ConvertTo-Json -Compress
}

function Cell($grid, [int]$row, [int]$column) {
    return $grid.GetItem($row, $column).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value
}

try {
    foreach ($directory in @($scout, $session, $stale)) { [IO.Directory]::CreateDirectory($directory) | Out-Null }
    foreach ($entry in @(@{Path=$session;Title='History fixture'}, @{Path=$stale;Title='Stale fixture'})) {
        [IO.File]::WriteAllText((Join-Path $entry.Path 'workspace.yaml'), "client_name: github/autopilot`nname: $($entry.Title)`n", $utf8)
        [IO.File]::WriteAllText((Join-Path $entry.Path "inuse.$PID.lock"), "$PID", $utf8)
        [IO.File]::WriteAllText((Join-Path $entry.Path 'events.jsonl'), (Event-Line 'user.message') + "`n", $utf8)
    }
    $events = Join-Path $session 'events.jsonl'
    $process = Start-Process -FilePath $Executable -ArgumentList ('--silent --mini --root "{0}" --copilot-root "{1}"' -f $scout, $copilot) -PassThru
    Wait-Until { $script:mini = Find-View 'Mini agent sessions'; $null -ne $script:mini } 'mini view'
    $miniGrid = (Find-Control $mini 'Mini agent sessions').GetCurrentPattern([Windows.Automation.GridPattern]::Pattern)
    Wait-Until { $miniGrid.Current.RowCount -eq 2 } 'two active sessions'
    [IO.File]::Delete((Join-Path $stale 'events.jsonl'))
    Wait-Until {
        $miniGrid.Current.RowCount -eq 2 -and (Cell $miniGrid 1 1) -eq 'Stale fixture' -and
        (Cell $miniGrid 1 2) -match 'stale'
    } 'stale session sorted last'
    (Find-Control $mini 'Dashboard').GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
    Wait-Until { $script:dashboard = Find-View 'Monitored chats'; $null -ne $script:dashboard } 'dashboard'
    $dashboardSearch = (Find-Control $dashboard 'Search chat metadata').GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)
    $dashboardSearch.SetValue('fixture')
    (Find-Control $dashboard 'Session history').GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
    Wait-Until { $null -ne (Find-Control $dashboard 'Back to dashboard') } 'history navigation'
    $grid = (Find-Control $dashboard 'Monitored chats').GetCurrentPattern([Windows.Automation.GridPattern]::Pattern)
    $search = (Find-Control $dashboard 'Search chat metadata').GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)
    $search.SetValue('History fixture')
    Wait-Until { $grid.Current.RowCount -eq 1 -and (Cell $grid 0 1) -eq 'Running' } 'running history record'
    [IO.File]::AppendAllText($events, (Event-Line 'session.task_complete' @{success=$true}) + "`n", $utf8)
    Wait-Until { $grid.Current.RowCount -eq 1 -and (Cell $grid 0 1) -eq 'Completed' } 'completed run history'
    if ((Cell $grid 0 3) -eq 'Not observed' -or (Cell $grid 0 4) -eq 'Not observed') { throw 'Run start/end timestamps missing' }
    if ((Cell $grid 0 5) -ne 'Observed') { throw 'Observed run mislabeled as imported history' }
    Start-Sleep -Milliseconds 50
    [IO.File]::AppendAllText($events, (Event-Line 'user.message') + "`n", $utf8)
    Wait-Until { $grid.Current.RowCount -eq 2 -and (Cell $grid 0 1) -eq 'Running' } 'second turn retains previous run'
    [IO.File]::AppendAllText($events, (Event-Line 'session.error' @{message='PRIVATE_ERROR'}) + "`n", $utf8)
    try {
        Wait-Until { $grid.Current.RowCount -eq 2 -and (Cell $grid 0 1) -eq 'Failed' } 'failed run outcome'
    }
    catch {
        for ($row = 0; $row -lt $grid.Current.RowCount; $row++) {
            Write-Output ("History row ${row}: " + ((0..5 | ForEach-Object { Cell $grid $row $_ }) -join ' | '))
        }
        throw
    }
    if ((Cell $grid 1 1) -ne 'Completed') { throw 'Previous completed run was lost' }
    $details = (Find-Control $dashboard 'Selected chat ID and evidence').GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value
    if (-not $details.Contains('Run #') -or -not $details.Contains('Started:') -or $details.Contains('PRIVATE_ERROR')) {
        throw 'Run details missing or leaking error content'
    }
    if ($null -eq (Find-Control $dashboard 'Open Copilot')) { throw 'Run history lost its session action' }
    (Find-Control $dashboard 'Back to dashboard').GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
    Wait-Until { $null -ne (Find-Control $dashboard 'Active only') -and $grid.Current.RowCount -eq 1 -and
        $dashboardSearch.Current.Value -eq 'fixture' } 'normal session view and search restored'
    if (-not [HistoryWindowTest]::PostMessage([IntPtr]$dashboard.Current.NativeWindowHandle, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero)) {
        throw 'Could not close fixture monitor'
    }
    if (-not $process.WaitForExit(10000) -or $process.ExitCode -ne 0) { throw 'Fixture monitor did not close cleanly' }
    $process.Dispose()
    $process = $null
    $script:dashboard = $script:grid = $script:search = $null
    if (-not [IO.File]::Exists($historyFile)) { throw 'History was not saved' }
    if ([Text.Encoding]::UTF8.GetString([IO.File]::ReadAllBytes($historyFile)).Contains('History fixture')) {
        throw 'Session title stored as plaintext'
    }
    if ((Test-Path -LiteralPath $legacyHistoryFile) -or (Test-Path -LiteralPath $legacyAttentionFile)) {
        throw 'Migration test must not replace existing legacy data.'
    }
    [IO.Directory]::CreateDirectory((Split-Path -Parent $legacyHistoryFile)) | Out-Null
    Copy-Item -LiteralPath $historyFile -Destination $legacyHistoryFile
    Copy-Item -LiteralPath $attentionFile -Destination $legacyAttentionFile
    $createdLegacy = $true
    $legacyHistoryHash = (Get-FileHash -LiteralPath $legacyHistoryFile).Hash
    $legacyAttentionHash = (Get-FileHash -LiteralPath $legacyAttentionFile).Hash
    [IO.File]::Delete($historyFile)
    [IO.File]::Delete($attentionFile)
    [IO.File]::Delete($events)
    $process = Start-Process -FilePath $Executable -ArgumentList ('--silent --mini --root "{0}" --copilot-root "{1}"' -f $scout, $copilot) -PassThru
    Wait-Until { $script:mini = Find-View 'Mini agent sessions'; $null -ne $script:mini } 'restart in mini view'
    (Find-Control $mini 'Session history').GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
    Wait-Until { $script:dashboard = Find-View 'Back to dashboard'; $null -ne $script:dashboard } 'direct history from mini'
    $search = (Find-Control $dashboard 'Search chat metadata').GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)
    $search.SetValue('History fixture')
    Wait-Until { $grid.Current.RowCount -eq 2 -and (Cell $grid 0 1) -eq 'Failed' -and
        (Cell $grid 1 1) -eq 'Completed' } 'restored history without the source journal'
    Wait-Until { (Test-Path -LiteralPath $historyFile) -and (Test-Path -LiteralPath $attentionFile) } 'renamed data directory migration'
    if ((Get-FileHash -LiteralPath $legacyHistoryFile).Hash -ne $legacyHistoryHash -or
        (Get-FileHash -LiteralPath $legacyAttentionFile).Hash -ne $legacyAttentionHash) {
        throw 'Migration modified the legacy history or alerts.'
    }
    if (-not [HistoryWindowTest]::PostMessage([IntPtr]$dashboard.Current.NativeWindowHandle, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero) -or
        -not $process.WaitForExit(10000) -or $process.ExitCode -ne 0) { throw 'Restarted fixture did not close cleanly' }
    Write-Output 'PASS history navigation, encrypted persistence and non-destructive migration from Agent Monitor'
}
finally {
    if ($null -ne $process) {
        if (-not $process.HasExited) { Stop-Process -Id $process.Id }
        $process.Dispose()
    }
    [IO.File]::Delete($historyFile)
    [IO.File]::Delete($attentionFile)
    if ($createdLegacy) {
        [IO.File]::Delete($legacyHistoryFile)
        [IO.File]::Delete($legacyAttentionFile)
    }
    foreach ($directory in @($session, $stale)) {
        foreach ($file in @('workspace.yaml', 'events.jsonl', "inuse.$PID.lock")) { [IO.File]::Delete((Join-Path $directory $file)) }
    }
    foreach ($directory in @($session, $stale, $copilot, $scout, $fixture)) {
        if ([IO.Directory]::Exists($directory)) { [IO.Directory]::Delete($directory) }
    }
}
