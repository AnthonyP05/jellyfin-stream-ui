$ErrorActionPreference = 'Stop'

$projRoot = Split-Path -Parent $PSScriptRoot
$version = '2.0.0.0'
$dll = Join-Path $projRoot 'Jellyfin.Plugin.StreamUI\bin\Release\net10.0\Jellyfin.Plugin.StreamUI.dll'
$pluginDir = Join-Path $projRoot "test-server\data\plugins\Stream UI_$version"

if (-not (Test-Path $dll)) {
    throw "Built plugin DLL not found at $dll. Run dotnet build first."
}

New-Item -ItemType Directory -Force $pluginDir | Out-Null
Copy-Item -Force $dll (Join-Path $pluginDir 'Jellyfin.Plugin.StreamUI.dll')

$meta = @{
    category = 'General'
    changelog = 'Local test deployment of Stream UI.'
    description = 'Transforms Jellyfin Web, iOS Mobile, and Android Mobile into a modern streaming interface with auto-playing trailers, ratings, hover previews, Top 10, retro Satellite Live TV, and responsive layouts.'
    guid = '8c4d2e91-7a5f-4b3e-9c12-6f8a0d3b5e14'
    name = 'Stream UI'
    overview = 'All-inclusive cinema streaming UI, trailers, and retro Satellite Live TV for Jellyfin.'
    owner = 'AnthonyP05'
    targetAbi = '12.4.0.0'
    timestamp = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')
    version = $version
    status = 'Active'
    autoUpdate = $false
} | ConvertTo-Json -Depth 4

$utf8NoBom = [System.Text.UTF8Encoding]::new($false)
[System.IO.File]::WriteAllText((Join-Path $pluginDir 'meta.json'), $meta, $utf8NoBom)
Write-Host "Deployed plugin to $pluginDir"
