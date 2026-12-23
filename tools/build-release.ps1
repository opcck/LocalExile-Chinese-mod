<#
.SYNOPSIS
  Builds a LocalExile/Archives-compliant release ZIP for a script mod tag (<id>-v<version>).
.DESCRIPTION
  Produces <OutFolder>/<id>-<version>.zip with mod.json, optional settings.json, and all server .cs
  scripts placed at the ZIP root using forward-slash paths, plus <id>-<version>.zip.sha256.
#>
param(
    [Parameter(Mandatory)][string]$Tag,
    [string]$OutFolder = 'out'
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

if ($Tag -notmatch '^([a-z0-9][a-z0-9_.-]*)-v(\d+\.\d+\.\d+)$') {
    throw "Tag '$Tag' must match <id>-v<major>.<minor>.<patch>"
}
$id = $Matches[1]
$version = $Matches[2]

$root = Split-Path $PSScriptRoot -Parent
$modDir = Join-Path $root "mods\$id"
$manifestPath = Join-Path $modDir 'mod.json'
if (-not (Test-Path -LiteralPath $manifestPath)) {
    throw "Mod manifest not found: $manifestPath"
}

$manifest = Get-Content -LiteralPath $manifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
if ($manifest.id -cne $id) { throw "mod.json id '$($manifest.id)' does not match tag id '$id'" }
if ($manifest.version -cne $version) { throw "mod.json version '$($manifest.version)' does not match tag version '$version'" }

$outDir = if ([IO.Path]::IsPathRooted($OutFolder)) { $OutFolder } else { Join-Path $root $OutFolder }
New-Item -ItemType Directory -Path $outDir -Force | Out-Null

$zipPath = Join-Path $outDir "$id-$version.zip"
if (Test-Path -LiteralPath $zipPath) { Remove-Item -LiteralPath $zipPath -Force }

$filesToPack = New-Object System.Collections.Generic.List[object]
$filesToPack.Add([pscustomobject]@{ Source = $manifestPath; Entry = 'mod.json' })

$settingsPath = Join-Path $modDir 'settings.json'
if (Test-Path -LiteralPath $settingsPath) {
    $filesToPack.Add([pscustomobject]@{ Source = $settingsPath; Entry = 'settings.json' })
}

$scriptFiles = @()
$scriptFiles += @(Get-ChildItem -LiteralPath $modDir -Filter '*.cs' -File)
$serverDir = Join-Path $modDir 'Server'
if (Test-Path -LiteralPath $serverDir) {
    $scriptFiles += @(Get-ChildItem -LiteralPath $serverDir -Filter '*.cs' -File)
}
$scriptFiles = @($scriptFiles | Sort-Object Name)
if (-not $scriptFiles.Count) {
    throw "No .cs script files found for script mod '$id'"
}
foreach ($sf in $scriptFiles) {
    $filesToPack.Add([pscustomobject]@{ Source = $sf.FullName; Entry = $sf.Name })
}

$fs = [IO.File]::Create($zipPath)
try {
    $zip = New-Object System.IO.Compression.ZipArchive($fs, [System.IO.Compression.ZipArchiveMode]::Create, $false)
    try {
        foreach ($item in $filesToPack) {
            $entryName = $item.Entry.Replace('\', '/')
            $entry = $zip.CreateEntry($entryName, [System.IO.Compression.CompressionLevel]::Optimal)
            $entryStream = $entry.Open()
            try {
                $srcStream = [IO.File]::OpenRead($item.Source)
                try { $srcStream.CopyTo($entryStream) }
                finally { $srcStream.Dispose() }
            }
            finally { $entryStream.Dispose() }
        }
    }
    finally { $zip.Dispose() }
}
finally { $fs.Dispose() }

$hash = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
$shaPath = "$zipPath.sha256"
[IO.File]::WriteAllText($shaPath, "$hash  $id-$version.zip`n", (New-Object System.Text.UTF8Encoding $false))

$notesPath = Join-Path $outDir "$id-$version.md"
$notes = @"
## $($manifest.name) $version

$($manifest.description)

### Package
- ``$id-$version.zip``
- SHA-256: ``$hash``
"@
[IO.File]::WriteAllText($notesPath, $notes, (New-Object System.Text.UTF8Encoding $false))

Write-Host "Built $zipPath ($($filesToPack.Count) entries, sha256=$hash)"
