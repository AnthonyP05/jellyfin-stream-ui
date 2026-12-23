# Changelog

## 2.1.1.1

Requires Jellyfin 12.4. Your settings are kept.

### Changed

- **Continue Watching** starts with what you watched last. Before, the next episodes of your shows came after everything you had left
  halfway, however long ago.

### Fixed

- **Continue Watching** left out some titles when you hide a library from your home screen: the half-watched ones whose links to their
  library are missing in Jellyfin. Their shows went to the far end of the row, and started the episode over instead of resuming it.
- An episode you had open in another tab or on another device no longer comes back as half-watched after you finished it.

## 2.1.1.0

Requires Jellyfin 12.4. Your settings are kept.

### Fixed

- **Watching a show again:** a show you finished once now stays in Continue Watching with its next episode, and its play button goes on
  from there.
- **Continue Watching** shows where you are now in a show: an episode you left halfway no longer hides the next one after you finished
  others.
- Marking something as unwatched clears its progress bars right away.
- **Watched shows:** some shows always said "Watched", even after you marked them as unwatched. The preview card of a show now knows
  whether you have watched it, too.
- An episode of a show you marked as unwatched no longer turns watched again when you only start it.
- **Next episode:** in some shows the player didn't offer the next episode, and removing the show from Continue Watching didn't last.
- **Slow videos:** when a video took more than about four seconds to start, Stream UI went back to the show and the video started later
  by itself. It now waits, and the loading screen has a Cancel button.
- **Updates arrive right away,** also when a proxy or CDN such as Cloudflare in front of Jellyfin keeps copies of the plugin's files.
- **My List,** likes and watched films are up to date after reloading the page. New ones could go missing for up to half an hour.

## 2.1.0.0

Requires Jellyfin 12.4. Your settings are kept.

### Changed

- **Faster start:** the server prepares the home screen and the Live TV guide by itself after a restart or a settings change, and
  remembers what each user can see. If the library isn't ready yet, Home shows Continue Watching and the new titles right away.
- **Ad breaks** in Live TV have three modes: only when you have ad clips or local trailer files (default), always, or off. You can set
  the longest allowed break, and choose whether viewers may turn ads off for themselves.
- **The settings** have their own link in the dashboard's side menu, under Plugins.
- **Ad clips folder:** the settings page says how many clips it found, or that Jellyfin can't read the folder.
- **Live TV time zone** is a setting. Set it if programs run at the wrong time of day, which is common in Docker.
- **Default streaming quality** is a setting, and there is no limit unless you choose one. Before, each browser was limited to 3 Mbps
  once, so Jellyfin converted better videos and they looked worse. That limit is taken back unless the viewer picked another quality.
  Live TV uses the setting too. Without a limit it stays at or below 5 Mbps, as before.
- **Turning Live TV off** now also stops running channels and closes the Live TV part of the server.
- **Top 10 rows** only appear when there is a real chart. The server fetches the charts in the background, and makes no requests for them
  while the rows are off.
- **Featured trailers** play to the end, up to 60 seconds, before the next title is shown.
- **Continue Watching** on a computer has no play button on the pictures any more: the preview that opens over them has one.
- **The Live TV guide** on a computer has its controls in the top bar, where the categories used to be, which leaves more room for the
  channels. Phones and small windows keep the categories. There is now one Full Screen button instead of three; clicking the picture
  works too.
- **Live TV line-ups** run on without starting over every day at 6 AM: one show follows the other, and a series goes on with its next
  episode. Channels for a single show play it in order from start to end. The line-ups differ from version 2.0 after the update.
- Adding to your library no longer reshuffles what is on in Live TV, not even with a server restart; new titles join the schedule the next
  morning. When something is removed, only the channels that were going to show it change, from that program on.
- **Channel overrides** can choose the shows of a channel: only certain networks, titles, genres, ratings or years, or everything but
  those. The README has an example.
- On channels with only a few shows, these take turns instead of the longest one being on most of the day.
- Shows with a 24/7 channel of their own are on the other channels as well.
- **Holiday titles** are recognized more carefully: vacations, Halloween movies and Scrooge McDuck no longer count as Christmas.
- A user's catalog can only be read by that user, administrators and API keys.

### Fixed

- Signing out or switching users or servers clears everything the previous user had on screen.
- Live TV programs no longer overlap at 6 AM, and long programs play through to the end.
- A channel only airs the episodes that fit it. Before, one Christmas episode put the whole series on the seasonal channel, and one episode
  for children put a series for adults on a kids channel.
- Ad clips play for as long as they really last, WebM files included. One unreadable subfolder no longer hides all clips.
- Live TV is much quieter. It was a lot louder than the rest of Jellyfin, most of all right after tuning in.
- Volume leveling makes all shows about equally loud. Cartoons used to be much louder than dramas.
- HDR movies in Live TV have their full colors instead of looking pale and gray, with the FFmpeg that comes with Jellyfin.
- Live TV no longer pauses for a few seconds at the start of programs whose video is sent as it is.
- Live TV reconnects by itself after a short interruption, and says so when a channel or the guide can't be loaded.
- Dramas and anime with a family rating air in story order.
- Series filed under "Action & Adventure" or "Sci-Fi & Fantasy" appear on the action, science fiction and fantasy channels.
- Watching many channels at once no longer stops a channel somebody is watching.
- Captions in Live TV match the picture for viewers who join a running channel.
- Browser shortcuts such as Ctrl+R work in Live TV, and buttons can be used with the keyboard.
- A library that is empty or can't be loaded shows a message and a "Try again" button instead of loading forever.
- Search, details and episode lists no longer show results of an earlier request.
- The "next episode" card follows what is really playing.
- The player has its back button and title again when a title was started from Stream UI.
- Starting a title shows one loading spinner instead of two on top of each other.
- Jellyfin's classic home page no longer shows up for a moment on the way to the dashboard and the preferences, or back.
- Jellyfin's own pages for music, books, home videos, playlists, lyrics, the play queue and metadata are no longer covered.
- Long genre, My List and search pages open faster.
- Audio and subtitle choices are remembered per user.

## 2.0.0.0

- Renamed to Stream UI.
- Live TV with an original channel line-up, channel overrides in the dashboard, shared streams and volume leveling.
- Smoother hover previews and scrolling.
