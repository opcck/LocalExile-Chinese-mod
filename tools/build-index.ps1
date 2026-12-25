<#
.SYNOPSIS
  Generates or verifies mods.json from every mods/<id>/mod.json.
.DESCRIPTION
  Supports both script mods (mods/<id>/Server/*.cs or mods/<id>/*.cs) and compiled mods (*.csproj).
  Run with -Check in CI to verify mods.json matches every mod manifest.
#>
param([switch]$Check)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$index = Join-Path $root 'mods.json'
$problems = New-Object System.Collections.Generic.List[string]

function Quote([string]$text) {
    $sb = New-Object System.Text.StringBuilder
    [void]$sb.Append('"')
    foreach ($c in $text.ToCharArray()) {
        switch ($c) {
            '"'  { [void]$sb.Append('\"') }
            '\'  { [void]$sb.Append('\\') }
            "`n" { [void]$sb.Append('\n') }
            "`r" { [void]$sb.Append('\r') }
            "`t" { [void]$sb.Append('\t') }
            default {
                if ([int]$c -lt 32) { [void]$sb.Append(('\u{0:x4}' -f [int]$c)) }
                else { [void]$sb.Append($c) }
            }
        }
    }
    [void]$sb.Append('"')
    return $sb.ToString()
}

function Text($manifest, [string]$name, [string]$fallback) {
    $property = $manifest.PSObject.Properties | Where-Object { $_.Name -ieq $name } | Select-Object -First 1
    if ($null -eq $property -or $null -eq $property.Value) { return $fallback }
    return [string]$property.Value
}

$entries = @()
$modsDir = Join-Path $root 'mods'
$folders = Get-ChildItem -LiteralPath $modsDir -Directory | Sort-Object Name

foreach ($folder in $folders) {
    $id = $folder.Name
    $where = "mods/$id"
    if ($id -cnotmatch '^[a-z0-9][a-z0-9_.-]{0,127}$') {
        $problems.Add("${where}: folder name must be a valid lowercase mod id")
        continue
    }

    $manifestPath = Join-Path $folder.FullName 'mod.json'
    if (-not (Test-Path -LiteralPath $manifestPath)) {
        $problems.Add("${where}: mod.json is missing")
        continue
    }
    if (-not (Test-Path -LiteralPath (Join-Path $folder.FullName 'README.md'))) {
        $problems.Add("${where}: README.md is missing")
    }

    try { $manifest = Get-Content -LiteralPath $manifestPath -Raw -Encoding UTF8 | ConvertFrom-Json }
    catch { $problems.Add("${where}/mod.json: $($_.Exception.Message)"); continue }

    if ((Text $manifest 'id' $id) -cne $id) {
        $problems.Add("${where}/mod.json: id must match folder name '$id'")
    }

    $version = Text $manifest 'version' ''
    if ($version -notmatch '^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$') {
        $problems.Add("${where}/mod.json: version '$version' must be <major>.<minor>.<patch> without leading zeros")
    }

    $built = @(Get-ChildItem -LiteralPath $folder.FullName -Recurse -File |
        Where-Object { $_.Extension -in '.dll', '.pdb', '.exe', '.zip' -and $_.FullName -notmatch '[/\\](bin|obj)[/\\]' })
    if ($built.Count) {
        $problems.Add("${where}: built files must not be committed ($($built.Name -join ', '))")
    }

    $projects = @(Get-ChildItem -LiteralPath $folder.FullName -Recurse -Filter '*.csproj' -File |
        Where-Object { $_.FullName -notmatch '[/\\]Client[/\\]' })
    $scripts = @(Get-ChildItem -LiteralPath $folder.FullName -Filter '*.cs' -File)
    $serverDir = Join-Path $folder.FullName 'Server'
    if (Test-Path -LiteralPath $serverDir) {
        $scripts += @(Get-ChildItem -LiteralPath $serverDir -Filter '*.cs' -File)
    }

    if ($projects.Count -gt 1) { $problems.Add("${where}: more than one server project") }
    if (-not $projects.Count -and -not $scripts.Count) { $problems.Add("${where}: no .cs scripts and no .csproj project found") }

    $clients = @()
    $clientsProp = $manifest.PSObject.Properties | Where-Object { $_.Name -ieq 'compatibleClientVersions' } | Select-Object -First 1
    if ($clientsProp -and $clientsProp.Value) { $clients = @($clientsProp.Value | ForEach-Object { [string]$_ }) }
    if (-not $clients.Count) { $problems.Add("${where}/mod.json: compatibleClientVersions is empty") }

    $leagues = Text $manifest 'leagues' 'all'
    if ($leagues -cnotin 'all', 'listed') {
        $problems.Add("${where}/mod.json: leagues must be 'all' or 'listed'")
        $leagues = 'all'
    }

    $depends = @()
    $dependsProp = $manifest.PSObject.Properties | Where-Object { $_.Name -ieq 'depends' } | Select-Object -First 1
    if ($dependsProp -and $dependsProp.Value) { $depends = @($dependsProp.Value | ForEach-Object { [string]$_ }) }

    $fields = [ordered]@{
        id                       = Quote $id
        name                     = Quote (Text $manifest 'name' $id)
        description              = Quote (Text $manifest 'description' '')
        author                   = Quote (Text $manifest 'author' '')
        version                  = Quote $version
        compatibleClientVersions = '[' + (($clients | ForEach-Object { Quote $_ }) -join ', ') + ']'
        kind                     = Quote ((Text $manifest 'kind' 'feature').ToLowerInvariant())
        type                     = Quote ($(if ($projects.Count) { 'project' } else { 'script' }))
        path                     = Quote $where
        depends                  = '[' + (($depends | ForEach-Object { Quote $_ }) -join ', ') + ']'
        leagues                  = Quote $leagues
        settings                 = $(if (Test-Path -LiteralPath (Join-Path $folder.FullName 'settings.json')) { 'true' } else { 'false' })
    }

    $recProp = $manifest.PSObject.Properties | Where-Object { $_.Name -ieq 'recommended' } | Select-Object -First 1
    if ($recProp -and $recProp.Value) {
        $recItems = @()
        foreach ($entry in @($recProp.Value)) {
            if ($entry -is [string]) {
                if ($entry) { $recItems += ('{ "id": ' + (Quote $entry) + ' }') }
            } else {
                $rid = Text $entry 'id' ''
                if (-not $rid) { continue }
                $reason = Text $entry 'reason' ''
                if ($reason) {
                    $recItems += ('{ "id": ' + (Quote $rid) + ', "reason": ' + (Quote $reason) + ' }')
                } else {
                    $recItems += ('{ "id": ' + (Quote $rid) + ' }')
                }
            }
        }
        if ($recItems.Count) { $fields['recommended'] = '[' + ($recItems -join ', ') + ']' }
    }

    $entries += '    { ' + (($fields.Keys | ForEach-Object { "$(Quote $_): $($fields[$_])" }) -join ', ') + ' }'
}

if ($problems.Count) {
    $problems | ForEach-Object { Write-Host "error: $_" }
    exit 1
}

$json = "{`n  `"version`": 1,`n  `"mods`": [`n" + ($entries -join ",`n") + "`n  ]`n}`n"
if ($Check) {
    $current = if (Test-Path -LiteralPath $index) { [IO.File]::ReadAllText($index).Replace("`r`n", "`n") } else { '' }
    if ($current -cne $json) {
        Write-Host 'error: mods.json is out of date: run tools/build-index.ps1 and commit mods.json'
        exit 1
    }
    Write-Host "mods.json is current ($($entries.Count) mods)"
    exit 0
}

[IO.File]::WriteAllText($index, $json, (New-Object System.Text.UTF8Encoding $false))
Write-Host "wrote mods.json ($($entries.Count) mods)"
