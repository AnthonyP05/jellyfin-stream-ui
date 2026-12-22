<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/banner-dark.svg">
    <img src="docs/banner-light.svg" width="720" alt="Stream UI">
  </picture>
</p>

<h3 align="center">Your Jellyfin library as a streaming service, with a TV guide that never ends.</h3>

<p align="center">
  <a href="https://github.com/AnthonyP05/jellyfin-stream-ui/releases/latest"><img src="https://img.shields.io/github/v/release/AnthonyP05/jellyfin-stream-ui?style=flat-square&labelColor=30363D&color=0F766E&label=release" alt="Latest release"></a>
  <a href="#quick-start"><img src="https://img.shields.io/badge/Jellyfin-12.4-0F766E?style=flat-square&labelColor=30363D" alt="Jellyfin 12.4"></a>
  <a href="#on-every-screen"><img src="https://img.shields.io/badge/works%20in-Web%20%C2%B7%20iOS%20%C2%B7%20Android-0F766E?style=flat-square&labelColor=30363D" alt="Works in Jellyfin Web and the iOS and Android apps"></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-GPL--3.0-0F766E?style=flat-square&labelColor=30363D" alt="GPL-3.0 license"></a>
</p>

<p align="center">
  <strong>
  <a href="#quick-start">Quick start</a> &nbsp;·&nbsp;
  <a href="#features">Features</a> &nbsp;·&nbsp;
  <a href="#live-tv">Live TV</a> &nbsp;·&nbsp;
  <a href="#how-it-works">How it works</a> &nbsp;·&nbsp;
  <a href="#settings">Settings</a> &nbsp;·&nbsp;
  <a href="#troubleshooting">Troubleshooting</a>
  </strong>
</p>

<p align="center">
  <img src="docs/demo.webp" width="100%" alt="Demo: scrolling the home screen, opening a series and its episodes, then switching to Live TV, changing channels in the guide and watching one full screen.">
</p>
<p align="center"><sub>Browse, pick an episode, or just turn on the TV. <a href="docs/demo.mp4">Watch the 20 s MP4</a>.<br>This is the real interface with a made-up library: every title, poster and channel in these pictures is invented.</sub></p>

<details>
<summary><b>High-resolution screenshots</b>: home screen, rows, a series</summary>
<p align="center">
  <img src="docs/home.jpg" width="100%" alt="The home screen with a featured title and Continue Watching.">
  <img src="docs/rows.jpg" width="100%" alt="The Top 10, My List and newly added rows.">
  <img src="docs/details.jpg" width="100%" alt="The details of a series with its cast, genres and episodes.">
</p>
</details>

**Stream UI** is a plugin for your Jellyfin server. It gives Jellyfin Web and the official mobile apps the look and feel of a modern
streaming service, and turns the movies and shows you already have into a retro satellite TV lineup with its own guide. You install it
once on the server; there is nothing to install on each device, and Jellyfin's own web files are not modified.

## Quick start

Add this address in Jellyfin under **Dashboard → Plugins → Repositories → +**, with `Stream UI` as the name:

```
https://raw.githubusercontent.com/AnthonyP05/jellyfin-stream-ui/main/manifest.json
```

Then open the plugin catalog, choose **Stream UI**, click **Install**, and restart Jellyfin. Reload Jellyfin in your browser or restart
the app, and the new home screen is there.

**Needs** Jellyfin 12.4. The Android TV app is a separate native app that doesn't use the web interface, so it is not affected.

<details>
<summary><b>Install by hand</b></summary>

