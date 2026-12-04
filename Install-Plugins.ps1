#requires -Version 5.1
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
if ([Environment]::OSVersion.Platform -ne [PlatformID]::Win32NT) { throw 'This package is for Windows.' }
if (-not (Get-Command codex -ErrorAction SilentlyContinue)) { throw 'Install the Codex CLI and make sure codex is on PATH.' }

$program = Join-Path $PSScriptRoot 'plugins\dragon-girl-widget\bin\LittleDragonWidget.exe'
if (-not (Test-Path -LiteralPath $program -PathType Leaf)) {
    $build = Join-Path $PSScriptRoot 'Build.ps1'
    if (-not (Test-Path -LiteralPath $build -PathType Leaf)) { throw 'Download the Windows x64 release archive and extract all files.' }
    & $build
}

& codex plugin marketplace add $PSScriptRoot
if ($LASTEXITCODE -ne 0) { throw 'Could not add the Little Dragon Tools marketplace.' }
foreach ($plugin in @('dragon-girl-widget', 'study-notes')) {
    & codex plugin add "$plugin@little-dragon-tools"
    if ($LASTEXITCODE -ne 0) { throw "Could not install $plugin." }
}
Write-Host 'Installed both plugins. Open a new Codex chat to use them.'
