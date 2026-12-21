$ErrorActionPreference = 'Stop'

$projRoot = Split-Path -Parent $PSScriptRoot
$version = '2.0.0.0'
$dll = Join-Path $projRoot 'Jellyfin.Plugin.StreamUI\bin\Release\net10.0\Jellyfin.Plugin.StreamUI.dll'
$distDir = Join-Path $projRoot 'dist'
$stageDir = Join-Path $distDir "Stream UI_$version"
$zipPath = Join-Path $distDir "jellyfin-plugin-stream-ui_$version.zip"

if (-not (Test-Path $dll)) {
    throw "Built plugin DLL not found at $dll. Run dotnet build -c Release first."
}

Remove-Item -Recurse -Force $stageDir, $zipPath -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force $stageDir | Out-Null
Copy-Item -Force $dll (Join-Path $stageDir 'Jellyfin.Plugin.StreamUI.dll')

$timestamp = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')
$changelog = "v${version}: Rebranded as Stream UI with original retro Satellite Live TV channel lineup, Dashboard JSON channel overrides, shared on-demand HLS streams with broadcast audio EQ, GPU optimizations, and smooth hover/scroll polish."

$meta = @{
    category = 'General'
    changelog = $changelog
    description = 'Transforms Jellyfin Web, iOS Mobile, and Android Mobile into a modern streaming interface with auto-playing trailers, ratings, hover previews, Top 10, retro Satellite Live TV, and responsive layouts.'
    guid = '8c4d2e91-7a5f-4b3e-9c12-6f8a0d3b5e14'
    name = 'Stream UI'
    overview = 'All-inclusive cinema streaming UI, trailers, and retro Satellite Live TV for Jellyfin.'
    owner = 'AnthonyP05'
    targetAbi = '12.4.0.0'
    timestamp = $timestamp
    version = $version
} | ConvertTo-Json -Depth 4

$utf8NoBom = [System.Text.UTF8Encoding]::new($false)
[System.IO.File]::WriteAllText((Join-Path $stageDir 'meta.json'), $meta, $utf8NoBom)

Push-Location $stageDir
try {
    tar.exe -a -cf $zipPath 'Jellyfin.Plugin.StreamUI.dll' 'meta.json'
} finally {
    Pop-Location
}

$md5 = (Get-FileHash -Algorithm MD5 $zipPath).Hash.ToLowerInvariant()
$repoReleaseUrl = "https://github.com/AnthonyP05/jellyfin-stream-ui/releases/download/v${version}/jellyfin-plugin-stream-ui_${version}.zip"
$manifestObj = @(
    [ordered]@{
        guid = '8c4d2e91-7a5f-4b3e-9c12-6f8a0d3b5e14'
        name = 'Stream UI'
        description = 'Transforms Jellyfin Web, iOS Mobile, and Android Mobile into a modern streaming interface with auto-playing trailers, ratings, hover previews, Top 10, retro Satellite Live TV, and responsive layouts.'
        overview = 'All-inclusive cinema streaming UI, trailers, and retro Satellite Live TV for Jellyfin.'
        owner = 'AnthonyP05'
        category = 'General'
        versions = @(
            [ordered]@{
                version = $version
                changelog = $changelog
                targetAbi = '12.4.0.0'
                sourceUrl = $repoReleaseUrl
                checksum = $md5
                timestamp = $timestamp
            }
        )
    }
)
$manifest = ConvertTo-Json -InputObject $manifestObj -Depth 6

[System.IO.File]::WriteAllText((Join-Path $distDir 'manifest.json'), $manifest, $utf8NoBom)
[System.IO.File]::WriteAllText((Join-Path $projRoot 'manifest.json'), $manifest, $utf8NoBom)
Write-Host "Packaged plugin: $zipPath (MD5: $md5)"
