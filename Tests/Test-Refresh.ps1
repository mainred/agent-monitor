param([string]$Executable = (Join-Path $PSScriptRoot '..\publish\AgentSessionMonitor.exe'))

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
Add-Type -ReferencedAssemblies UIAutomationClient, UIAutomationTypes -TypeDefinition @'
using System;
using System.Collections.Concurrent;
using System.Windows.Automation;
public sealed class RefreshObserver : IDisposable {
    public readonly ConcurrentQueue<string> Changes = new ConcurrentQueue<string>();
    private readonly AutomationElement status;
    private readonly AutomationPropertyChangedEventHandler handler;
    public RefreshObserver(AutomationElement status) {
        this.status = status;
        handler = (sender, e) => Changes.Enqueue((string)e.NewValue);
        Automation.AddAutomationPropertyChangedEventHandler(status, TreeScope.Element, handler, AutomationElement.NameProperty);
    }
    public void Dispose() {
        Automation.RemoveAutomationPropertyChangedEventHandler(status, handler);
    }
}
'@

function Wait-Until([scriptblock]$condition, [string]$message) {
    $deadline = [DateTime]::UtcNow.AddSeconds(15)
    do {
        if (& $condition) { return }
        Start-Sleep -Milliseconds 20
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "Timed out: $message"
}

function Find-Control($window, $property, [string]$value) {
    $condition = New-Object Windows.Automation.PropertyCondition($property, $value)
    $control = $window.FindFirst([Windows.Automation.TreeScope]::Descendants, $condition)
    if ($null -eq $control) { throw "Control not found: $value" }
    return $control
}

$fixture = Join-Path ([IO.Path]::GetTempPath()) ('AgentSessionMonitor-refresh-' + [guid]::NewGuid())
$process = $null
$observer = $null
try {
    [IO.Directory]::CreateDirectory($fixture) | Out-Null
    $process = Start-Process -FilePath $Executable -ArgumentList ('--root "{0}"' -f $fixture) -PassThru
    Wait-Until { $process.Refresh(); $process.MainWindowHandle -ne [IntPtr]::Zero } 'monitor window'
    $window = [Windows.Automation.AutomationElement]::FromHandle($process.MainWindowHandle)
    $button = Find-Control $window ([Windows.Automation.AutomationElement]::NameProperty) 'Refresh'
    # Find by displayed text so the regression can also be run against the old executable.
    $status = $null
    Wait-Until {
        $labels = $window.FindAll([Windows.Automation.TreeScope]::Descendants,
            (New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::ControlTypeProperty, [Windows.Automation.ControlType]::Text)))
        $script:status = $labels | Where-Object { $_.Current.Name -match '^Scout (not )?detected' } | Select-Object -First 1
        $null -ne $script:status -and $button.Current.IsEnabled
    } 'initial poll completion'

    $observer = New-Object RefreshObserver($status)
    $names = New-Object 'Collections.Generic.HashSet[string]'
    $deadline = [DateTime]::UtcNow.AddSeconds(7)
    do {
        if (-not $button.Current.IsEnabled) { throw 'Automatic refresh disabled the Refresh button' }
        $name = $status.Current.Name
        if ($name -notmatch '^Scout (not )?detected') { throw "Automatic refresh replaced the status: $name" }
        $names.Add($name) | Out-Null
        Start-Sleep -Milliseconds 20
    } while ([DateTime]::UtcNow -lt $deadline)
    if ($names.Count -lt 3) { throw 'The displayed timestamp did not advance across multiple automatic polls' }
    if (@($observer.Changes.ToArray() | Where-Object { $_ -like 'Refreshing*' }).Count -ne 0) {
        throw 'Background polling emitted a transient busy state'
    }
    Write-Output 'PASS automatic polls preserve button/status while timestamps advance'

    $button.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
    try {
        Wait-Until {
            $changes = $observer.Changes.ToArray()
            @($changes | Where-Object { $_ -like 'Refreshing*' }).Count -gt 0
        } 'manual refresh feedback'
    }
    catch {
        Write-Output ("Observed UI changes: " + ($observer.Changes.ToArray() -join '; '))
        throw
    }
    Wait-Until { $button.Current.IsEnabled -and $status.Current.Name -match '^Scout (not )?detected' } 'manual refresh completion'
    Write-Output 'PASS manual refresh shows feedback and returns to ready'

    [IO.Directory]::Delete($fixture)
    $errorCondition = New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::NameProperty, 'Source error')
    Wait-Until {
        $script:errorLabel = $window.FindFirst([Windows.Automation.TreeScope]::Descendants, $errorCondition)
        $null -ne $script:errorLabel -and -not $script:errorLabel.Current.IsOffscreen
    } 'source error visibility'
    if (-not $button.Current.IsEnabled) { throw 'Source error left Refresh disabled' }
    [IO.Directory]::CreateDirectory($fixture) | Out-Null
    Wait-Until {
        $currentError = $window.FindFirst([Windows.Automation.TreeScope]::Descendants, $errorCondition)
        $null -eq $currentError -or $currentError.Current.IsOffscreen
    } 'automatic source recovery'
    Write-Output 'PASS source failures remain visible and automatic recovery still works'

    $observer.Dispose()
    $observer = $null
    $process.CloseMainWindow() | Out-Null
    if (-not $process.WaitForExit(5000)) { throw 'Monitor did not close cleanly' }
    if ($process.ExitCode -ne 0) { throw "Monitor exited with code $($process.ExitCode)" }
}
finally {
    if ($null -ne $observer) { $observer.Dispose() }
    if ($null -ne $process) {
        if (-not $process.HasExited) { Stop-Process -Id $process.Id }
        $process.Dispose()
    }
    if ([IO.Directory]::Exists($fixture)) { [IO.Directory]::Delete($fixture) }
}
