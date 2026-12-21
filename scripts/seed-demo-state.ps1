$ErrorActionPreference = 'Stop'

$base = 'http://localhost:8097'
$h = 'MediaBrowser Client="DemoSeeder", Device="DevMachine", DeviceId="streamui-seed-001", Version="1.0.0"'
$auth = Invoke-RestMethod -Method Post "$base/Users/AuthenticateByName" -Headers @{ Authorization = $h } -ContentType 'application/json' -Body '{"Username":"demo","Pw":"DemoPass123!"}'
$ah = "$h, Token=`"$($auth.AccessToken)`""
$uid = $auth.User.Id

$items = (Invoke-RestMethod "$base/Users/$uid/Items?Recursive=true&IncludeItemTypes=Movie,Series&Fields=Overview,RemoteTrailers,CommunityRating,OfficialRating,LocalTrailerCount" -Headers @{ Authorization = $ah }).Items
Write-Host "Library now has $($items.Count) Movies & Series."

# Add 4 great titles to My List (Favorites)
$favTargets = @('Inception', 'Interstellar', 'Breaking Bad', 'Arcane')
foreach ($name in $favTargets) {
    $match = $items | Where-Object { $_.Name -like "*$name*" } | Select-Object -First 1
    if ($match) {
        Invoke-RestMethod -Method Post "$base/Users/$uid/FavoriteItems/$($match.Id)" -Headers @{ Authorization = $ah } | Out-Null
        Write-Host "Favorited: $($match.Name)"
    }
}

# Seed Continue Watching progress on 2 movies + 1 TV episode
$resumeMovies = @('Dune: Part Two', 'The Dark Knight')
foreach ($name in $resumeMovies) {
    $match = $items | Where-Object { $_.Name -like "*$name*" -and $_.Type -eq 'Movie' } | Select-Object -First 1
    if ($match -and $match.RunTimeTicks) {
        $pos = [int64]($match.RunTimeTicks * 0.42)
        $body = @{ ItemId = $match.Id; PositionTicks = $pos } | ConvertTo-Json
        Invoke-RestMethod -Method Post "$base/Sessions/Playing/Stopped" -Headers @{ Authorization = $ah } -ContentType 'application/json' -Body $body | Out-Null
        Write-Host "Seeded resume progress on Movie: $($match.Name)"
    }
}

$bb = $items | Where-Object { $_.Name -like '*Breaking Bad*' -and $_.Type -eq 'Series' } | Select-Object -First 1
if ($bb) {
    $eps = (Invoke-RestMethod "$base/Shows/$($bb.Id)/Episodes?UserId=$uid&Limit=2" -Headers @{ Authorization = $ah }).Items
    if ($eps.Count -ge 1 -and $eps[0].RunTimeTicks) {
        $ep = $eps[0]
        $pos = [int64]($ep.RunTimeTicks * 0.58)
        $body = @{ ItemId = $ep.Id; PositionTicks = $pos } | ConvertTo-Json
        Invoke-RestMethod -Method Post "$base/Sessions/Playing/Stopped" -Headers @{ Authorization = $ah } -ContentType 'application/json' -Body $body | Out-Null
        Write-Host "Seeded resume progress on Episode: $($bb.Name) - $($ep.Name)"
    }
}

# Mark Stranger Things S01E01 as watched so S01E02 appears as "Up Next" in Continue Watching
$st = $items | Where-Object { $_.Name -like '*Stranger Things*' -and $_.Type -eq 'Series' } | Select-Object -First 1
if ($st) {
    $eps = (Invoke-RestMethod "$base/Shows/$($st.Id)/Episodes?UserId=$uid&Limit=2" -Headers @{ Authorization = $ah }).Items
    if ($eps.Count -ge 1) {
        Invoke-RestMethod -Method Post "$base/Users/$uid/PlayedItems/$($eps[0].Id)" -Headers @{ Authorization = $ah } | Out-Null
        Write-Host "Marked watched for Up Next test: $($st.Name) - $($eps[0].Name)"
    }
}

# Verify plugin endpoints
$health = Invoke-RestMethod "$base/StreamUI/health"
Write-Host "Plugin Health: $($health | ConvertTo-Json -Compress)"

$inc = $items | Where-Object { $_.Name -like '*Inception*' } | Select-Object -First 1
if ($inc) {
    $tr = Invoke-RestMethod "$base/StreamUI/trailers/$($inc.Id)" -Headers @{ Authorization = $ah }
    Write-Host "Inception trailers resolved: $($tr.trailers.Count) (primary=$($tr.primary.source))"
}
