# Video Previews (Reskin PS5)

Playnite extension that plays game trailers inside the cover tiles of the **Reskin PS5 (Video)**
fullscreen theme. Videos are cropped (UniformToFill) to the cover frame, e.g. 1:1.

## How it works

1. The theme has `<ContentControl x:Name="ReskinVideoPreviews_CoverVideo" />` in
   `source/DerivedStyles/ListGameItemTemplate.xaml`. The extension fills it with a video player.
   Without the extension installed, the theme still works normally and just shows covers.
2. Each tile plays a **highlight reel**: 8 shots of 3 s (24 s, looped) taken from across the whole
   trailer, each starting on a real scene cut. Intro logos, end cards, black and very dark frames
   (text cards) are skipped, and within each part of the trailer the shot with the most on-screen
   motion wins, so you see action instead of menus or talking heads. A continuous slice of the
   soundtrack plays underneath (only audible on the focused tile if sound is enabled).
3. Source video, in order:
   1. **Steam store trailers.** Steam lists the newest videos first, which are often update, DLC,
      anime, CGI or pre-order trailers. They are ranked by name instead (`gameplay` and `launch`
      score high; `anime`, `cgi`, `update`, `dlc`, `pre-order`, `teaser` and similar score low),
      with a small bonus for older videos, which are usually the base game. Steam games are matched
      by app id, others by exact name.
   2. **YouTube** via yt-dlp: `"<name> official gameplay trailer"`, the first result under 12 minutes
      whose title isn't a reaction, review, walkthrough, let's play, stream, etc.
   3. The trailer **Extra Metadata Loader** already downloaded, which also works offline.
4. Reels are built **in the background as soon as Playnite starts**, several at once (default 6,
   plus one lane always kept free for the focused game). Build order:
   1. the focused game (fast lane),
   2. tiles currently on screen, in screen order (tiles that scroll away drop back),
   3. the rest of the library: the current filter first, then recently played, installed, A–Z.

   One reel takes about 5–15 s, mostly spent downloading the trailer. From an empty cache, about
   35 reels were ready within 2 minutes of startup on the test machine. Builds run at below-normal
   CPU priority, Steam API calls are throttled to stay under its rate limit, and running builds are
   stopped when Playnite closes.
5. Until a reel is ready, the tile shows Extra Metadata Loader's video if there is one, then
   cross-fades to the reel the moment it's built. Reels are cached as
   `ExtensionsData/7c1e4a52-…/Videos/<game id>.reel.mp4`.

Steam only serves trailers as HLS/DASH streams, which WPF can't play. ffmpeg downloads the 480p
stream and renders the reel as H.264 MP4 (about 3–6 MB per game).

ffmpeg, yt-dlp and the cookies file are taken from Extra Metadata Loader's settings unless set here.

## Settings (Add-ons → Extension settings → Generic → Video Previews)

| Setting | Default | |
|---|---|---|
| Play preview videos on cover tiles | Only the focused / hovered game | or *All visible games at the same time*, or *Off* |
| Max videos at once in "all visible" mode | 16 | Playnite is 32-bit; each video costs ~27 MB. 0 = no limit (not recommended) |
| Delay before a preview starts | 0.5 s | 0 = instantly; also quick presets (instant / 0.5 / 1 / 2 / 5 s) in *Extensions → Video Previews* |
| Play sound for the focused game | off | all other tiles are always muted |
| Fetch videos from the internet | on | off = offline only (local videos) |
| Keep fetched videos on disk | on | off = session-only temp folder, wiped when Playnite closes |
| Build previews for the whole library in the background | on | starts with Playnite and after library updates; also gives offline support |
| Previews built in parallel | 6 | plus one lane reserved for the focused game |
| Preview style | Highlight reel | or *Continuous trailer clip* (old behaviour) |
| Highlight reel shots / seconds per shot | 8 / 3 s | |
| Clip start / length (continuous style only) / max height | 4 s / 30 s / 480 px | length 0 = whole trailer |

Menus: *Extensions → Video Previews* (switch mode, download all, clear cache) and the game menu
(*Download preview video*, *Delete preview video*).

Games with no video found are remembered for 14 days (`missing.json`) so they aren't looked up again
on every visit. *Download preview video* from the game menu ignores that list.

## Bonus: no more bogus "start in safe mode?" prompt

Playnite writes `safestart.flag` on startup and only deletes it after its startup library update
finishes. On a big library (imports, emulator scans, install-size scan) that can take minutes, so
closing Playnite before then, even normally with Alt+F4, makes the next start ask *"Playnite closed
unexpectedly while starting… start in safe mode?"*.

With **"Don't ask to start in safe mode after Playnite was closed normally"** (on by default), the
extension deletes the flag on a clean exit and once the UI has been up for 20 seconds. A real crash
during startup never reaches either point, so the prompt still appears when something actually broke.

## Build

No Visual Studio needed; the .NET Framework C# compiler is enough:

```powershell
.\build.ps1 -PlaynitePath "C:\path\to\Playnite" -Install
```

Close Playnite first when installing, the DLL is locked while it runs.
