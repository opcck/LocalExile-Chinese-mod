<#
.SYNOPSIS
  Builds a LocalExile/Archives-compliant release ZIP for a mod tag (<id>-v<version>).
.DESCRIPTION
  Produces <OutFolder>/<id>-<version>.zip with mod.json, optional settings.json, all server .cs
  scripts, and optional LECE nativeClient assembly (<id>.Client.dll) placed at the ZIP root using
  forward-slash paths, plus <id>-<version>.zip.sha256 and changelog release notes <id>-<version>.md.
#>
param(
    [Parameter(Mandatory)][string]$Tag,
    [string]$OutFolder = 'out',
    [string]$ClientSdkFeed = '',
    [string]$ClientSdkDll = ''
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

# Optional LECE nativeClient half: build Client/*.csproj and place <assembly> at ZIP root beside mod.json
$clientAssembly = $null
if ($manifest.PSObject.Properties['nativeClient'] -and $manifest.nativeClient) {
    $asmProp = $manifest.nativeClient.PSObject.Properties['assembly']
    if ($asmProp -and -not [string]::IsNullOrWhiteSpace([string]$asmProp.Value)) {
        $clientAssembly = [string]$asmProp.Value
    }
}
if ($clientAssembly) {
    $clientDir = Join-Path $modDir 'Client'
    $clientProjects = @(if (Test-Path -LiteralPath $clientDir) { Get-ChildItem -LiteralPath $clientDir -Filter '*.csproj' -File })
    if ($clientProjects.Count -ne 1) {
        throw "mods/$id declares nativeClient.assembly '$clientAssembly' and must have exactly one Client/*.csproj."
    }

    $dotnetExe = 'dotnet'
    if ($IsWindows -and (Test-Path -LiteralPath 'C:\Program Files\dotnet\dotnet.exe')) {
        $env:DOTNET_ROOT = 'C:\Program Files\dotnet'
        $dotnetExe = 'C:\Program Files\dotnet\dotnet.exe'
    }

    $clientOut = Join-Path $outDir "build\$id.Client"
    $clientObj = Join-Path $outDir "obj\$id.Client"
    foreach ($d in @($clientOut, $clientObj)) {
        if (Test-Path -LiteralPath $d) { Remove-Item -LiteralPath $d -Recurse -Force }
        New-Item -ItemType Directory -Path $d -Force | Out-Null
    }

    $buildArgs = @(
        'build', $clientProjects[0].FullName,
        '-c', 'Release',
        '-warnaserror',
        '-nologo',
        '-v:minimal',
        "-p:ModClientOutput=$clientOut/",
        "-p:BaseIntermediateOutputPath=$clientObj/",
        '-p:DebugType=none',
        '-p:DebugSymbols=false'
    )

    if ($ClientSdkFeed) {
        $resolvedFeed = (Resolve-Path -LiteralPath $ClientSdkFeed).Path
        $buildArgs += "-p:ClientSdkFeed=$resolvedFeed"
    } elseif ($ClientSdkDll) {
        $resolvedDll = (Resolve-Path -LiteralPath $ClientSdkDll).Path
        $buildArgs += "-p:ClientSdkDll=$resolvedDll"
    } else {
        $siblingDll = Join-Path (Split-Path $root -Parent) 'LocalExile\Client\nativemods-host\LocalExile.Client.Sdk.dll'
        if (Test-Path -LiteralPath $siblingDll) {
            $buildArgs += "-p:ClientSdkDll=$siblingDll"
        } else {
            throw "mods/$id has a LECE client half: pass -ClientSdkFeed or -ClientSdkDll."
        }
    }

    & $dotnetExe @buildArgs
    if ($LASTEXITCODE -ne 0) { throw "LECE client build failed for '$id'." }

    $builtClientDll = Join-Path $clientOut $clientAssembly
    if (-not (Test-Path -LiteralPath $builtClientDll)) {
        throw "LECE client build did not produce '$builtClientDll'."
    }
    $filesToPack.Add([pscustomobject]@{ Source = $builtClientDll; Entry = $clientAssembly })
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

function Get-ChangelogSection([string]$changelogPath, [string]$targetVersion) {
    if (-not (Test-Path -LiteralPath $changelogPath)) { return $null }
    $lines = [IO.File]::ReadAllLines($changelogPath, [System.Text.Encoding]::UTF8)
    $capturing = $false
    $headingLevel = 0
    $buf = New-Object System.Collections.Generic.List[string]
    foreach ($line in $lines) {
        if ($line -match '^(#{2,6})\s+(.*)$') {
            $lvl = $Matches[1].Length
            $title = $Matches[2].Trim()
            if ($capturing) {
                if ($lvl -le $headingLevel) { break }
            } elseif ($title -match ('^\[?[vV]?' + [regex]::Escape($targetVersion) + '\]?(?:\s|\(|$|:|-|–|—)')) {
                $capturing = $true
                $headingLevel = $lvl
                continue
            }
        }
        if ($capturing) { $buf.Add($line) }
    }
    $body = ($buf -join "`n").Trim()
    if ([string]::IsNullOrWhiteSpace($body)) { return $null }
    return $body
}

$changelogPath = Join-Path $modDir 'CHANGELOG.md'
$changelogBody = Get-ChangelogSection $changelogPath $version
if (-not $changelogBody) {
    Write-Warning "No CHANGELOG.md section found for $id $version; falling back to mod.json description."
    $changelogBody = [string]$manifest.description
}

$notes = @"
## $($manifest.name) $version

$changelogBody

---
Install via **Waypoint → Browse → Community mods**, or extract ``$id-$version.zip`` into ``Mods/Binaries/$id/``.
"@
[IO.File]::WriteAllText($notesPath, $notes + "`n", (New-Object System.Text.UTF8Encoding $false))

Write-Host "Built: $zipPath"
Write-Host "SHA256: $hash"
foreach ($item in $filesToPack) { Write-Host "  + $($item.Entry)" }
