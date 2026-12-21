<#
.SYNOPSIS
Builds the plugin and packages the release zip for Jellyfin's plugin installer (Windows).

.DESCRIPTION
Needs the .NET 10 SDK. Works in Windows PowerShell 5.1 and PowerShell 7. On Linux and macOS use package-plugin.sh, which
does the same.

The plugin is always built fresh. Output in dist/:
  <ZIP_PREFIX>_<version>.zip       Jellyfin.Plugin.StreamUI.dll, meta.json, LICENSE, THIRD_PARTY_LICENSES.md
  manifest-entry_<version>.json    the "versions" entry for manifest.json, with the zip's MD5 checksum
The repository's manifest.json is never modified. Release steps: docs/RELEASING.md.

.PARAMETER Test
Run the unit tests before packaging; stop if any fails.

.PARAMETER Repository
GitHub repository (owner/name) whose release hosts the zip. Default: REPOSITORY in plugin-metadata.conf.

.PARAMETER Changelog
Changelog for meta.json and the manifest entry. Default: the CHANGELOG.md section for the version.

.PARAMETER AllowPublished
Build even if manifest.json already lists this version. For local tests only: never upload that zip, its MD5 will not
match the published one.
#>
[CmdletBinding()]
param(
    [switch]$Test,
    [string]$Repository,
    [string]$Changelog,
    [switch]$AllowPublished
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0

$root = Split-Path -Parent $PSScriptRoot
$utf8NoBom = New-Object System.Text.UTF8Encoding($false)

# --- Metadata ---------------------------------------------------------------------------------------------

$metaFile = Join-Path $PSScriptRoot 'plugin-metadata.conf'
$metadata = @{}
foreach ($line in [System.IO.File]::ReadAllLines($metaFile)) {
    if ($line -match '^([A-Z_]+)=(.*)$') { $metadata[$Matches[1]] = $Matches[2] }
}
foreach ($key in 'GUID', 'NAME', 'OWNER', 'CATEGORY', 'OVERVIEW', 'DESCRIPTION', 'REPOSITORY', 'ZIP_PREFIX') {
    if (-not $metadata[$key]) { throw "$key is missing in $metaFile" }
}
if (-not $Repository) { $Repository = $metadata['REPOSITORY'] }
if ($Repository -notmatch '^[A-Za-z0-9._-]+/[A-Za-z0-9._-]+$') { throw "Repository must look like owner/name, got: $Repository" }

$projectDir = Join-Path $root 'Jellyfin.Plugin.StreamUI'
$pluginSource = [System.IO.File]::ReadAllText((Join-Path $projectDir 'Plugin.cs'))
foreach ($key in 'GUID', 'NAME') {
    if (-not $pluginSource.Contains('"' + $metadata[$key] + '"')) { throw "$key in plugin-metadata.conf is not the one in Plugin.cs" }
}

$csproj = Join-Path $projectDir 'Jellyfin.Plugin.StreamUI.csproj'
$csprojText = [System.IO.File]::ReadAllText($csproj)
if ($csprojText -notmatch '<Version>\s*(\d+\.\d+\.\d+\.\d+)\s*</Version>') { throw "<Version> in $csproj must have four parts (like 2.1.0.0)" }
$version = $Matches[1]
if ($csprojText -notmatch 'Include="Jellyfin\.Controller"\s+Version="(\d+\.\d+\.\d+)(\.\d+)?"') {
    throw "Could not read the Jellyfin.Controller package version from $csproj"
}
$targetAbi = $Matches[1] + $(if ($Matches.ContainsKey(2)) { $Matches[2] } else { '.0' })

$manifestPath = Join-Path $root 'manifest.json'
if (Test-Path -LiteralPath $manifestPath) {
    $manifestText = [System.IO.File]::ReadAllText($manifestPath)
    if (-not $manifestText.Contains($metadata['GUID'])) { throw "manifest.json does not list GUID $($metadata['GUID'])" }
    if ($manifestText -match ('"version"\s*:\s*"' + [regex]::Escape($version) + '"')) {
        if (-not $AllowPublished) {
            throw "manifest.json already lists $version. Bump <Version> in the csproj for a new release (or use -AllowPublished for a local test)."
        }
        Write-Warning "$version is already published. Do not upload this zip."
    }
}

# Body of the CHANGELOG.md section whose heading contains the version, up to the next heading of the same or a higher level
function Get-ChangelogSection([string]$Path, [string]$ForVersion) {
    if (-not (Test-Path -LiteralPath $Path)) { return '' }
    $heading = '(?<![0-9.])' + [regex]::Escape($ForVersion) + '(?![0-9.])'
    $level = 0
    $body = New-Object System.Collections.Generic.List[string]
    foreach ($line in [System.IO.File]::ReadAllLines($Path)) {
        if ($line -match '^(#+)\s') {
            $thisLevel = $Matches[1].Length
            if ($level -gt 0 -and $thisLevel -le $level) { break }
            if ($level -eq 0) {
                if ($line -match $heading) { $level = $thisLevel }
                continue
            }
        }
        if ($level -gt 0) { $body.Add($line) }
    }
    return ($body -join "`n").Trim()
}

if (-not $Changelog) {
    $Changelog = Get-ChangelogSection (Join-Path $root 'CHANGELOG.md') $version
    if (-not $Changelog) {
        $Changelog = "See https://github.com/$Repository/releases/tag/v$version"
        Write-Warning "No CHANGELOG.md section for $version; using: $Changelog"
    }
}

# --- Build ------------------------------------------------------------------------------------------------

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) { throw 'dotnet not found. Install the .NET 10 SDK.' }

