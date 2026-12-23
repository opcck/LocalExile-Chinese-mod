<#
.SYNOPSIS
  One-click helper to sync, validate, commit, push, and tag-release a mod in LocalExile-Chinese-mod.
.EXAMPLE
  # Dry-run check only (sync from LocalExile, bump version, update mods.json, test-build ZIP)
  pwsh -File tools/publish-mod.ps1 -Id dropfilter -Version 1.0.1 -SyncFrom "G:\game\poe\LocalExile\Mods\Binaries\dropfilter" -DryRun

  # Commit, push main, and push tag dropfilter-v1.0.1 (triggers GitHub Actions release)
  pwsh -File tools/publish-mod.ps1 -Id dropfilter -Version 1.0.1 -Message "更新 dropfilter 到 1.0.1"
#>
param(
    [Parameter(Mandatory)][string]$Id,
    [string]$Version = '',
    [string]$SyncFrom = '',
    [string]$Message = '',
    [switch]$DryRun,
    [switch]$Yes
)
$ErrorActionPreference = 'Stop'

if ($Id -cnotmatch '^[a-z0-9][a-z0-9_.-]{0,127}$') {
    throw "Invalid mod id '$Id'. Must be lowercase letters, digits, '.', '_' or '-'."
}

$root = Split-Path $PSScriptRoot -Parent
$modDir = Join-Path $root "mods\$Id"
$serverDir = Join-Path $modDir 'Server'

# 1. Optional sync from live LocalExile Mods\Binaries\<id>
if ($SyncFrom) {
    if (-not (Test-Path -LiteralPath $SyncFrom)) {
        throw "SyncFrom directory not found: $SyncFrom"
    }
    New-Item -ItemType Directory -Path $serverDir -Force | Out-Null

    foreach ($name in @('mod.json', 'settings.json', 'README.md')) {
        $src = Join-Path $SyncFrom $name
        if (Test-Path -LiteralPath $src) {
            Copy-Item -LiteralPath $src -Destination (Join-Path $modDir $name) -Force
        }
    }

    $srcServer = Join-Path $SyncFrom 'Server'
    $csFiles = @()
    if (Test-Path -LiteralPath $srcServer) {
        $csFiles += @(Get-ChildItem -LiteralPath $srcServer -Filter '*.cs' -File)
    }
    $csFiles += @(Get-ChildItem -LiteralPath $SyncFrom -Filter '*.cs' -File)
    if ($csFiles.Count) {
        Get-ChildItem -LiteralPath $serverDir -Filter '*.cs' -File -ErrorAction SilentlyContinue | Remove-Item -Force
        foreach ($f in $csFiles) {
            Copy-Item -LiteralPath $f.FullName -Destination (Join-Path $serverDir $f.Name) -Force
        }
    }
    Write-Host "Synced files from $SyncFrom -> $modDir"
}

$manifestPath = Join-Path $modDir 'mod.json'
if (-not (Test-Path -LiteralPath $manifestPath)) {
    throw "mod.json not found at $manifestPath"
}

# 2. Optional version bump in mod.json
$rawManifest = [IO.File]::ReadAllText($manifestPath, [System.Text.Encoding]::UTF8)
$manifest = $rawManifest | ConvertFrom-Json
if ($Version) {
    if ($Version -notmatch '^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$') {
        throw "Version '$Version' must match <major>.<minor>.<patch> without leading zeros."
    }
    $updated = [regex]::Replace($rawManifest, '("version"\s*:\s*")[^"]+(")', "`${1}$Version`${2}", 1)
    [IO.File]::WriteAllText($manifestPath, $updated, (New-Object System.Text.UTF8Encoding $false))
    $targetVersion = $Version
    Write-Host "Updated $manifestPath version -> $targetVersion"
} else {
    $targetVersion = [string]$manifest.version
}

$tag = "$Id-v$targetVersion"

# 3. Rebuild and verify mods.json
& pwsh -NoProfile -File (Join-Path $PSScriptRoot 'build-index.ps1')
if ($LASTEXITCODE -ne 0) { throw 'build-index.ps1 failed' }
& pwsh -NoProfile -File (Join-Path $PSScriptRoot 'build-index.ps1') -Check
if ($LASTEXITCODE -ne 0) { throw 'build-index.ps1 -Check failed' }

# 4. Pre-build release ZIP locally to verify Archives compliance
& pwsh -NoProfile -File (Join-Path $PSScriptRoot 'build-release.ps1') -Tag $tag -OutFolder (Join-Path $root 'out')
if ($LASTEXITCODE -ne 0) { throw 'build-release.ps1 failed' }

Write-Host "`n=== Git Status ==="
git -C $root status --short
Write-Host "=== Target Tag: $tag ==="

if ($DryRun) {
    Write-Host "`n[DryRun] Local validation passed. No commit, push, or tag created."
    exit 0
}

# Check if tag already exists
$existingTag = git -C $root tag -l $tag
if ($existingTag) {
    throw "Tag '$tag' already exists locally. Bump -Version before publishing."
}

if (-not $Message) {
    $Message = "发布 $Id v$targetVersion"
}

if (-not $Yes) {
    $ans = Read-Host "Proceed to commit ('$Message'), push main, and push tag '$tag' to trigger Release? (y/N)"
    if ($ans -notin 'y', 'Y', 'yes', 'YES') {
        Write-Host 'Cancelled.'
        exit 0
    }
}

git -C $root add "mods/$Id" mods.json README.md
$staged = git -C $root diff --cached --name-only
if ($staged) {
    git -C $root diff --cached --check
    if ($LASTEXITCODE -ne 0) { throw 'git diff --cached --check failed' }
    git -C $root commit -m $Message
    if ($LASTEXITCODE -ne 0) { throw 'git commit failed' }
}

git -C $root push origin main
if ($LASTEXITCODE -ne 0) { throw 'git push origin main failed' }

git -C $root tag $tag
if ($LASTEXITCODE -ne 0) { throw "git tag $tag failed" }

git -C $root push origin $tag
if ($LASTEXITCODE -ne 0) { throw "git push origin $tag failed" }

Write-Host "`nDone! Tag '$tag' pushed; GitHub Actions will build and publish the Release automatically."
