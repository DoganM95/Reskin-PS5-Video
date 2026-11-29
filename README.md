# ReskinPS5
PS5 Reskin for Playnite

## Reskin PS5 (Video)

> **Credits:** Reskin PS5 is made by **[The Kersal Massive](https://github.com/TheKersalMassive)**:
> the original theme is at [TheKersalMassive/ReskinPS5](https://github.com/TheKersalMassive/ReskinPS5).
> All of the theme's design is theirs. This fork only adds the video previews.

This fork plays a short **gameplay highlight reel** inside every cover tile in fullscreen mode:
8 fast shots taken from each game's best trailer, cropped to the square cover. You can play it only
for the focused game or for all visible games at once. Reels are built in the background when
Playnite starts and kept on disk, so they also work offline.

### Install

1. Download both files from the **[latest release](https://github.com/DoganM95/Reskin-PS5-Video/releases/latest)** and double-click them (or drag them onto Playnite) to install:
   - Theme: [`RePS5Video_…_1_13.pthm`](https://github.com/DoganM95/Reskin-PS5-Video/releases/download/v1.13.2/RePS5Video_01d24c85-abc1-4e2f-93f3-aaa456def789_1_13.pthm)
   - Video add-on: [`ReskinVideoPreviews_…_1_4.pext`](https://github.com/DoganM95/Reskin-PS5-Video/releases/download/v1.13.2/ReskinVideoPreviews_7c1e4a52-9d3b-4f6e-a8b1-5e2c0d9f7a31_1_4.pext)
2. Install **ffmpeg**, which is needed to build the previews:
   ```powershell
   winget install Gyan.FFmpeg
   ```
   If you use [Extra Metadata Loader](https://github.com/darklinkpower/PlayniteExtensionsCollection)
   and have already set its ffmpeg path, nothing else is needed. Otherwise set the path under
   *Advanced* in the add-on's settings (*Menu → Extensions → Video Previews → Settings*).
3. *Optional:* [yt-dlp](https://github.com/yt-dlp/yt-dlp) for games that aren't on Steam
   (`winget install yt-dlp.yt-dlp`, or the path from Extra Metadata Loader).
4. Restart Playnite, then pick **Reskin PS5 (Video)** in fullscreen mode under
   *Settings → Appearance → Theme*.

Requires Playnite 10. Without the add-on, the theme works like the original and shows plain covers.
All options (playback mode, delay, sound, offline downloads, parallel builds, …) live in a
controller-friendly settings screen under *Menu → Extensions → Video Previews → Settings* and are
described in the [add-on README](VideoPreviewsPlugin/README.md).

### Build from source

```powershell
.\pack.ps1 -PlaynitePath "C:\path\to\Playnite"
```

This compiles the add-on with the C# compiler that ships with Windows (no Visual Studio needed) and
writes both packages to `dist\`. Attach them to a new GitHub release to publish an update.

---

*Original Reskin PS5 documentation:*

![Main](https://raw.githubusercontent.com/TheKersalMassive/ReskinPS5/main/Media/screenshot_01.jpg)

![Game](https://user-images.githubusercontent.com/90322803/156723512-9a938bc5-0990-460e-a139-f0ace105d9e5.jpg)

![Border](https://raw.githubusercontent.com/TheKersalMassive/ReskinPS5/main/Media/custom_02.jpg)
  
![Labels](https://raw.githubusercontent.com/TheKersalMassive/ReskinPS5/main/Media/labels_01.jpg)


# FAQ

## How I do get icons/logos at the top?
You must create a preset filter in Playnite and name it as one of the below to get an icon:
```
Atari
Atari 2600
Atari Jaguar
Battle Net
EA Play
Epic Games Store
Game Boy
Game Boy Advance
Game Boy Color
GOG
itch.io
MAME
Moonlight
Nintendo 64
Nintendo 3DS
Nintendo DS
Nintendo Entertainment System
Nintendo Gamecube
Nintendo Switch
Nintendo Wii U
Nintendo Wii
Nintendo
Nvidia Gamestream
Origin
PC
Playstation 2
Playstation 3
Playstation 4
Playstation 5
Playstation
PSOne
PSP
PS Vita
Quest VR
Prime Gaming
Rockstar
Sega
Sega CD
Sega Dreamcast
Sega Genesis
Sega Genesis 32X
Sega Master System
Sega Mega Drive
Sega Mega Drive 32X
Sega Saturn
Sega Saturn JAP
Super Nintendo
Steam
TurboGrafx-16
Ubisoft Connect
Windows
XBOX 360
XBOX Classic
XBOX Games Pass
XBOX Series X
XBOX
XCloud
```

<!-- 
## How I do get platform label on the game cover?
You must ensure you have the specified the following Platforms in your Libary Manager in Desktop mode 

To set a Platform Specification, go to:    
*Library Manager > Platforms > Platform Specification*

```
Microsoft XBOX
Microsoft XBOX 360
Microsoft XBOX One
Microsoft XBOX Series
Nintendo GameCube
Nintendo Switch
Nintendo Wii
Nintendo Wii U
Sony Playstation 2
Sony Playstation 3
Sony Playstation 4
Sony Playstation 5
Sony Playstation
Sony Playstation Portable
Sony Playstation Vita
Sega Dreamcast
```

## I don't like the labels - How do I remove them?
You can delete the labels in the theme installation folder under ***\Icons\Labels***

To open the theme installation folder go to:
*Add-ons (F9) > Installed > Themes Fullscreen > Reskin PS5 > Installation Folder*
-->

## I don't see an icon or label that I want?
You have two options:

1. You can create an icon and place it in ***\Icons\Filters*** for Icons or ***\Icons\Labels*** or Platform labels in the theme folder
- However you will need to backup your icons as every time the theme is updated it will overwrite the icons in that folder

2. You can raise a request for a new icon/platform/logo **[here](https://github.com/TheKersalMassive/ReskinPS5/issues)**
- Create a **New Issue** and/or attach your icon if you want it added to the theme. Each icon submission will be reviewed and needs to match the general scheme and aesthtic of the theme

## How do I get a custom colour border?

Note: Custom border colours only work if you have one single tag assigned to a game

1. In Desktop Mode, right click on your game(s) and click on ***Set Category***

![image](https://user-images.githubusercontent.com/90322803/140609057-c76f0643-6c7b-40be-ba84-5bb4d434e4c5.png)

2. Create a new category **#Reskin** or Assign it if already created:

3. Edit your game(s) and add a *'Tag'* of the colour you want for your game(s).
- For example, I want a border with the colour **[Crimson](https://www.color-hex.com/color/dc143c)**  ... so I add a **#DC143C** tag:

![image](https://user-images.githubusercontent.com/90322803/194699635-4d295c4c-bdee-425e-b690-3fb9ad3d4818.png)

You can choose any hex color from the site **[Color Hex](https://www.color-hex.com)**

## How do I get the box above the game title when a game is selected?
This is based on the **'Source'** field, if you want to show 'Steam', 'Ubisoft' or 'Yuzu' as in the above screenshot, you will need to set these sources in the source field of your game(s).

## How do I get show a platform icon on my game covers?

![image](https://user-images.githubusercontent.com/90322803/226671632-87a837a6-96bc-45a9-a03e-159edef8b70c.png)

You will need to add an platform icon in the Library Manager in Desktop mode:

![image](https://user-images.githubusercontent.com/90322803/226670969-70eb8bc7-251c-48d8-9810-9f3826fc6e92.png)

There are some example labels in the Reskin PS5 theme folder under ***\Icons\Labels*** folder which you can use that are in the example screenshots below:

![image](https://user-images.githubusercontent.com/90322803/226670313-ba90f42a-7b55-4f6b-ad83-2bb17ffe26f2.png)

## Can you add support for any extensions or add-ons?
No as I don't use any extensions (apart from Extra Metadata Loader), plugins or add-ons. However, you can always mod the theme if you prefer.


## I want to show game logos in the Game Details view
You can either add game logos as an icon or you can use Extra Metadata Loader addon **[here](https://playnite.link/forum/thread-814.html)**


## I want to request a feature or report a bug
Please raise **[here](https://github.com/TheKersalMassive/ReskinPS5/issues)**
