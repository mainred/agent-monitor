param([string]$Executable = (Join-Path $PSScriptRoot '..\publish\AgentSessionMonitor.exe'))

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
$fixture = Join-Path ([IO.Path]::GetTempPath()) ('AgentSessionMonitor-copilot-' + [guid]::NewGuid())
$scout = Join-Path $fixture 'scout'
$copilot = Join-Path $fixture 'copilot'
$desktopId = [guid]::NewGuid().ToString()
$cliId = [guid]::NewGuid().ToString()
$desktop = Join-Path $copilot $desktopId
$cli = Join-Path $copilot $cliId
$created = New-Object 'Collections.Generic.List[string]'
$utf8 = New-Object Text.UTF8Encoding($false)
$process = $null

function Event-Line([string]$type, $data = @{}) {
    @{ type = $type; timestamp = [DateTimeOffset]::UtcNow.ToString('o'); data = $data } | ConvertTo-Json -Depth 6 -Compress
}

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
    $control = $window.FindFirst([Windows.Automation.TreeScope]::Descendants, $condition)
    if ($null -eq $control) { throw "Control not found: $name" }
    return $control
}

function Cell($grid, [int]$column) {
    $grid.GetItem(0, $column).GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value
}

try {
    foreach ($directory in @($scout, $desktop, $cli)) { [IO.Directory]::CreateDirectory($directory) | Out-Null }
    foreach ($entry in @(@{Directory=$desktop; Client='github/autopilot'; Title='Desktop fixture'}, @{Directory=$cli; Client='github/cli'; Title='CLI fixture'})) {
        $metadata = Join-Path $entry.Directory 'workspace.yaml'
        $events = Join-Path $entry.Directory 'events.jsonl'
        $lock = Join-Path $entry.Directory "inuse.$PID.lock"
        [IO.File]::WriteAllText($metadata, "client_name: $($entry.Client)`nname: $($entry.Title)`ncwd: C:\code\fixture`n", $utf8)
        [IO.File]::WriteAllText($lock, "$PID", $utf8)
        [IO.File]::WriteAllText($events, (Event-Line 'user.message') + "`n", $utf8)
        $created.Add($metadata); $created.Add($events); $created.Add($lock)
    }
    $process = Start-Process -FilePath $Executable -ArgumentList ('--root "{0}" --copilot-root "{1}"' -f $scout, $copilot) -PassThru
    Wait-Until { $process.Refresh(); $process.MainWindowHandle -ne [IntPtr]::Zero } 'monitor window'
    $window = [Windows.Automation.AutomationElement]::FromHandle($process.MainWindowHandle)
    $grid = (Find-Control $window 'Monitored chats').GetCurrentPattern([Windows.Automation.GridPattern]::Pattern)
    Wait-Until { $grid.Current.RowCount -eq 2 } 'both Copilot sources'
    $search = (Find-Control $window 'Search chat metadata').GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)
    $search.SetValue('GitHub Copilot')
    Wait-Until { $grid.Current.RowCount -eq 1 -and (Cell $grid 0) -eq 'GitHub Copilot' } 'desktop source filter'
    if ((Cell $grid 1) -ne 'Running' -or (Cell $grid 2) -ne 'Desktop fixture') { throw 'Incorrect desktop title or lifecycle state' }
    $null = Find-Control $window 'Open Copilot'
    $details = (Find-Control $window 'Selected chat ID and evidence').GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value
    if (-not $details.Contains($desktopId) -or -not $details.Contains('Copilot session metadata')) { throw 'Desktop source identity missing' }
    [IO.File]::WriteAllText((Join-Path $desktop 'workspace.yaml'), "client_name: github/autopilot`nname: Renamed desktop fixture`ncwd: C:\code\fixture`n", $utf8)
    Wait-Until { (Cell $grid 2) -eq 'Renamed desktop fixture' } 'saved title update'
    (Find-Control $window 'Active only').GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern).Toggle()
    [IO.File]::AppendAllText((Join-Path $desktop 'events.jsonl'), (Event-Line 'session.task_complete' @{success=$true;summary='PRIVATE_TEST_SUMMARY'}) + "`n", $utf8)
    Wait-Until { (Cell $grid 1) -eq 'Idle' } 'automatic task completion'
    $details = (Find-Control $window 'Selected chat ID and evidence').GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value
    if ($details.Contains('PRIVATE_TEST_SUMMARY')) { throw 'Completion summary leaked into displayed metadata' }
    $search.SetValue('Copilot CLI')
    Wait-Until { $grid.Current.RowCount -eq 1 -and (Cell $grid 0) -eq 'Copilot CLI' } 'CLI source filter'
    $null = Find-Control $window 'Show files'
    $refresh = Find-Control $window 'Refresh'
    $deadline = [DateTime]::UtcNow.AddSeconds(5)
    do {
        if (-not $refresh.Current.IsEnabled) { throw 'Background polling disabled Refresh' }
        Start-Sleep -Milliseconds 20
    } while ([DateTime]::UtcNow -lt $deadline)
    $process.CloseMainWindow() | Out-Null
    if (-not $process.WaitForExit(5000) -or $process.ExitCode -ne 0) { throw 'Monitor did not close cleanly' }
    Write-Output 'PASS Copilot desktop/CLI titles, source search, source buttons, live completion, and steady refresh'
}
finally {
    if ($null -ne $process) {
        if (-not $process.HasExited) { Stop-Process -Id $process.Id }
        $process.Dispose()
    }
    foreach ($file in $created) { [IO.File]::Delete($file) }
    foreach ($directory in @($desktop, $cli, $copilot, $scout, $fixture)) {
        if ([IO.Directory]::Exists($directory)) { [IO.Directory]::Delete($directory) }
    }
}
