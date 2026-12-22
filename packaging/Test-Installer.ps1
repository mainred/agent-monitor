param(
    [ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version = '1.1.0',
    [string]$PreviousInstaller
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$release = Join-Path $root "artifacts\$Version"
$setup = Join-Path $release "AgentSessionMonitor-$Version-win-x64-Setup.exe"
$publishedExe = Join-Path $release 'AgentSessionMonitor.exe'
$portable = Join-Path $release "AgentSessionMonitor-$Version-win-x64-portable.zip"
$requiredPayload = @(
    'AgentSessionMonitor.exe', 'README.md', 'PRIVACY.md', 'SECURITY.md', 'THIRD-PARTY-NOTICES.md',
    'docs\platform-aware-build-prompt.md',
    'docs\screenshots\overview.png',
    'docs\screenshots\mini-window.png',
    'docs\screenshots\dashboard.png',
    'docs\screenshots\session-history.png',
    'docs\screenshots\attention-alerts.png',
    'packaging\Release-Notes-1.1.0.md',
    'Notices\Microsoft.NETCore.App.Runtime.win-x64-LICENSE.txt',
    'Notices\Microsoft.WindowsDesktop.App.Runtime.win-x64-LICENSE.txt'
)
$optionalPayload = @(
    'Notices\Microsoft.NETCore.App.Runtime.win-x64-THIRD-PARTY-NOTICES.txt',
    'Notices\Microsoft.WindowsDesktop.App.Runtime.win-x64-THIRD-PARTY-NOTICES.txt'
)
$payloadDirectories = @('Notices', 'docs', 'docs\screenshots', 'packaging')
$payloadHashes = @{}
$product = '{952DB570-FD58-4A77-A60D-ED68FC37E032}_is1'
$userKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\$product"
$machineKeys = @(
    "HKLM:\Software\Microsoft\Windows\CurrentVersion\Uninstall\$product",
    "HKLM:\Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\$product"
)
if ((Test-Path -LiteralPath $userKey) -or @($machineKeys | Where-Object { Test-Path -LiteralPath $_ }).Count) {
    throw 'This product ID is already installed. Use a separate test account or VM, including for upgrade tests.'
}
foreach ($file in @($setup, $publishedExe, $portable)) {
    if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { throw "Required release asset missing: $file" }
}
if ($PreviousInstaller) {
    $PreviousInstaller = (Resolve-Path -LiteralPath $PreviousInstaller).ProviderPath
    if (-not (Test-Path -LiteralPath $PreviousInstaller -PathType Leaf)) { throw 'PreviousInstaller must be the v1.0.0 setup executable.' }
}

$testId = [guid]::NewGuid().ToString('N')
$test = Join-Path $root "artifacts\installer-validation-$testId"
$source = Join-Path $test 'empty-source'
$portableFixture = Join-Path $test 'unrelated-portable.exe'
$links = @()
foreach ($name in @('Agent Monitor.lnk', 'Agent Session Monitor.lnk')) {
    foreach ($folder in @('Programs', 'DesktopDirectory', 'Startup')) {
        $links += Join-Path ([Environment]::GetFolderPath($folder)) $name
    }
}
$originalLinks = @{}
$backupFiles = @{}
$fixtureHashes = @{}
$dataMarkers = @()
$createdFiles = @()
$createdDirectories = @($source)
$activeInstall = $null
$operationUncertain = $false
$completed = $false
$stage = 'preflight'
$shell = $null

function Get-Hash([string]$Path) {
    if (Test-Path -LiteralPath $Path -PathType Leaf) { (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash }
    else { '' }
}

function Read-PortableHashes {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $archive = [IO.Compression.ZipFile]::OpenRead($portable)
    $hashes = @{}
    try {
        foreach ($entry in $archive.Entries) {
            $name = $entry.FullName.Replace('/', '\')
            if ($entry.Name -eq '') {
                if ($name.TrimEnd('\') -notin $payloadDirectories) { throw "Unexpected portable directory: $name" }
                continue
            }
            if ($name -notin ($requiredPayload + $optionalPayload) -or $hashes.ContainsKey($name)) {
                throw "Unexpected or duplicate portable file: $name"
            }
            $stream = $entry.Open()
            $sha256 = [Security.Cryptography.SHA256]::Create()
            try { $hashes[$name] = [BitConverter]::ToString($sha256.ComputeHash($stream)).Replace('-', '') }
            finally { $sha256.Dispose(); $stream.Dispose() }
        }
        foreach ($name in $requiredPayload) {
            if (-not $hashes.ContainsKey($name)) { throw "Portable payload missing required file: $name" }
        }
        if ($hashes['AgentSessionMonitor.exe'] -ne (Get-Hash $publishedExe)) {
            throw 'Portable executable differs from the standalone release executable.'
        }
        return $hashes
    } finally { $archive.Dispose() }
}

function Read-Link([string]$Path) {
    $link = $shell.CreateShortcut($Path)
    try { [pscustomobject]@{ Target = $link.TargetPath; Arguments = $link.Arguments } }
    finally { [Runtime.InteropServices.Marshal]::FinalReleaseComObject($link) | Out-Null }
}

function Run-Installer([string]$Path, [string]$Arguments) {
    $process = Start-Process -FilePath $Path -ArgumentList $Arguments -PassThru
    try {
        if (-not $process.WaitForExit(120000)) {
            $script:operationUncertain = $true
            throw 'Installer operation timed out. No rollback or shortcut restoration will race the running installer; inspect the retained backups.'
        }
        if ($process.ExitCode -ne 0) { throw "Installer operation failed: exit $($process.ExitCode)" }
    } finally { $process.Dispose() }
}

function Assert-Data {
    foreach ($marker in $dataMarkers) {
        if (-not (Test-Path -LiteralPath $marker) -or [IO.File]::ReadAllText($marker) -ne $testId) {
            throw "Installer removed or changed a data-preservation fixture: $marker"
        }
    }
}

function Assert-LinkUnchanged([string]$Path, [string]$Hash) {
    $actual = Get-Hash $Path
    if ($actual -ne $Hash) {
        $observed = if ($actual) { $actual } else { '[missing]' }
        throw "[$stage] An unrelated shortcut changed: $Path (expected SHA256=$Hash; actual=$observed)"
    }
}

function Clear-TestLinks {
    foreach ($path in $links) {
        if (-not (Test-Path -LiteralPath $path)) { continue }
        $hash = Get-Hash $path
        $target = (Read-Link $path).Target
        $original = $originalLinks[$path]
        if (($original -and $hash -eq $original.Hash) -or
            $fixtureHashes.ContainsKey($hash) -or
            $target -eq $portableFixture -or
            ($target -and $target.StartsWith($test + '\', [StringComparison]::OrdinalIgnoreCase))) {
            [IO.File]::Delete($path)
        } else {
            throw "A shortcut changed outside this test; preserving it and the original backup: $path"
        }
    }
}

function Restore-Links {
    foreach ($path in $links) {
        $original = $originalLinks[$path]
        if ($original -and (Get-Hash $path) -eq $original.Hash) { continue }
        if (Test-Path -LiteralPath $path) {
            $hash = Get-Hash $path
            $target = (Read-Link $path).Target
            if (-not $fixtureHashes.ContainsKey($hash) -and $target -ne $portableFixture -and
                -not ($target -and $target.StartsWith($test + '\', [StringComparison]::OrdinalIgnoreCase))) {
                throw "Refusing to overwrite a concurrently changed shortcut. Original backup retained for: $path"
            }
            [IO.File]::Delete($path)
        }
        if ($original) {
            [IO.File]::WriteAllBytes($path, [IO.File]::ReadAllBytes($backupFiles[$path]))
            Assert-LinkUnchanged $path $original.Hash
        }
    }
}

function Write-UnrelatedLink([string]$Path) {
    $link = $shell.CreateShortcut($Path)
    try {
        $link.TargetPath = $portableFixture
        $link.Arguments = '--mini'
        $link.Save()
    } finally { [Runtime.InteropServices.Marshal]::FinalReleaseComObject($link) | Out-Null }
    $hash = Get-Hash $Path
    $fixtureHashes[$hash] = $true
    return $hash
}

function Assert-Installed([string]$Install) {
    $registration = Get-ItemProperty -LiteralPath $userKey
    if ($registration.DisplayVersion -ne $Version -or $registration.DisplayName -ne 'Agent Session Monitor' -or
        @($machineKeys | Where-Object { Test-Path -LiteralPath $_ }).Count) {
        throw 'Installer product name, per-user scope, or version is incorrect.'
    }
    if ($registration.InstallLocation.TrimEnd('\') -ne $Install.TrimEnd('\')) { throw 'Upgrade did not retain the managed installation directory.' }
    $exe = Join-Path $Install 'AgentSessionMonitor.exe'
    if ((Get-Hash $exe) -ne (Get-Hash $publishedExe)) { throw 'Installed executable differs from the published executable.' }
    foreach ($name in $payloadHashes.Keys) {
        if ((Get-Hash (Join-Path $Install $name)) -ne $payloadHashes[$name]) {
            throw "Installed payload missing or differs from portable release: $name"
        }
    }
    if (Test-Path -LiteralPath (Join-Path $Install 'AgentMonitor.exe')) { throw 'The obsolete installed executable remains after upgrade.' }
    if (@(Get-CimInstance Win32_Process -Filter "Name = 'AgentMonitor.exe' OR Name = 'AgentSessionMonitor.exe'" |
        Where-Object { $_.ExecutablePath -and $_.ExecutablePath.StartsWith($Install + '\', [StringComparison]::OrdinalIgnoreCase) }).Count) {
        throw 'Silent installation unexpectedly launched the monitor.'
    }
    Assert-Data
}

function Test-InstalledUI([string]$Install, [string]$Capture) {
    $exe = Join-Path $Install 'AgentSessionMonitor.exe'
    $snapshot = & $exe --root $source --snapshot-json | Out-String | ConvertFrom-Json
    if ($LASTEXITCODE -ne 0 -or $snapshot.sessions.Count -ne 0 -or $snapshot.error) { throw 'Installed binary functional check failed.' }
    $process = Start-Process -FilePath $exe -ArgumentList ('--silent --root "{0}" --smoke-test "{1}"' -f $source, $Capture) -PassThru
    try {
        if (-not $process.WaitForExit(35000) -or $process.ExitCode -ne 0) { throw 'Installed UI smoke test failed.' }
    } finally {
        if (-not $process.HasExited) { Stop-Process -Id $process.Id }
        $process.Dispose()
    }
    $summary = Get-Content -LiteralPath (Join-Path $Capture 'agent-session-monitor.json') -Raw | ConvertFrom-Json
    if (-not $summary.success) { throw 'Installed UI smoke result is unsuccessful.' }
}

function Test-UninstallLogComplete([string]$Content, [bool]$Legacy) {
    return $Content -and
        ($Legacy -or $Content.Contains('AgentSessionMonitor: shortcut preservation complete.')) -and
        $Content -match 'Log closed\.\s*\z'
}

function Uninstall-Test([string]$Install, [switch]$Rollback) {
    $suffix = if ($Rollback) { '-rollback-uninstall.log' } else { '-uninstall.log' }
    $log = Join-Path $test ((Split-Path -Leaf $Install) + $suffix)
    if (Test-Path -LiteralPath $log) { throw "Refusing to overwrite an uninstall log: $log" }
    $registration = Get-ItemProperty -LiteralPath $userKey -ErrorAction SilentlyContinue
    $legacy = $registration -and $registration.DisplayVersion -eq '1.0.0'
    $script:operationUncertain = $true
    Run-Installer (Join-Path $Install 'unins000.exe') ('/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /LOG="{0}"' -f $log)
    # Inno's launcher exits before its worker finishes; deleting unins000.exe
    # is also too early. Wait through usPostUninstall and closing the worker log.
    $deadline = [DateTime]::UtcNow.AddSeconds(120)
    $workerFinished = $false
    while ([DateTime]::UtcNow -lt $deadline) {
        if (Test-Path -LiteralPath $log) {
            $content = Get-Content -LiteralPath $log -Raw
            if (Test-UninstallLogComplete $content $legacy) {
                $workerFinished = $true
                break
            }
        }
        Start-Sleep -Milliseconds 100
    }
    if (-not $workerFinished) {
        throw "[$stage] Uninstall worker completion was not confirmed. No shortcut restoration or test cleanup will race it. Inspect $log."
    }
    $script:operationUncertain = $false
    if ((Test-Path -LiteralPath $userKey) -or (Test-Path -LiteralPath (Join-Path $Install 'unins000.exe')) -or
        (Test-Path -LiteralPath (Join-Path $Install 'AgentSessionMonitor.exe')) -or
        (Test-Path -LiteralPath (Join-Path $Install 'AgentMonitor.exe'))) { throw 'Uninstall left the product registered or installed.' }
    foreach ($name in $payloadHashes.Keys) {
        if (Test-Path -LiteralPath (Join-Path $Install $name)) { throw "Uninstall left a packaged file: $name" }
    }
    $script:activeInstall = $null
    Assert-Data
}

$payloadHashes = Read-PortableHashes
$shell = New-Object -ComObject WScript.Shell
try {
    [IO.Directory]::CreateDirectory($source) | Out-Null
    for ($i = 0; $i -lt $links.Count; $i++) {
        $path = $links[$i]
        if (Test-Path -LiteralPath $path) {
            $backup = Join-Path $test "original-shortcut-$i.lnk"
            [IO.File]::WriteAllBytes($backup, [IO.File]::ReadAllBytes($path))
            $backupFiles[$path] = $backup
            $originalLinks[$path] = @{ Hash = Get-Hash $backup }
            Assert-LinkUnchanged $path $originalLinks[$path].Hash
        }
    }
    foreach ($directory in @('AgentMonitor', 'AgentSessionMonitor')) {
        $dataRoot = Join-Path $env:LOCALAPPDATA $directory
        [IO.Directory]::CreateDirectory($dataRoot) | Out-Null
        $marker = Join-Path $dataRoot "installer-preservation-$testId.txt"
        $dataMarkers += $marker
        [IO.File]::WriteAllText($marker, $testId)
    }
    [IO.File]::WriteAllText($portableFixture, 'Inert unrelated-shortcut target; never execute.')
    $createdFiles += $portableFixture
    $scenarios = @('clean')
    if ($PreviousInstaller) { $scenarios += @('upgrade-owned', 'upgrade-unrelated') }
    foreach ($scenario in $scenarios) {
        $stage = "$scenario preparation"
        $install = Join-Path $test $scenario
        $capture = Join-Path $test "$scenario-smoke"
        $settings = Join-Path $install "installer-test-settings-$testId.json"
        $log = Join-Path $test "$scenario-install.log"
        $createdDirectories += @($install, $capture)
        $createdDirectories += @($payloadDirectories | ForEach-Object { Join-Path $install $_ })
        $createdFiles += @($settings, $log, (Join-Path $test "$scenario-uninstall.log"), (Join-Path $capture 'agent-session-monitor.json'), (Join-Path $capture 'agent-session-monitor.png'))
        $unrelated = @{}
        if ($scenario -ne 'clean') {
            Clear-TestLinks
            $previousLog = Join-Path $test "$scenario-previous.log"
            $createdFiles += $previousLog
            $activeInstall = $install
            $stage = "$scenario previous install"
            Run-Installer $PreviousInstaller ('/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /TASKS="startmenuicon,desktopicon,startup" /DIR="{0}" /LOG="{1}"' -f $install, $previousLog)
            $previous = Get-ItemProperty -LiteralPath $userKey
            if ($previous.DisplayVersion -ne '1.0.0' -or $previous.InstallLocation.TrimEnd('\') -ne $install) {
                throw 'PreviousInstaller must install v1.0.0 with the unchanged product ID at the isolated test path.'
            }
            for ($i = 0; $i -lt 3; $i++) {
                if (-not (Test-Path -LiteralPath $links[$i]) -or (Read-Link $links[$i]).Target -ne (Join-Path $install 'AgentMonitor.exe')) {
                    throw 'Previous installer did not create its expected managed shortcuts.'
                }
            }
            [IO.File]::WriteAllText($settings, '{"fixture":"preserve settings"}')
            if ($scenario -eq 'upgrade-unrelated') {
                $unrelated[$links[2]] = Write-UnrelatedLink $links[2]
                $unrelated[$links[5]] = Write-UnrelatedLink $links[5]
            }
            # Omit /DIR and /TASKS to test remembered location and explicit previous opt-ins.
            $stage = "$scenario upgrade"
            Run-Installer $setup ('/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /LOG="{0}"' -f $log)
        } else {
            $activeInstall = $install
            $stage = "$scenario install"
            Run-Installer $setup ('/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /NOICONS /TASKS="" /DIR="{0}" /LOG="{1}"' -f $install, $log)
            [IO.File]::WriteAllText($settings, '{"fixture":"preserve settings"}')
        }
        $stage = "$scenario post-install verification"
        Assert-Installed $install
        if ([IO.File]::ReadAllText($settings) -ne '{"fixture":"preserve settings"}') { throw 'Upgrade changed non-package settings.' }
        if ($scenario -eq 'clean') {
            foreach ($path in $links) {
                Assert-LinkUnchanged $path $(if ($originalLinks[$path]) { $originalLinks[$path].Hash } else { $null })
            }
        } else {
            for ($i = 0; $i -lt 6; $i++) {
                $path = $links[$i]
                if ($unrelated.ContainsKey($path)) { Assert-LinkUnchanged $path $unrelated[$path]; continue }
                if ($i -lt 3) {
                    if (Test-Path -LiteralPath $path) { throw "Obsolete managed shortcut remains: $path" }
                } else {
                    if (-not (Test-Path -LiteralPath $path)) { throw "Upgraded shortcut missing: $path" }
                    $link = Read-Link $path
                    if ($link.Target -ne (Join-Path $install 'AgentSessionMonitor.exe') -or $link.Arguments -ne '--mini') {
                        throw "Upgraded shortcut target or arguments are incorrect: $path"
                    }
                }
            }
        }
        $stage = "$scenario smoke"
        Test-InstalledUI $install $capture
        $stage = "$scenario uninstall"
        Uninstall-Test $install
        $stage = "$scenario post-uninstall verification"
        if ([IO.File]::ReadAllText($settings) -ne '{"fixture":"preserve settings"}') { throw 'Uninstall changed non-package settings.' }
        foreach ($path in $links) {
            if ($scenario -eq 'clean') {
                Assert-LinkUnchanged $path $(if ($originalLinks[$path]) { $originalLinks[$path].Hash } else { $null })
            } elseif ($unrelated.ContainsKey($path)) {
                Assert-LinkUnchanged $path $unrelated[$path]
            } elseif (Test-Path -LiteralPath $path) { throw "Uninstall left a managed shortcut: $path" }
        }
        Write-Output "PASS $scenario`: per-user registration, exact EXE/docs/notices, isolated smoke checks, data/settings and shortcut preservation"
    }
    $completed = $true
}
finally {
    try {
        if ($operationUncertain) {
            Write-Warning "Installer may still be running. Test files and original shortcut backups retained at $test. Restore only after it exits."
        } else {
            try {
                if ($activeInstall) {
                    $registered = Get-ItemProperty -LiteralPath $userKey -ErrorAction SilentlyContinue
                    if ($registered -and $registered.InstallLocation.TrimEnd('\') -ne $activeInstall) {
                        throw "Product registration changed outside this test. Inspect backups at $test."
                    }
                    if (Test-Path -LiteralPath (Join-Path $activeInstall 'unins000.exe')) {
                        $stage = 'rollback uninstall'
                        Uninstall-Test $activeInstall -Rollback
                    }
                }
            } finally {
                if (-not $operationUncertain) {
                    $stage = 'restoring original shortcuts'
                    Restore-Links
                }
                else {
                    Write-Warning "Rollback may still be running. Original shortcut backups retained at $test; restore only after it exits."
                }
            }
            foreach ($marker in $dataMarkers) { [IO.File]::Delete($marker) }
            if ($completed) {
                foreach ($file in @($createdFiles) + @($backupFiles.Values)) { [IO.File]::Delete($file) }
                foreach ($directory in ($createdDirectories | Sort-Object -Unique | Sort-Object Length -Descending)) {
                    if ([IO.Directory]::Exists($directory)) { [IO.Directory]::Delete($directory) }
                }
                [IO.Directory]::Delete($test)
            } else {
                Write-Warning "Validation failed; shortcuts restored. Inspect retained logs/backups at $test before targeted cleanup."
            }
        }
    } finally { [Runtime.InteropServices.Marshal]::FinalReleaseComObject($shell) | Out-Null }
}
