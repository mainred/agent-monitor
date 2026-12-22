param(
    [ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version = '1.1.0',
    [string]$InnoCompiler = 'ISCC.exe'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$artifacts = Join-Path $root 'artifacts'
$staging = Join-Path $artifacts "build-$Version"
$publish = Join-Path $staging 'publish'
$payload = Join-Path $staging 'portable'
$release = Join-Path $artifacts $Version
$documentationFiles = @(
    'README.md', 'PRIVACY.md', 'SECURITY.md', 'THIRD-PARTY-NOTICES.md',
    'docs\platform-aware-build-prompt.md',
    'docs\screenshots\overview.png',
    'docs\screenshots\mini-window.png',
    'docs\screenshots\dashboard.png',
    'docs\screenshots\session-history.png',
    'docs\screenshots\attention-alerts.png',
    'packaging\Release-Notes-1.1.0.md'
)
if (Test-Path -LiteralPath $release) { throw "Release directory already exists: $release. Use a clean staging checkout." }
if (Test-Path -LiteralPath $staging) { throw "Version-scoped build staging already exists: $staging. Use a clean staging checkout." }
foreach ($name in $documentationFiles) {
    if (-not (Test-Path -LiteralPath (Join-Path $root $name) -PathType Leaf)) { throw "Required offline documentation missing: $name" }
}
$compiler = (Get-Command $InnoCompiler -ErrorAction Stop).Source
[IO.Directory]::CreateDirectory($release) | Out-Null
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'

Push-Location $root
try {
    dotnet run --project .\Tests\AgentSessionMonitor.Tests.csproj
    if ($LASTEXITCODE -ne 0) { throw 'Synthetic tests failed.' }
    dotnet publish .\AgentSessionMonitor.csproj -c Release -r win-x64 --self-contained true `
        -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:DebugType=None -p:DebugSymbols=false -p:Deterministic=true `
        -p:ContinuousIntegrationBuild=true -p:EmbedUntrackedSources=false `
        -p:PublishRepositoryUrl=false -p:IncludeSourceRevisionInInformationalVersion=false `
        "-p:Version=$Version" "-p:InformationalVersion=$Version" "-p:PathMap=$root=C:\_src\agent-session-monitor" `
        -o $publish --nologo --verbosity quiet
    if ($LASTEXITCODE -ne 0) { throw 'Release publish failed.' }

    $files = @(Get-ChildItem -LiteralPath $publish -Force)
    if ($files.Count -ne 1 -or $files[0].PSIsContainer -or $files[0].Name -ne 'AgentSessionMonitor.exe') {
        throw 'Unexpected publish output. Only the single executable may enter the payload.'
    }
    [IO.Directory]::CreateDirectory((Join-Path $payload 'Notices')) | Out-Null
    Copy-Item -LiteralPath (Join-Path $publish 'AgentSessionMonitor.exe') -Destination $payload
    foreach ($name in $documentationFiles) {
        $destination = Join-Path $payload $name
        [IO.Directory]::CreateDirectory((Split-Path -Parent $destination)) | Out-Null
        Copy-Item -LiteralPath (Join-Path $root $name) -Destination $destination
    }
    $assets = Get-Content -LiteralPath (Join-Path $root 'obj\project.assets.json') -Raw | ConvertFrom-Json
    foreach ($package in @('Microsoft.NETCore.App.Runtime.win-x64', 'Microsoft.WindowsDesktop.App.Runtime.win-x64')) {
        $dependency = $assets.project.frameworks.PSObject.Properties |
            ForEach-Object { $_.Value.downloadDependencies } |
            Where-Object { $_.name -eq $package } | Select-Object -First 1
        if ($null -eq $dependency -or $dependency.version -notmatch '^\[(?<version>[0-9A-Za-z.+-]+),\s*\k<version>\]$') {
            throw "Exact runtime package version missing from assets: $package"
        }
        $packageVersion = $Matches.version
        $packageDirectory = $null
        foreach ($folder in $assets.packageFolders.PSObject.Properties.Name) {
            $candidate = Join-Path $folder ($package.ToLowerInvariant() + '\' + $packageVersion)
            if (Test-Path -LiteralPath $candidate) { $packageDirectory = $candidate; break }
        }
        if ($null -eq $packageDirectory) { throw "Runtime package not found: $package" }
        $license = Get-ChildItem -LiteralPath $packageDirectory -File | Where-Object { $_.Name -in @('LICENSE', 'LICENSE.TXT') } | Select-Object -First 1
        if ($null -eq $license) { throw "Runtime license missing: $package" }
        Copy-Item -LiteralPath $license.FullName -Destination (Join-Path $payload "Notices\$package-LICENSE.txt")
        $notice = Join-Path $packageDirectory 'THIRD-PARTY-NOTICES.TXT'
        if (Test-Path -LiteralPath $notice) {
            Copy-Item -LiteralPath $notice -Destination (Join-Path $payload "Notices\$package-THIRD-PARTY-NOTICES.txt")
        }
    }
    $requiredPayload = @(
        'AgentSessionMonitor.exe',
        'Notices\Microsoft.NETCore.App.Runtime.win-x64-LICENSE.txt',
        'Notices\Microsoft.WindowsDesktop.App.Runtime.win-x64-LICENSE.txt'
    ) + $documentationFiles
    $optionalPayload = @(
        'Notices\Microsoft.NETCore.App.Runtime.win-x64-THIRD-PARTY-NOTICES.txt',
        'Notices\Microsoft.WindowsDesktop.App.Runtime.win-x64-THIRD-PARTY-NOTICES.txt'
    )
    $payloadFiles = @(Get-ChildItem -LiteralPath $payload -Recurse -File -Force |
        ForEach-Object { $_.FullName.Substring($payload.Length + 1) })
    if (@($requiredPayload | Where-Object { $_ -notin $payloadFiles }).Count -or
        @($payloadFiles | Where-Object { $_ -notin ($requiredPayload + $optionalPayload) }).Count) {
        throw 'Portable payload differs from the explicit file allowlist.'
    }
    $expectedDirectories = @('Notices', 'docs', 'docs\screenshots', 'packaging')
    $payloadDirectories = @(Get-ChildItem -LiteralPath $payload -Recurse -Directory -Force |
        ForEach-Object { $_.FullName.Substring($payload.Length + 1) })
    if (@(Compare-Object $expectedDirectories $payloadDirectories).Count) {
        throw 'Unexpected directory in portable payload.'
    }
    Copy-Item -LiteralPath (Join-Path $payload 'AgentSessionMonitor.exe') -Destination (Join-Path $release 'AgentSessionMonitor.exe')
    $notices = foreach ($notice in (Get-ChildItem -LiteralPath (Join-Path $payload 'Notices') -File | Sort-Object Name)) {
        "===== $($notice.Name) =====`r`n" + [IO.File]::ReadAllText($notice.FullName)
    }
    [IO.File]::WriteAllText((Join-Path $release 'THIRD-PARTY-NOTICES.txt'), ($notices -join "`r`n`r`n"), [Text.UTF8Encoding]::new($false))
    Compress-Archive -Path (Join-Path $payload '*') -DestinationPath (Join-Path $release "AgentSessionMonitor-$Version-win-x64-portable.zip")
    & $compiler /Qp "/DAppVersion=$Version" "/DPayloadDir=$payload" "/DOutputDir=$release" (Join-Path $PSScriptRoot 'AgentSessionMonitor.iss')
    if ($LASTEXITCODE -ne 0) { throw 'Installer compilation failed.' }
    $expected = @('AgentSessionMonitor.exe', "AgentSessionMonitor-$Version-win-x64-portable.zip", "AgentSessionMonitor-$Version-win-x64-Setup.exe", 'THIRD-PARTY-NOTICES.txt')
    $actual = @(Get-ChildItem -LiteralPath $release -Force | Select-Object -ExpandProperty Name)
    if (@(Compare-Object $expected $actual).Count -ne 0) { throw 'Release assets differ from the allowlist.' }
    $checksums = foreach ($name in $expected) {
        $hash = (Get-FileHash -LiteralPath (Join-Path $release $name) -Algorithm SHA256).Hash.ToLowerInvariant()
        "$hash  $name"
    }
    [IO.File]::WriteAllLines((Join-Path $release 'SHA256SUMS.txt'), $checksums, [Text.UTF8Encoding]::new($false))
    Write-Output "Release assets ready: $release"
}
finally { Pop-Location }
