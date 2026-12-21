$ErrorActionPreference = 'Stop'

$base = 'http://localhost:8097'
$mediaRoot = Join-Path (Split-Path -Parent $PSScriptRoot) 'test-server\media'
$clientHeader = 'MediaBrowser Client="StreamUITestSetup", Device="DevMachine", DeviceId="streamui-setup-001", Version="1.0.0"'

$info = Invoke-RestMethod "$base/System/Info/Public"
Write-Host "Server: $($info.ServerName) v$($info.Version) StartupWizardCompleted=$($info.StartupWizardCompleted)"

if (-not $info.StartupWizardCompleted) {
    Write-Host 'Completing startup wizard...'
    $cfgBody = @{
        UICulture = 'en-US'
        MetadataCountryCode = 'US'
        PreferredMetadataLanguage = 'en'
    } | ConvertTo-Json
    Invoke-RestMethod -Method Post -Uri "$base/Startup/Configuration" -Headers @{ Authorization = $clientHeader } -ContentType 'application/json' -Body $cfgBody | Out-Null

    Invoke-RestMethod -Method Get -Uri "$base/Startup/User" -Headers @{ Authorization = $clientHeader } | Out-Null

    $userBody = @{
        Name = 'demo'
        Password = 'DemoPass123!'
    } | ConvertTo-Json
    Invoke-RestMethod -Method Post -Uri "$base/Startup/User" -Headers @{ Authorization = $clientHeader } -ContentType 'application/json' -Body $userBody | Out-Null

    $remoteBody = @{
        EnableRemoteAccess = $false
        EnableAutomaticPortMapping = $false
    } | ConvertTo-Json
    Invoke-RestMethod -Method Post -Uri "$base/Startup/RemoteAccess" -Headers @{ Authorization = $clientHeader } -ContentType 'application/json' -Body $remoteBody | Out-Null

    Invoke-RestMethod -Method Post -Uri "$base/Startup/Complete" -Headers @{ Authorization = $clientHeader } | Out-Null
    Write-Host 'Startup wizard completed.'
}

$authBody = @{
    Username = 'demo'
    Pw = 'DemoPass123!'
} | ConvertTo-Json
$auth = Invoke-RestMethod -Method Post -Uri "$base/Users/AuthenticateByName" -Headers @{ Authorization = $clientHeader } -ContentType 'application/json' -Body $authBody
$token = $auth.AccessToken
$userId = $auth.User.Id
$authHeader = "$clientHeader, Token=`"$token`""
Write-Host "Authenticated as demo (UserId=$userId)"

$existing = Invoke-RestMethod -Method Get -Uri "$base/Library/VirtualFolders" -Headers @{ Authorization = $authHeader }
$existingNames = @($existing | ForEach-Object { $_.Name })

if ($existingNames -notcontains 'Movies') {
    Write-Host 'Adding Movies library...'
    $moviesPath = Join-Path $mediaRoot 'Movies'
    $body = @{
        LibraryOptions = @{
            Enabled = $true
            EnablePhotos = $true
            EnableRealtimeMonitor = $true
            EnableAutomaticSeriesGrouping = $true
            DownloadImagesInAdvance = $true
            PathInfos = @(
                @{ Path = $moviesPath }
            )
            TypeOptions = @(
                @{
                    Type = 'Movie'
                    MetadataFetchers = @('TheMovieDb')
                    MetadataFetcherOrder = @('TheMovieDb')
                    ImageFetchers = @('TheMovieDb')
                    ImageFetcherOrder = @('TheMovieDb')
                }
            )
        }
    } | ConvertTo-Json -Depth 10
    Invoke-RestMethod -Method Post -Uri "$base/Library/VirtualFolders?name=Movies&collectionType=movies&refreshLibrary=false" -Headers @{ Authorization = $authHeader } -ContentType 'application/json' -Body $body | Out-Null
}

if ($existingNames -notcontains 'TV Shows') {
    Write-Host 'Adding TV Shows library...'
    $showsPath = Join-Path $mediaRoot 'Shows'
    $body = @{
        LibraryOptions = @{
            Enabled = $true
            EnablePhotos = $true
            EnableRealtimeMonitor = $true
            EnableAutomaticSeriesGrouping = $true
            DownloadImagesInAdvance = $true
            PathInfos = @(
                @{ Path = $showsPath }
            )
            TypeOptions = @(
                @{
                    Type = 'Series'
                    MetadataFetchers = @('TheMovieDb')
                    MetadataFetcherOrder = @('TheMovieDb')
                    ImageFetchers = @('TheMovieDb')
                    ImageFetcherOrder = @('TheMovieDb')
                },
                @{
                    Type = 'Season'
                    MetadataFetchers = @('TheMovieDb')
                    MetadataFetcherOrder = @('TheMovieDb')
                    ImageFetchers = @('TheMovieDb')
                    ImageFetcherOrder = @('TheMovieDb')
                },
                @{
                    Type = 'Episode'
                    MetadataFetchers = @('TheMovieDb')
                    MetadataFetcherOrder = @('TheMovieDb')
                    ImageFetchers = @('TheMovieDb')
                    ImageFetcherOrder = @('TheMovieDb')
                }
            )
        }
    } | ConvertTo-Json -Depth 10
    Invoke-RestMethod -Method Post -Uri "$base/Library/VirtualFolders?name=TV%20Shows&collectionType=tvshows&refreshLibrary=false" -Headers @{ Authorization = $authHeader } -ContentType 'application/json' -Body $body | Out-Null
}

Write-Host 'Triggering library scan & TMDB metadata refresh...'
Invoke-RestMethod -Method Post -Uri "$base/Library/Refresh" -Headers @{ Authorization = $authHeader } | Out-Null
Write-Host 'Done! Library scan started.'