1. Download the zip from the [releases page](https://github.com/AnthonyP05/jellyfin-stream-ui/releases).
2. Extract it into a new folder named `Stream UI_<version>` inside your server's `plugins` directory:
   - Linux and Docker: `<jellyfin config>/plugins/`
   - Windows: `%ProgramData%\Jellyfin\Server\plugins\`
3. Restart Jellyfin.

</details>

<details>
<summary><b>Uninstall</b></summary>

Open **Dashboard → Plugins → Stream UI**, click **Uninstall**, and restart Jellyfin. Your library, watch history and favorites are
Jellyfin's own and stay as they are. A streaming quality applied by the plugin stays in each browser until it is changed in
Jellyfin's playback settings.

</details>

## Features

<table>
<tr>
<td width="50%" valign="top"><b>A home screen worth opening</b><br>A featured title with a trailer, Continue Watching, My List (your Jellyfin favorites), genre rows and "Because you watched".</td>
<td width="50%" valign="top"><b>Live TV from your own library</b><br>A guide full of scheduled channels made from your movies and episodes. Turn it on and something is already playing.</td>
</tr>
<tr>
<td valign="top"><b>Everything about a title in one place</b><br>Trailers, seasons and episodes, cast, genres and similar titles, without leaving the page.</td>
<td valign="top"><b>Top 10 of what you own</b><br>Ranks the titles in your library by the current U.S. movie and TV charts. Optional.</td>
</tr>
<tr>
<td valign="top"><b>Hover previews</b><br>On a computer, rest the pointer on a title for a trailer, its details and quick buttons.</td>
<td valign="top"><b>Search and next episode</b><br>Search across your movies and shows, and a "next episode" button in the player.</td>
</tr>
<tr>
<td valign="top"><b>Your name on it</b><br>Set the wordmark or a logo and the accent color, and choose whether to show the Top 10, scores and ratings.</td>
<td valign="top"><b>One click back</b><br>Classic Jellyfin stays in the profile menu, for anyone who prefers it.</td>
</tr>
</table>

Signing in, the dashboard, preferences, the video player, and the music, book, home video and playlist pages remain Jellyfin's own.

### On every screen

Layouts for phones, foldables, tablets and large screens, in the browser and in the official iOS and Android apps.

<table>
<tr>
<td width="33%"><img src="docs/phone-home.jpg" width="100%" alt="The home screen on a phone."></td>
<td width="33%"><img src="docs/phone-details.jpg" width="100%" alt="A series with its episodes on a phone."></td>
<td width="33%"><img src="docs/phone-guide.jpg" width="100%" alt="Live TV with the channel list on a phone."></td>
</tr>
</table>

## Live TV

<p align="center">
  <img src="docs/guide.jpg" width="100%" alt="The Live TV guide: channels on the left, tonight's programs in a timeline, and the current channel playing in the corner.">
</p>

Stream UI builds channels from the movies and episodes in your library: themed genre channels, movie channels, kids channels and
round-the-clock channels for single shows. The schedule runs on without a daily restart: one show follows the other, and a series goes
on with its next episode, also after a server restart. It is the same for everyone, so people watching the same channel see the same
moment. Movies and episodes you add join the schedule the next morning; changed settings apply at once.

The server streams a channel through FFmpeg while someone watches it, and everyone on that channel shares one stream. It uses
hardware encoding (VAAPI) on Linux when that works, and the processor otherwise. Up to six channels can be shared at the same time;
any further ones play through Jellyfin's normal per-viewer streaming.

| Key | What it does |
|---|---|
| Arrow keys, Page Up / Page Down | Change the channel |
| `0` to `9` | Jump to a channel number |
| `G` | Open the guide |
| `L` / `R` | Last channel / a random one |
| `C` / `M` | Captions / mute |
| `E` | Volume leveling, so that loud and quiet programs sound alike |
| `A` | Ad breaks on or off, if you allow it |
| `Esc` | Back |

<details>
<summary><b>Full screen</b></summary>
<p align="center">
  <img src="docs/live.jpg" width="100%" alt="A channel in full screen with the program, what is up next and the controls.">
</p>
</details>

### Your own channels

Rename channels and choose what they play, by title, studio, genre, rating or year.

<details>
<summary><b>Channel rules</b>: example and all options</summary>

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

</details>

### Your own ad clips

Put your own clips between two shows: home-made bumpers, a station ident, a family video, or anything else you made.

<details>
<summary><b>Clip folder</b>: files, kids clips and limits</summary>

Point **Ad clips folder** at a folder the Jellyfin server can read (in Docker, a path inside the container). After saving, the
settings page says how many clips it found there.

- Accepted files: `.mp4`, `.m4v`, `.webm` and `.mov`. Subfolders are included.
- Clips in a subfolder named `kids` play on the kids channels. With fewer than ten of them, other clips fill in.
- Clips longer than **Longest ad break** never play, and no clip is cut short.
- A file that doesn't say how long it is can't be used. The server log names it; converting it to a regular MP4 helps.
- Folders with `_quarantine` in their name are skipped.
- New clips join the schedule the next morning. In Auto mode, the first clip you add turns breaks on within a few minutes.

</details>

## How it works

<p align="center">
  <img src="docs/architecture.png" width="100%" alt="Your screens talk to your Jellyfin server. There, the Stream UI plugin adds the interface, the home screen, the TV schedule and the channel streams, all from your library.">
</p>

1. **Interface.** The plugin adds its styles and scripts to Jellyfin Web's page while the server sends it. Nothing on disk is changed,
   so turning the plugin off brings Jellyfin's own interface back.
2. **Schedule.** The server plans every channel from your library. The plan is the same for all viewers and carries on after a restart.
3. **Streams.** The first viewer of a channel starts its stream, and everyone who joins shares it.

## Settings

Open **Stream UI** in the dashboard's side menu, under Plugins. Reload the page in your browser after saving.

<details>
<summary><b>General</b>: name, logo, color, streaming quality</summary>

| Setting | What it does |
|---|---|
| Enable Stream UI | Turns the whole interface on or off. |
| Brand Name | The wordmark in the top-left corner. |
| Custom Logo Image URL | Shows an image instead of the wordmark. Every viewer's browser loads it from that address. |
| Accent Color (Hex) | Color of buttons, progress bars and highlights. |
| Default streaming quality | A limit for videos, for example to save upload bandwidth. Jellyfin converts every video above it, which costs picture quality. Applied once in each browser when you change it; viewers can still pick another quality in Jellyfin's playback settings. The default uses Jellyfin's own setting and takes back a limit applied earlier. Live TV uses the limit too, for everyone; without one it stays at or below 5 Mbps. |
| Allow Switching to Classic Jellyfin UI | Adds a switch to Jellyfin's own interface to the profile menu. |

</details>

<details>
<summary><b>Home screen and trailers</b>: trailers, Top 10, scores</summary>

| Setting | What it does |
|---|---|
| Trailer Source | Local trailer files first and then YouTube, only local files, or only YouTube. |
| Auto-play Hero Billboard Trailers | Plays a trailer for the featured title at the top of the home screen. |
| Auto-play Trailers on Hover | Plays a muted trailer in the hover preview on desktop. |
| Hero Trailer Start Delay | How long to wait before the featured trailer starts, in milliseconds. |
| Start Trailers Muted | Recommended, because browsers block automatic playback with sound. |
| Show Top 10 rows | Ranks titles you own by the U.S. charts. See [Outbound requests](#outbound-requests). |
| TMDb API Key | Optional. Adds TMDB's trending and popular titles to the charts. |
| Show Match % Score, Show Star & Critic Ratings | Show or hide the match percentage and the ratings. |

</details>

<details>
<summary><b>Satellite Live TV</b>: ad breaks, time zone, channels</summary>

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

</details>

## Outbound requests

The plugin contacts these services and no others:

| Service | When | How to turn it off |
|---|---|---|
| Apple's U.S. movie and TV charts (`itunes.apple.com`) | The server fetches them about every 6 hours while Top 10 rows are on. | Turn off **Show Top 10 rows**. |
| TMDB (`api.themoviedb.org`) | The server asks for trending titles, only if you entered an API key and Top 10 rows are on. | Remove the key, or turn off **Show Top 10 rows**. |
| YouTube (`www.youtube.com`) | The viewer's browser loads a trailer from YouTube when a title has no local trailer. | Set **Trailer Source** to local files only. |

Nothing about your library or your viewers is sent to Apple or TMDB. The browser loads a YouTube trailer directly, so YouTube sees
that viewer's address, like any embedded video.

## Troubleshooting

<details>
<summary><b>Common problems</b> and what to do</summary>

- **Nothing changed after installing or updating:** restart Jellyfin, then reload the page without the cache (Ctrl+F5, or Cmd+Shift+R
  on a Mac). In the mobile apps, close the app fully and open it again.
- **Live TV programs run at the wrong time of day:** set **Live TV time zone**. Most Docker containers run on UTC.
- **No ad breaks:** in Auto mode, breaks appear only when there are ad clips or local trailer files the server can read.
- **Channel overrides have no effect:** a typing mistake in the JSON turns all of them off. The server log says so.
- **Live TV doesn't start:** check that FFmpeg works in Jellyfin's playback settings, and look for "Live TV" in the server log.
- **No Top 10 rows:** they appear after the server has fetched the charts for the first time, which needs internet access.
- **You want Jellyfin's own interface back:** use the toggle in the profile menu, or turn off **Enable Stream UI**.

</details>

## Development

With the .NET 10 SDK (Linux, macOS or Windows):

```bash
dotnet build Jellyfin.Plugin.StreamUI/Jellyfin.Plugin.StreamUI.csproj -c Release
dotnet test tests/Jellyfin.Plugin.StreamUI.Tests/Jellyfin.Plugin.StreamUI.Tests.csproj -c Release
```

With only Docker, `scripts/package-plugin.sh --docker --test` builds, tests and packages the plugin. See
[docs/RELEASING.md](docs/RELEASING.md) for making a release.

## License

[GNU General Public License v3.0](LICENSE). Bundled libraries are listed in [THIRD_PARTY_LICENSES.md](THIRD_PARTY_LICENSES.md).

**About the content.** Stream UI comes without any movies, shows, trailers, artwork, TV channels or streams. It only shows and plays what
is in your own Jellyfin library, plus the YouTube trailers linked there, so please use it with media you have the right to use. The
library in the pictures on this page doesn't exist: its titles, people, plots, artwork and channels are invented, and any resemblance to
real ones is a coincidence.

**Trademarks.** Stream UI is an independent project. It is not affiliated with, endorsed or sponsored by Jellyfin, Apple, TMDB, YouTube, or
any streaming service or TV network. All product names belong to their owners. This product uses TMDB and the TMDB APIs but is not
endorsed, certified, or otherwise approved by TMDB.