# Native programs don't raise PowerShell errors, so check the exit code every time
function Invoke-Dotnet([string[]]$Arguments, [string]$Failure) {
    & dotnet @Arguments | Out-Host
    if ($LASTEXITCODE -ne 0) { throw $Failure }
}

$distDir = Join-Path $root 'dist'
$buildDir = Join-Path $distDir '.build'
$stageDir = Join-Path $distDir '.stage'
$zipName = "$($metadata['ZIP_PREFIX'])_$version.zip"
$zipPath = Join-Path $distDir $zipName
$entryPath = Join-Path $distDir "manifest-entry_$version.json"

New-Item -ItemType Directory -Force $distDir | Out-Null
foreach ($old in $buildDir, $stageDir, $zipPath, $entryPath) {
    if (Test-Path -LiteralPath $old) { Remove-Item -LiteralPath $old -Recurse -Force }
}

try {
    if ($Test) {
        $testProject = Join-Path $root 'tests/Jellyfin.Plugin.StreamUI.Tests/Jellyfin.Plugin.StreamUI.Tests.csproj'
        Invoke-Dotnet @('test', $testProject, '-c', 'Release', '--nologo') 'Tests failed.'
    }

    # --no-incremental: obj/ may hold a DLL from an earlier build with other settings, so always compile again.
    # ContinuousIntegrationBuild maps source paths to /_/ so the DLL does not carry this computer's folder names.
    Invoke-Dotnet @('build', $csproj, '-c', 'Release', '-o', $buildDir, '--nologo', '--no-incremental',
        '-p:ContinuousIntegrationBuild=true') 'Build failed.'

    $dll = Join-Path $buildDir 'Jellyfin.Plugin.StreamUI.dll'
    if (-not (Test-Path -LiteralPath $dll)) { throw "The build did not produce $dll" }
    $builtVersion = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($dll).FileVersion
    if ($builtVersion -ne $version) { throw "The built DLL is version $builtVersion, expected $version" }
    $dllText = [System.Text.Encoding]::UTF8.GetString([System.IO.File]::ReadAllBytes($dll))
    if ($dllText.IndexOf($root, [System.StringComparison]::OrdinalIgnoreCase) -ge 0) { throw "The DLL contains the build folder path ($root)" }

    # --- Package ------------------------------------------------------------------------------------------

    New-Item -ItemType Directory -Force $stageDir | Out-Null
    Copy-Item -LiteralPath $dll -Destination $stageDir
    foreach ($file in 'LICENSE', 'THIRD_PARTY_LICENSES.md') { Copy-Item -LiteralPath (Join-Path $root $file) -Destination $stageDir }

    $timestamp = [DateTime]::UtcNow.ToString('yyyy-MM-ddTHH:mm:ssZ', [System.Globalization.CultureInfo]::InvariantCulture)
    $meta = [ordered]@{
        guid        = $metadata['GUID']
        name        = $metadata['NAME']
        description = $metadata['DESCRIPTION']
        overview    = $metadata['OVERVIEW']
        owner       = $metadata['OWNER']
        category    = $metadata['CATEGORY']
        version     = $version
        changelog   = $Changelog
        targetAbi   = $targetAbi
        timestamp   = $timestamp
    }
    [System.IO.File]::WriteAllText((Join-Path $stageDir 'meta.json'), (ConvertTo-Json -InputObject $meta), $utf8NoBom)

    $entries = 'Jellyfin.Plugin.StreamUI.dll', 'meta.json', 'LICENSE', 'THIRD_PARTY_LICENSES.md'
    Add-Type -AssemblyName System.IO.Compression
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = [System.IO.Compression.ZipFile]::Open($zipPath, [System.IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($entry in $entries) {
            [void][System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, (Join-Path $stageDir $entry), $entry,
                [System.IO.Compression.CompressionLevel]::Optimal)
        }
    } finally {
        $zip.Dispose()
    }

    $zip = [System.IO.Compression.ZipFile]::OpenRead($zipPath)
    try { $listed = @($zip.Entries | ForEach-Object { $_.FullName }) } finally { $zip.Dispose() }
    if (Compare-Object $entries $listed) { throw "Unexpected zip contents: $($listed -join ' ')" }

    $md5 = (Get-FileHash -Algorithm MD5 -LiteralPath $zipPath).Hash.ToLowerInvariant()
    $manifestEntry = [ordered]@{
        version   = $version
        changelog = $Changelog
        targetAbi = $targetAbi
        sourceUrl = "https://github.com/$Repository/releases/download/v$version/$zipName"
        checksum  = $md5
        timestamp = $timestamp
    }
    [System.IO.File]::WriteAllText($entryPath, (ConvertTo-Json -InputObject $manifestEntry), $utf8NoBom)
} finally {
    foreach ($temp in $buildDir, $stageDir) {
        if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp -Recurse -Force }
    }
}

Write-Host ''
Write-Host "Packaged $($metadata['NAME']) $version (targetAbi $targetAbi)"
Write-Host "  zip:            dist/$zipName"
Write-Host "  MD5:            $md5"
Write-Host "  manifest entry: dist/$(Split-Path -Leaf $entryPath)"
Write-Host 'Next: follow docs/RELEASING.md to publish it.'
