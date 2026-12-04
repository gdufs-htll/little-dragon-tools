[CmdletBinding()]
param(
    [ValidateSet('Status', 'Start', 'Stop')]
    [string] $Action = 'Status'
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if ([Environment]::OSVersion.Platform -ne [PlatformID]::Win32NT) { throw 'The Little Dragon widget requires Windows.' }

$program = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..\..\bin\LittleDragonWidget.exe'))

function Get-LittleDragonProcess {
    Get-Process -Name 'LittleDragonWidget' -ErrorAction SilentlyContinue | Where-Object {
        $_.Path -and [Diagnostics.FileVersionInfo]::GetVersionInfo($_.Path).ProductName -eq 'Little Dragon Tools'
    }
}

$running = @(Get-LittleDragonProcess)
if ($Action -eq 'Start' -and $running.Count -eq 0) {
    if (-not (Test-Path -LiteralPath $program -PathType Leaf)) { throw 'Install from the Windows x64 release archive or build the widget first.' }
    $instance = Start-Process -FilePath $program -PassThru
    if ($instance.WaitForExit(800) -and $instance.ExitCode -ne 0) { throw "Widget startup failed ($($instance.ExitCode))." }
    $running = @(Get-LittleDragonProcess)
    if ($running.Count -eq 0) { throw 'Could not verify that the widget started.' }
}
if ($Action -eq 'Stop') {
    foreach ($instance in $running) {
        if (-not $instance.HasExited) {
            Stop-Process -InputObject $instance
            if (-not $instance.WaitForExit(1500)) { throw 'The widget is still running.' }
        }
    }
    $running = @(Get-LittleDragonProcess)
}

[pscustomobject]@{
    status = if ($running.Count -gt 0) { 'running' } else { 'stopped' }
    processIds = @($running | ForEach-Object Id)
} | ConvertTo-Json -Compress
