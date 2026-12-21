# Jellyfin Stream UI Plugin (`Jellyfin.Plugin.StreamUI`)

An all-in-one **Jellyfin 12.4 (.NET 10)** server plugin that transforms **Jellyfin Web**, **official Jellyfin iOS Mobile**, and **official Jellyfin Android Mobile** into a modern cinema streaming interface with a retro Satellite Live TV mode — with zero external plugin dependencies and without modifying files inside Jellyfin's read-only web folder.

## Features

- **Zero External Dependencies:** Uses an in-memory ASP.NET Core `IStartupFilter` middleware to inject assets cleanly into `index.html` (works in Docker, Linux, Windows, and behind reverse-proxy subpaths).
- **Auto-Playing Trailers (Local + YouTube/TMDB):** Automatically plays local trailer files first (ad-free HTML5 video) and falls back to YouTube/TMDB trailers in the Hero Billboard, Desktop Hover Previews, and Details Modal — with one-click mute/unmute and replay.
- **Full Cinema Layout & Metadata:**
  - Full-bleed Hero Billboard with official ClearLogo, Match %, maturity badge (`PG-13`, `TV-MA`, `R`), community ★ & critic ratings, synopsis, and carousel switcher.
  - **Continue Watching** with progress bars, remaining time, live watched/unwatched updates, and one-click resume or removal.
  - **Top 10 in Your Library Today** with giant outlined numbers and vertical posters (backed by Apple U.S. Top 200 RSS + optional TMDb Trending).
  - **Floating Hover Preview Cards** on desktop with live muted trailers, horizontal & vertical scroll pass-through, and quick actions.
  - **Rich Details Modal** with trailer player, Cast (clickable search), Genres (clickable filter), TV Show Season/Episodes drawer, **Trailers & More**, and **More Like This**.
  - **My List** synced live with Jellyfin Favorites, **New & Popular**, **Movies**, **TV Shows**, **Instant Search**, and **Recently Added Notifications**.
- **Phone-First & Foldable Responsive:**
  - Phone / Compact (`< 600px`): Mobile featured poster card, top pill filters, category sheet, full-screen detail modal, and sticky bottom navigation bar with safe-area insets.
  - Foldable Unfolded / Tablet (`600px–1023px`) & Desktop (`≥ 1024px`): Full-bleed billboard and horizontal carousels.
- **Retro Satellite Live TV & Channel Surfing Mode:** One-click `Live TV` tab launches a retro sapphire time-grid EPG with live Picture-in-Picture preview, spontaneous daily non-repeating schedules across themed genre, daytime/nighttime flip, seasonal, premium, and 24/7 show channels, shared on-demand per-channel HLS streaming with server-side broadcast audio equalization (VAAPI + libx264 fallback), direct channel-number typing (e.g. `244`), and optional local promo/commercial breaks.
- **Safe Native Coexistence:** Login, Admin Dashboard, Plugin Settings, Preferences, and Jellyfin's native video player (including ExoPlayer on Android & AVPlayer on iOS) stay 100% untouched. Users can also switch back to Classic Jellyfin anytime from the profile menu.
- **Customizable in Dashboard:** Go to **Dashboard → Plugins → Stream UI** to customize Brand Name (default `STREAMUI`), custom Logo URL, Accent Color, Trailer Source Mode (`Auto` / `LocalOnly` / `RemoteOnly`), autoplay delay, feature toggles, and optional **Custom Live TV Channel Overrides (JSON)** to customize channel callsigns, display names, daypart flip names, colors, and studio affinities locally on your server.

## Installing on Your Jellyfin 12.4 Server

### Option 1: Jellyfin Plugin Repository (Recommended)
1. In Jellyfin, go to **Dashboard → Plugins → Repositories** and click **+**.
2. Set **Repository Name** to `Stream UI` and **Repository URL** to:
   ```
   https://raw.githubusercontent.com/AnthonyP05/jellyfin-stream-ui/main/manifest.json
   ```
3. Go to **Catalog → General → Stream UI**, click **Install**, and restart Jellyfin.
4. Open Jellyfin Web (or official Jellyfin iOS / Android Mobile app) and hard-refresh once.
5. Customize branding, trailers, and Live TV channels anytime under **Dashboard → Plugins → Stream UI**.

### Option 2: Manual Install
1. Download `jellyfin-plugin-stream-ui_2.0.0.0.zip` from [GitHub Releases](https://github.com/AnthonyP05/jellyfin-stream-ui/releases) (or build from source).
2. Extract `Jellyfin.Plugin.StreamUI.dll` and `meta.json` into a new folder inside your Jellyfin server's `plugins` directory:
   - **Linux / Docker:** `<jellyfin-config>/plugins/StreamUI_2.0.0.0/`
   - **Windows:** `%ProgramData%\Jellyfin\Server\plugins\StreamUI_2.0.0.0\`
3. Restart Jellyfin.

## Building from Source

Requires **.NET 10 SDK**.

```powershell
dotnet restore Jellyfin.Plugin.StreamUI\Jellyfin.Plugin.StreamUI.csproj
dotnet build Jellyfin.Plugin.StreamUI\Jellyfin.Plugin.StreamUI.csproj --no-restore -c Release
powershell -ExecutionPolicy Bypass -File scripts\package-plugin.ps1
```

## Platform Note

- **Web, official Jellyfin iOS Mobile, and official Jellyfin Android Mobile** are all themed automatically by this single server plugin.
- **Android TV (`jellyfin-androidtv`)** is a separate native Kotlin app that does not render `jellyfin-web`, so it requires a separate companion Android TV app (not included in this server-plugin-only build).

## License

This project is licensed under the **GNU General Public License v3.0 (GPL-3.0)** — see [LICENSE](LICENSE).
Third-party bundled libraries (including `hls.js`, Apache-2.0) are documented in [THIRD_PARTY_LICENSES.md](THIRD_PARTY_LICENSES.md).
