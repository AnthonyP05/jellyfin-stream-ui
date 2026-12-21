$ErrorActionPreference = 'Stop'

$root = Join-Path (Split-Path -Parent $PSScriptRoot) 'test-server'
$ffmpeg = Join-Path $root 'bin\jellyfin\ffmpeg.exe'
$mediaRoot = Join-Path $root 'media'
$moviesDir = Join-Path $mediaRoot 'Movies'
$showsDir = Join-Path $mediaRoot 'Shows'

New-Item -ItemType Directory -Force $moviesDir, $showsDir | Out-Null

$sampleVideo = Join-Path $mediaRoot '_sample_720p.mp4'
$sampleTrailer = Join-Path $mediaRoot '_sample_trailer.mp4'

if (-not (Test-Path $sampleVideo)) {
    Write-Host 'Generating lightweight 12s 1080p sample video...'
    & $ffmpeg -y -hide_banner -loglevel error `
        -f lavfi -i 'testsrc2=size=1920x1080:rate=24:duration=12' `
        -f lavfi -i 'sine=frequency=440:duration=12' `
        -c:v libx264 -preset ultrafast -crf 32 -pix_fmt yuv420p `
        -c:a aac -b:a 64k -movflags +faststart `
        $sampleVideo
}

if (-not (Test-Path $sampleTrailer)) {
    Write-Host 'Generating lightweight 15s animated local trailer...'
    & $ffmpeg -y -hide_banner -loglevel error `
        -f lavfi -i 'gradients=size=1280x720:rate=24:duration=15:c0=0x141414:c1=0xe50914:c2=0x0b0b18:c3=0x2c0a0d:speed=0.6' `
        -f lavfi -i 'sine=frequency=220:duration=15' `
        -c:v libx264 -preset ultrafast -crf 28 -pix_fmt yuv420p `
        -c:a aac -b:a 64k -movflags +faststart `
        $sampleTrailer
}

$movies = @(
    @{ Name = 'Inception (2010)'; LocalTrailer = $true },
    @{ Name = 'Interstellar (2014)'; LocalTrailer = $true },
    @{ Name = 'The Dark Knight (2008)'; LocalTrailer = $false },
    @{ Name = 'Dune (2021)'; LocalTrailer = $false },
    @{ Name = 'Dune Part Two (2024)'; LocalTrailer = $false },
    @{ Name = 'Spider-Man Across the Spider-Verse (2023)'; LocalTrailer = $false },
    @{ Name = 'The Matrix (1999)'; LocalTrailer = $false },
    @{ Name = 'Blade Runner 2049 (2017)'; LocalTrailer = $false },
    @{ Name = 'Parasite (2019)'; LocalTrailer = $false },
    @{ Name = 'Oppenheimer (2023)'; LocalTrailer = $false },
    @{ Name = 'John Wick (2014)'; LocalTrailer = $false },
    @{ Name = 'Mad Max Fury Road (2015)'; LocalTrailer = $false },
    @{ Name = 'Knives Out (2019)'; LocalTrailer = $false },
    @{ Name = 'Everything Everywhere All at Once (2022)'; LocalTrailer = $false },
    @{ Name = 'Top Gun Maverick (2022)'; LocalTrailer = $false }
)

foreach ($m in $movies) {
    $dir = Join-Path $moviesDir $m.Name
    New-Item -ItemType Directory -Force $dir | Out-Null
    $file = Join-Path $dir "$($m.Name).mp4"
    if (-not (Test-Path $file)) {
        Copy-Item $sampleVideo $file
    }
    if ($m.LocalTrailer) {
        $trailerDir = Join-Path $dir 'trailers'
        New-Item -ItemType Directory -Force $trailerDir | Out-Null
        $trailerFile = Join-Path $trailerDir "$($m.Name)-trailer.mp4"
        if (-not (Test-Path $trailerFile)) {
            Copy-Item $sampleTrailer $trailerFile
        }
    }
}

$shows = @(
    @{ Name = 'Stranger Things (2016)'; Seasons = @{ 1 = 4; 2 = 2 } },
    @{ Name = 'Breaking Bad (2008)'; Seasons = @{ 1 = 4; 2 = 2 } },
    @{ Name = 'Severance (2022)'; Seasons = @{ 1 = 4 } },
    @{ Name = 'The Last of Us (2023)'; Seasons = @{ 1 = 3 } },
    @{ Name = 'Arcane (2021)'; Seasons = @{ 1 = 3 } },
    @{ Name = 'Chernobyl (2019)'; Seasons = @{ 1 = 3 } },
    @{ Name = 'Dark (2017)'; Seasons = @{ 1 = 3 } }
)

foreach ($s in $shows) {
    $showDir = Join-Path $showsDir $s.Name
    foreach ($seasonNum in $s.Seasons.Keys) {
        $epCount = $s.Seasons[$seasonNum]
        $seasonDir = Join-Path $showDir ('Season {0:D2}' -f $seasonNum)
        New-Item -ItemType Directory -Force $seasonDir | Out-Null
        for ($e = 1; $e -le $epCount; $e++) {
            $epFile = Join-Path $seasonDir ("{0} S{1:D2}E{2:D2}.mp4" -f $s.Name, $seasonNum, $e)
            if (-not (Test-Path $epFile)) {
                Copy-Item $sampleVideo $epFile
            }
        }
    }
}

Remove-Item $sampleVideo, $sampleTrailer -Force -ErrorAction SilentlyContinue
Write-Host "Sample media library created at $mediaRoot"
