param([string]$Executable = (Join-Path $PSScriptRoot '..\publish\AgentSessionMonitor.exe'))

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class MonitorIconTest {
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] public static extern uint ExtractIconEx(string file, int index, out IntPtr large, out IntPtr small, uint count);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] public static extern IntPtr LoadImage(IntPtr instance, string file, uint type, int width, int height, uint flags);
    [DllImport("user32.dll")] public static extern bool DestroyIcon(IntPtr icon);
    [DllImport("user32.dll", SetLastError = true)] public static extern IntPtr SendMessageTimeout(IntPtr window, uint message, IntPtr wParam, IntPtr lParam, uint flags, uint timeout, out IntPtr result);
}
'@

function Assert-AppIcon([IntPtr]$handle, [string]$message) {
    if ($handle -eq [IntPtr]::Zero) { throw "$message`: icon missing" }
    $actualIcon = [Drawing.Icon]::FromHandle($handle)
    $expectedIcon = $null
    $expectedHandle = [IntPtr]::Zero
    $actual = $null
    $expected = $null
    try {
        # Use the Windows decoder for PNG-compressed ICO frames, including high-DPI sizes.
        $expectedHandle = [MonitorIconTest]::LoadImage([IntPtr]::Zero, (Join-Path $PSScriptRoot '..\Assets\agent-session-monitor.ico'), 1, $actualIcon.Width, $actualIcon.Height, 0x10)
        if ($expectedHandle -eq [IntPtr]::Zero) { throw 'Could not load reference icon artwork' }
        $expectedIcon = [Drawing.Icon]::FromHandle($expectedHandle)
        $actual = $actualIcon.ToBitmap()
        $expected = $expectedIcon.ToBitmap()
        if ($actual.Size -ne $expected.Size) { throw "$message`: unexpected dimensions" }
        for ($y = 0; $y -lt $actual.Height; $y++) {
            for ($x = 0; $x -lt $actual.Width; $x++) {
                if ($expected.GetPixel($x, $y).ToArgb() -ne $actual.GetPixel($x, $y).ToArgb()) {
                    throw "$message`: artwork differs at pixel $x,$y"
                }
            }
        }
    }
    finally {
        if ($null -ne $expected) { $expected.Dispose() }
        if ($null -ne $actual) { $actual.Dispose() }
        if ($null -ne $expectedIcon) { $expectedIcon.Dispose() }
        if ($expectedHandle -ne [IntPtr]::Zero) { [MonitorIconTest]::DestroyIcon($expectedHandle) | Out-Null }
        $actualIcon.Dispose()
    }
}

$largeIcon = [IntPtr]::Zero
$smallIcon = [IntPtr]::Zero
$process = $null
$fixture = Join-Path ([IO.Path]::GetTempPath()) ('AgentSessionMonitor-icon-' + [guid]::NewGuid())
try {
    $count = [MonitorIconTest]::ExtractIconEx([IO.Path]::GetFullPath($Executable), 0, [ref]$largeIcon, [ref]$smallIcon, 1)
    if ($count -ne 2) { throw 'Executable must contain both large and small icons' }
    Assert-AppIcon $largeIcon 'Executable large icon'
    Assert-AppIcon $smallIcon 'Executable small icon'
    Write-Output 'PASS executable icons match the shared artwork'

    [IO.Directory]::CreateDirectory($fixture) | Out-Null
    $process = Start-Process -FilePath $Executable -ArgumentList ('--root "{0}"' -f $fixture) -PassThru
    $deadline = [DateTime]::UtcNow.AddSeconds(20)
    do {
        $process.Refresh()
        if ($process.HasExited) { throw "Monitor exited before opening: $($process.ExitCode)" }
        if ($process.MainWindowHandle -ne [IntPtr]::Zero) { break }
        Start-Sleep -Milliseconds 100
    } while ([DateTime]::UtcNow -lt $deadline)
    if ($process.MainWindowHandle -eq [IntPtr]::Zero) { throw 'Monitor window did not open' }
    if ($process.MainWindowTitle -ne 'Agent Session Monitor') { throw 'Window still uses the old application name' }
    foreach ($kind in @(0, 1)) {
        $windowIcon = [IntPtr]::Zero
        $result = [MonitorIconTest]::SendMessageTimeout($process.MainWindowHandle, 0x007F, [IntPtr]$kind, [IntPtr]::Zero, 2, 2000, [ref]$windowIcon)
        if ($result -eq [IntPtr]::Zero) { throw 'Window did not respond to icon query' }
        Assert-AppIcon $windowIcon "Window icon $kind"
    }
    Write-Output 'PASS taskbar/window icons match the shared artwork'
    $process.CloseMainWindow() | Out-Null
    if (-not $process.WaitForExit(5000)) { throw 'Monitor did not close cleanly' }
    if ($process.ExitCode -ne 0) { throw "Monitor exited with code $($process.ExitCode)" }
}
finally {
    if ($largeIcon -ne [IntPtr]::Zero) { [MonitorIconTest]::DestroyIcon($largeIcon) | Out-Null }
    if ($smallIcon -ne [IntPtr]::Zero) { [MonitorIconTest]::DestroyIcon($smallIcon) | Out-Null }
    if ($null -ne $process) {
        if (-not $process.HasExited) { Stop-Process -Id $process.Id }
        $process.Dispose()
    }
    if ([IO.Directory]::Exists($fixture)) { [IO.Directory]::Delete($fixture) }
}
