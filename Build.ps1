#requires -Version 5.1
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
if ([Environment]::OSVersion.Platform -ne [PlatformID]::Win32NT) { throw 'Build on Windows.' }
if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) { throw 'Install the .NET SDK and the .NET Framework 4.8 Developer Pack.' }

$project = Join-Path $PSScriptRoot 'src\DragonGirlWidget\DragonGirlWidget.csproj'
& dotnet build $project --configuration Release --nologo
if ($LASTEXITCODE -ne 0) { throw 'Widget build failed.' }

$output = Join-Path $PSScriptRoot 'src\DragonGirlWidget\bin\Release\net48'
$program = Join-Path $output 'LittleDragonWidget.exe'
$verified = Start-Process -FilePath $program -ArgumentList '--verify' -Wait -PassThru -WindowStyle Hidden
if ($verified.ExitCode -ne 0) { throw 'Widget assets failed verification.' }

$pluginBin = Join-Path $PSScriptRoot 'plugins\dragon-girl-widget\bin'
New-Item -ItemType Directory -Path $pluginBin -Force | Out-Null
Copy-Item -LiteralPath $program -Destination $pluginBin -Force
$configuration = "$program.config"
if (Test-Path -LiteralPath $configuration -PathType Leaf) {
    Copy-Item -LiteralPath $configuration -Destination $pluginBin -Force
}
Write-Host ('Built and verified ' + (Join-Path $pluginBin 'LittleDragonWidget.exe'))
