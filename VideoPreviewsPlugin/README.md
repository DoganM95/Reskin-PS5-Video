# Video Previews (Reskin PS5)

Playnite extension that plays game trailers inside the cover tiles of the **Reskin PS5 (Video)**
fullscreen theme. Videos are cropped (UniformToFill) to the cover frame, e.g. 1:1.

## How it works

1. The theme has `<ContentControl x:Name="ReskinVideoPreviews_CoverVideo" />` in
   `source/DerivedStyles/ListGameItemTemplate.xaml`. The extension fills it with a video player.
   The tile's title, platform logo and store badge sit in `<Grid x:Name="ReskinVideoPreviews_Overlay">`
   in `ListGameItemStyle.xaml`, which the extension fades out while a preview plays.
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
      by app id, others by exact name. Console and emulated games (PS2, Wii, PSP, …) are never
      matched to Steam by name only: a PS2 *Super Farm* is not the Steam game with that name.
   2. **YouTube** via yt-dlp. The search results are scored, and only a video whose title names the
      game is used:
      - PC games search for `"<name> official gameplay trailer"` and prefer short trailers.
      - Console and emulated games search for `"<name> <platform> gameplay"` (e.g. *Super Farm PS2
        gameplay*). The video has to show the right platform (`PS2`, `PCSX2`, `Dolphin`, …), and
        remakes or other platforms rank lower. ROM-style names are understood: *Incredible Hulk,
        The - Ultimate Destruction*, *DragonBall Z*, *Gripshift EU UMD PSP-WAR3X*.
      - Reactions, reviews, tier lists, music, cutscene compilations, TV shows and films with the
        same name, sequels (*Black Mirror 2* for *Black Mirror*) and spin-offs are skipped.
      - Long gameplay videos (common for older games) aren't downloaded whole: only the first
        ~10 minutes are fetched, which takes seconds.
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

## Settings

In fullscreen mode open *Menu → Extensions → Video Previews → Settings*. The settings screen is
made for a controller and stays open while you change things:

| Control | Action |
|---|---|
| D-pad up / down | move between settings (up from the first one reaches the section tabs) |
| D-pad left / right | change the value |
| A | toggle a switch, step a value, run an action |
| LB / RB (or the triggers) | previous / next section |
| B (or Esc, Alt+F4) | close |

Changes are saved automatically. Destructive actions (*Rebuild all*, *Delete all*, *Reset*) ask you
to press A a second time. A status line at the top shows how many previews are ready and how many
are being built. In desktop mode the same screen is under
*Add-ons → Extension settings → Generic → Video Previews*.

| Section | Setting | Default | |
|---|---|---|---|
| Playback | Play previews | Only the focused game | or *All visible games*, or *Off* |
| | Delay before a preview starts | 0.5 s | 0 = instantly, up to 10 s |
| | Hide title and logos during previews / Hide them after | on / 2 s | fades out the title, platform logo and store badge once the preview has played that long; they come back when the preview stops or the tile is focused again |
| | Sound for the focused game / Volume | off / 50 % | all other tiles are always muted |
| | Videos at once | 16 | *all visible* mode only. Playnite is 32-bit; each video costs ~27 MB |
| | Pause when Playnite is in the background | on | |
| Previews | Preview style | Highlight reel | or *Continuous trailer clip* |
| | Shots per reel / Seconds per shot | 8 / 3 s | |
| | Clip starts at / Clip length | 4 s / 30 s | continuous style only; length 0 = whole trailer |
| | Video quality | 480p | |
| Storage & offline | Build previews in the background | on | starts with Playnite and after library updates; also gives offline support |
| | Builds in parallel | 6 | plus one lane reserved for the focused game |
| | Include hidden games | off | |
| | Download from the internet | on | off = offline only (local videos) |
| | Keep downloaded previews | on | off = session-only temp folder, wiped when Playnite closes |
| | Build missing / Stop / Rebuild all / Delete all | | actions (desktop mode also has *Open preview folder*) |
| Sources | Steam store trailers, YouTube fallback | on | |
| | Use Extra Metadata Loader videos, Prefer microtrailers | on | |
| Advanced | ffmpeg, yt-dlp, cookies file, preview folder | empty | empty = auto-detect / default. Opens a file browser (see below) |
| | Skip the bogus safe-mode prompt | on | see below |
| | Reset all settings | | downloaded previews are kept |

Selecting one of the paths under *Advanced* opens a file browser inside the settings screen. It
starts in the folder of the current (or auto-detected) file with that file selected, and lists only
folders and matching files (`.exe`, or `.txt` for the cookies file):

| Control | Action |
|---|---|
| A / D-pad right | open a folder, choose a file |
| LB / D-pad left | up one folder; above a drive root is *This PC* |
| Y | type a path on the on-screen keyboard, prefilled with the current path |
| Triggers | page through long folders |
| B | cancel |

*This PC* has *Find it automatically* (clears the path), *Type a path*, shortcuts (current location,
WinGet apps, Downloads, Desktop, Documents, Program Files, Playnite) and your drives. In desktop
mode, Windows' own file and folder pickers are used instead.

The game menu has *Download preview video* and *Delete preview video*.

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
