#requires -Version 5.1
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
& (Join-Path $PSScriptRoot 'Build.ps1')

$manifest = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $PSScriptRoot 'plugins\dragon-girl-widget\.codex-plugin\plugin.json') | ConvertFrom-Json
$dist = Join-Path $PSScriptRoot 'dist'
New-Item -ItemType Directory -Path $dist -Force | Out-Null
$archivePath = Join-Path $dist ('little-dragon-tools-windows-x64-v' + $manifest.version + '.zip')
$pending = $archivePath + '.' + [Guid]::NewGuid().ToString('N') + '.tmp'
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem

$items = @('README.md', 'LICENSE', 'Install-Plugins.ps1', 'Start-Widget.cmd', '.agents/plugins/marketplace.json')
foreach ($folder in @('plugins/dragon-girl-widget', 'plugins/study-notes')) {
    $items += Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot $folder) -Recurse -Force -File |
        Where-Object { $_.Extension -ne '.pyc' -and $_.FullName -notmatch '[\\/](?:__pycache__|assets[\\/]poses)[\\/]' } |
        ForEach-Object { $_.FullName.Substring($PSScriptRoot.Length + 1).Replace('\', '/') }
}

try {
    $zip = [IO.Compression.ZipFile]::Open($pending, [IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($item in $items) {
            [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, (Join-Path $PSScriptRoot $item), $item) | Out-Null
        }
    }
    finally { $zip.Dispose() }
    Move-Item -LiteralPath $pending -Destination $archivePath -Force
    (Get-FileHash -LiteralPath $archivePath -Algorithm SHA256).Hash + '  ' + [IO.Path]::GetFileName($archivePath) |
        Set-Content -LiteralPath ($archivePath + '.sha256') -Encoding ASCII
    Write-Host ('Release archive: ' + $archivePath)
}
finally { [IO.File]::Delete($pending) }
