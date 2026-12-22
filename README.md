# Stream UI for Jellyfin

A server plugin that gives Jellyfin the look and feel of a modern streaming service, plus a retro satellite-style Live TV mode
made from your own library.

It works in Jellyfin Web and in the official iOS and Android mobile apps, which show the same web interface. You install one
plugin on the server; there is nothing to install on each device. Jellyfin's own web files are not modified.

**Requires Jellyfin 12.4.** The Android TV app is a separate native app that doesn't use the web interface, so it is not affected.

## Features

- **Home screen:** a featured title with a trailer, Continue Watching, Top 10, My List (your Jellyfin favorites), genre rows and
  "Because you watched".
- **Details:** trailers, seasons and episodes, cast, genres and similar titles, without leaving the page.
- **Hover previews** on desktop, and layouts for phones, foldables, tablets and large screens.
- **Search** across your movies and shows.
- **Live TV:** your library as a guide full of scheduled channels. See [Live TV](#live-tv).
- **Classic Jellyfin** stays one click away in the profile menu.

Signing in, the dashboard, preferences, the video player, and the music, book, home video and playlist pages remain Jellyfin's own.
Stream UI adds a "next episode" button to the player and can set a default streaming quality (see [Settings](#settings)).

## Install

### From the plugin repository (recommended)

1. In Jellyfin, open **Dashboard → Plugins → Repositories** and click **+**.
2. Enter `Stream UI` as the name and this address as the URL:
   ```
   https://raw.githubusercontent.com/AnthonyP05/jellyfin-stream-ui/main/manifest.json
   ```
3. Open the plugin catalog, choose **Stream UI**, click **Install**, and restart Jellyfin.
4. Reload Jellyfin in your browser or restart the app.

### By hand

1. Download the zip from the [releases page](https://github.com/AnthonyP05/jellyfin-stream-ui/releases).
2. Extract it into a new folder named `Stream UI_<version>` inside your server's `plugins` directory:
   - Linux and Docker: `<jellyfin config>/plugins/`
   - Windows: `%ProgramData%\Jellyfin\Server\plugins\`
3. Restart Jellyfin.

## Settings

Open **Stream UI** in the dashboard's side menu, under Plugins. Reload the page in your browser after saving.

### General

| Setting | What it does |
|---|---|
| Enable Stream UI | Turns the whole interface on or off. |
| Brand Name | The wordmark in the top-left corner. |
| Custom Logo Image URL | Shows an image instead of the wordmark. Every viewer's browser loads it from that address. |
| Accent Color (Hex) | Color of buttons, progress bars and highlights. |
| Default streaming quality | A limit for videos, for example to save upload bandwidth. Jellyfin converts every video above it, which costs picture quality. Applied once in each browser when you change it; viewers can still pick another quality in Jellyfin's playback settings. The default uses Jellyfin's own setting and takes back a limit applied earlier. Live TV uses the limit too, for everyone; without one it stays at or below 5 Mbps. |
| Allow Switching to Classic Jellyfin UI | Adds a switch to Jellyfin's own interface to the profile menu. |

### Home Screen & Trailers

| Setting | What it does |
|---|---|
| Trailer Source | Local trailer files first and then YouTube, only local files, or only YouTube. |
| Auto-play Hero Billboard Trailers | Plays a trailer for the featured title at the top of the home screen. |
| Auto-play Trailers on Hover | Plays a muted trailer in the hover preview on desktop. |
| Hero Trailer Start Delay | How long to wait before the featured trailer starts, in milliseconds. |
| Start Trailers Muted | Recommended, because browsers block automatic playback with sound. |
| Show Top 10 rows | Ranks titles you own by the U.S. charts. See [Outbound requests](#outbound-requests). |
| TMDb API Key | Optional. Adds TMDb's trending and popular titles to the charts. |
| Show Match % Score, Show Star & Critic Ratings | Show or hide the match percentage and the ratings. |

### Satellite Live TV

| Setting | What it does |
|---|---|
| Enable Live TV | Off removes the button, stops running channels and closes the Live TV part of the server. |
| Ad breaks | **Only when you have ad clips or local trailer files** (default), **Always**, or **Off**. |
| Longest ad break | Limit for a single break, 30 to 600 seconds (default 180). |
| Let viewers turn ads off | Adds an Ads button to Live TV. A viewer who turns ads off gets a different lineup. |
| Ad clips folder | Folder on the server with your own clips. See [Your own ad clips](#your-own-ad-clips). |
| Live TV time zone | For example `Europe/Paris`. Empty means the server's time zone, which is UTC in most Docker containers. |
| Max Auto-Generated Channels | Upper limit for the number of channels, 8 to 120. |
| Enable Seasonal & Holiday Programming | Favors holiday and seasonal titles and adds a seasonal channel. |
| Custom Live TV Channel Overrides | JSON, by channel number, to change a channel's name and choose its shows. See [Your own channels](#your-own-channels). |

## Live TV

Stream UI builds channels from the movies and episodes in your library: themed genre channels, movie channels, kids channels and
round-the-clock channels for single shows. The schedule runs on without a daily restart: one show follows the other, and a series goes
on with its next episode, also after a server restart. It is the same for everyone, so people watching the same channel see the same
moment. Movies and episodes you add join the schedule the next morning; changed settings apply at once.

The server streams a channel through FFmpeg while someone watches it, and everyone on that channel shares one stream. It uses
hardware encoding (VAAPI) on Linux when that works, and the processor otherwise. Up to six channels can be shared at the same time;
any further ones play through Jellyfin's normal per-viewer streaming.

**Keys:** arrow keys or Page Up/Down change the channel, digits jump to a number, `G` opens the guide, `L` returns to the last
channel, `R` picks a random one, `C` toggles captions, `M` mutes, `E` toggles volume leveling, `A` toggles ads if you allow it, and
`Esc` goes back.

### Your own channels

**Custom Live TV Channel Overrides** takes a JSON object with the numbers of the channels you want to change. Leave out what should
stay as it is.

```json
{
  "4": {
    "callSign": "EXMP",
    "name": "Example Network",
    "only": [{ "type": "series", "studios": ["Example Network"] }]
  },
  "299": {
    "name": "My Cartoons",
    "nightName": "My Cartoons at Night",
    "only": [
      { "titles": ["First Show", "Second Show"] },
      { "type": "movie", "genres": ["Animation"], "ratings": ["G", "PG"] }
    ],
    "nightOnly": [{ "genres": ["Comedy"], "to": 2005 }],
    "not": [{ "titles": ["Third Show"] }]
  }
}
```

- `callSign`, `name` and `badgeColor` (such as `"#38bdf8"`) change how the channel looks in the guide.
- `only` is a list of rules. The channel shows what fits at least one of them and nothing else. If nothing in your library fits, the
  channel is off the air until something does.
- `not` is a list of rules for what the channel never shows.
- Channels 296 and 299 change at 8 PM: `nightCallSign`, `nightName` and `nightOnly` apply until 6 AM. Channel 296 also has a late block
  on Saturdays from 11 PM to 4 AM, with `lateNightCallSign`, `lateNightName` and `lateNightOnly`.
- `preferredStudios` is a weaker version of `only`: the channel keeps its own choice if fewer than three titles match.

Everything in a rule has to fit:

| Condition | Meaning |
|---|---|
| `type` | `"movie"` or `"series"` |
| `titles` | Full titles of movies or series |
| `studios` | Full names as Jellyfin shows them. For a series these are its networks. |
| `genres` | Genres as Jellyfin shows them, or `"Anime"` |
| `ratings` | Parental ratings, such as `"PG"` |
| `from`, `to` | First and last year of the movie or episode |

Kids channels (288 to 303, except at night) never show titles rated R, NC-17 or TV-MA. The channels from 601 on are for one show each,
so the rules don't apply to them.

### Your own ad clips

Point **Ad clips folder** at a folder the Jellyfin server can read (in Docker, a path inside the container). After saving, the
settings page says how many clips it found there.

- Accepted files: `.mp4`, `.m4v`, `.webm` and `.mov`. Subfolders are included.
- Clips in a subfolder named `kids` play on the kids channels. With fewer than ten of them, other clips fill in.
- Clips longer than **Longest ad break** never play, and no clip is cut short.
- A file that doesn't say how long it is can't be used. The server log names it; converting it to a regular MP4 helps.
- Folders with `_quarantine` in their name are skipped.
- New clips join the schedule the next morning. In Auto mode, the first clip you add turns breaks on within a few minutes.

## Outbound requests

The plugin contacts these services and no others:

| Service | When | How to turn it off |
|---|---|---|
| Apple's U.S. movie and TV charts (`itunes.apple.com`) | The server fetches them about every 6 hours while Top 10 rows are on. | Turn off **Show Top 10 rows**. |
| TMDb (`api.themoviedb.org`) | The server asks for trending titles, only if you entered an API key and Top 10 rows are on. | Remove the key, or turn off **Show Top 10 rows**. |
| YouTube (`www.youtube.com`) | The viewer's browser loads a trailer from YouTube when a title has no local trailer. | Set **Trailer Source** to local files only. |

Nothing about your library or your viewers is sent to Apple or TMDb. The browser loads a YouTube trailer directly, so YouTube sees
that viewer's address, like any embedded video.

## Troubleshooting

- **Nothing changed after installing or updating:** restart Jellyfin, then reload the page without the cache (Ctrl+F5, or Cmd+Shift+R
  on a Mac). In the mobile apps, close the app fully and open it again.
- **Live TV programs run at the wrong time of day:** set **Live TV time zone**. Most Docker containers run on UTC.
- **No ad breaks:** in Auto mode, breaks appear only when there are ad clips or local trailer files the server can read.
- **Channel overrides have no effect:** a typing mistake in the JSON turns all of them off. The server log says so.
- **Live TV doesn't start:** check that FFmpeg works in Jellyfin's playback settings, and look for "Live TV" in the server log.
- **No Top 10 rows:** they appear after the server has fetched the charts for the first time, which needs internet access.
- **You want Jellyfin's own interface back:** use the toggle in the profile menu, or turn off **Enable Stream UI**.

## Uninstall

Open **Dashboard → Plugins → Stream UI**, click **Uninstall**, and restart Jellyfin. Your library, watch history and favorites are
Jellyfin's own and stay as they are. A streaming quality applied by the plugin stays in each browser until it is changed in
Jellyfin's playback settings.

## Build from source

With the .NET 10 SDK (Linux, macOS or Windows):

```bash
dotnet build Jellyfin.Plugin.StreamUI/Jellyfin.Plugin.StreamUI.csproj -c Release
dotnet test tests/Jellyfin.Plugin.StreamUI.Tests/Jellyfin.Plugin.StreamUI.Tests.csproj -c Release
```

With only Docker, `scripts/package-plugin.sh --docker --test` builds, tests and packages the plugin. See
[docs/RELEASING.md](docs/RELEASING.md) for making a release.

## License

[GNU General Public License v3.0](LICENSE). Bundled libraries are listed in [THIRD_PARTY_LICENSES.md](THIRD_PARTY_LICENSES.md).

Stream UI is an independent project and is not affiliated with Jellyfin, Apple, TMDb or YouTube.
