param([ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version = '1.0.0')

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$release = Join-Path $root "artifacts\$Version"
$setup = Join-Path $release "AgentMonitor-$Version-win-x64-Setup.exe"
$product = '{952DB570-FD58-4A77-A60D-ED68FC37E032}_is1'
$userKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\$product"
$machineKey = "HKLM:\Software\Microsoft\Windows\CurrentVersion\Uninstall\$product"
if ((Test-Path -LiteralPath $userKey) -or (Test-Path -LiteralPath $machineKey)) {
    throw 'An installed Agent Monitor already uses the release product ID. Use a separate test account or VM.'
}
$test = Join-Path ([IO.Path]::GetTempPath()) ('AgentMonitor-installer-' + [guid]::NewGuid())
$install = Join-Path $test 'app'
$source = Join-Path $test 'empty-source'
$capture = Join-Path $test 'smoke'
$dataRoot = Join-Path $env:LOCALAPPDATA 'AgentMonitor'
$dataMarker = Join-Path $dataRoot ('installer-preservation-' + [guid]::NewGuid() + '.txt')
$links = @(
    (Join-Path ([Environment]::GetFolderPath('Programs')) 'Agent Monitor.lnk'),
    (Join-Path ([Environment]::GetFolderPath('Startup')) 'Agent Monitor.lnk'),
    (Join-Path ([Environment]::GetFolderPath('DesktopDirectory')) 'Agent Monitor.lnk')
)
$before = @{}
$savedLinks = @{}
foreach ($link in $links) {
    $before[$link] = if (Test-Path -LiteralPath $link) { (Get-FileHash -LiteralPath $link).Hash } else { $null }
    if ($before[$link]) { $savedLinks[$link] = [IO.File]::ReadAllBytes($link) }
}
$installed = $false

function Run-Installer([string]$path, [string]$arguments) {
    $process = Start-Process -FilePath $path -ArgumentList $arguments -PassThru
    try {
        if (-not $process.WaitForExit(120000)) { throw 'Installer operation timed out; inspect the test directory before cleanup.' }
        if ($process.ExitCode -ne 0) { throw "Installer operation failed: exit $($process.ExitCode)" }
    } finally { $process.Dispose() }
}

try {
    [IO.Directory]::CreateDirectory($source) | Out-Null
    [IO.Directory]::CreateDirectory($dataRoot) | Out-Null
    [IO.File]::WriteAllText($dataMarker, 'Preserve user data')
    Run-Installer $setup ('/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /NOICONS /TASKS="" /DIR="{0}" /LOG="{1}"' -f $install, (Join-Path $test 'install.log'))
    $installed = $true
    $registration = Get-ItemProperty -LiteralPath $userKey
    if ($registration.DisplayVersion -ne $Version -or (Test-Path -LiteralPath $machineKey)) { throw 'Installer scope/version is incorrect.' }
    $exe = Join-Path $install 'AgentMonitor.exe'
    if ((Get-FileHash -LiteralPath $exe).Hash -ne (Get-FileHash -LiteralPath (Join-Path $release 'AgentMonitor.exe')).Hash) {
        throw 'Installed executable differs from the published executable.'
    }
    foreach ($link in $links) {
        $after = if (Test-Path -LiteralPath $link) { (Get-FileHash -LiteralPath $link).Hash } else { $null }
        if ($after -ne $before[$link]) { throw "Silent no-icons test changed an existing shortcut: $link" }
    }
    if (@(Get-CimInstance Win32_Process -Filter "Name = 'AgentMonitor.exe'" | Where-Object { $_.ExecutablePath -eq $exe }).Count -ne 0) {
        throw 'Silent installation unexpectedly launched the monitor.'
    }
    $snapshot = & $exe --root $source --snapshot-json | Out-String | ConvertFrom-Json
    if ($LASTEXITCODE -ne 0 -or $snapshot.sessions.Count -ne 0 -or $snapshot.error) { throw 'Installed binary functional check failed.' }
    $process = Start-Process -FilePath $exe -ArgumentList ('--silent --root "{0}" --smoke-test "{1}"' -f $source, $capture) -PassThru
    try {
        if (-not $process.WaitForExit(35000) -or $process.ExitCode -ne 0) { throw 'Installed UI smoke test failed.' }
    } finally { if (-not $process.HasExited) { Stop-Process -Id $process.Id }; $process.Dispose() }
    $summary = Get-Content -LiteralPath (Join-Path $capture 'agent-monitor.json') -Raw | ConvertFrom-Json
    if (-not $summary.success) { throw 'Installed UI smoke result is unsuccessful.' }
    [IO.File]::WriteAllText((Join-Path $install 'user-created-file.txt'), 'Preserve non-package files')
    Run-Installer (Join-Path $install 'unins000.exe') '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART'
    $deadline = [DateTime]::UtcNow.AddSeconds(15)
    while ((Test-Path -LiteralPath (Join-Path $install 'unins000.exe')) -and [DateTime]::UtcNow -lt $deadline) {
        Start-Sleep -Milliseconds 100
    }
    $installed = $false
    if ((Test-Path -LiteralPath $userKey) -or (Test-Path -LiteralPath $exe)) { throw 'Uninstall left the product registered or executable installed.' }
    if (-not (Test-Path -LiteralPath $dataMarker) -or -not (Test-Path -LiteralPath (Join-Path $install 'user-created-file.txt'))) {
        throw 'Uninstall removed user data or a non-package file.'
    }
    foreach ($link in $links) {
        $after = if (Test-Path -LiteralPath $link) { (Get-FileHash -LiteralPath $link).Hash } else { $null }
        if ($after -ne $before[$link]) { throw "Uninstall changed an unrelated existing shortcut: $link" }
    }
    Write-Output 'PASS per-user install, exact payload, no silent autostart, working EXE/UI, clean uninstall, and user-data/shortcut preservation'
}
finally {
    if ($installed) {
        Write-Warning "Validation did not complete. Rolling back only the test installation at $install."
        $uninstaller = Join-Path $install 'unins000.exe'
        if (Test-Path -LiteralPath $uninstaller) {
            Run-Installer $uninstaller '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART'
        }
        foreach ($link in $links) {
            if ($savedLinks.ContainsKey($link)) { [IO.File]::WriteAllBytes($link, $savedLinks[$link]) }
            elseif (Test-Path -LiteralPath $link) {
                $shell = New-Object -ComObject WScript.Shell
                $shortcut = $shell.CreateShortcut($link)
                try {
                    if ($shortcut.TargetPath -eq (Join-Path $install 'AgentMonitor.exe')) { [IO.File]::Delete($link) }
                } finally {
                    [Runtime.InteropServices.Marshal]::FinalReleaseComObject($shortcut) | Out-Null
                    [Runtime.InteropServices.Marshal]::FinalReleaseComObject($shell) | Out-Null
                }
            }
        }
        Write-Warning "Inspect test logs at $test before targeted cleanup."
    } else {
        [IO.File]::Delete($dataMarker)
        foreach ($file in @('install.log', 'smoke\agent-monitor.json', 'smoke\agent-monitor.png', 'app\user-created-file.txt')) {
            [IO.File]::Delete((Join-Path $test $file))
        }
        foreach ($directory in @($capture, $source, $install, $test)) {
            if ([IO.Directory]::Exists($directory)) { [IO.Directory]::Delete($directory) }
        }
    }
}
