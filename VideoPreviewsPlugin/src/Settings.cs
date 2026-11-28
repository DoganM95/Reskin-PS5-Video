using System;
using System.Collections.Generic;
using Playnite.SDK;
using Playnite.SDK.Data;

namespace ReskinVideoPreviews
{
    public enum PreviewPlaybackMode
    {
        /// <summary>Only the focused / hovered tile plays its video.</summary>
        FocusedOnly = 0,
        /// <summary>Every visible tile plays its video at the same time.</summary>
        AllVisible = 1,
        /// <summary>No video previews.</summary>
        Off = 2
    }

    public enum PreviewStyle
    {
        /// <summary>Fast montage: short shots from across the whole trailer, cut on scene changes.</summary>
        HighlightReel = 0,
        /// <summary>One continuous piece of the trailer.</summary>
        TrailerClip = 1
    }

    public class VideoPreviewSettings : ObservableObject
    {
        // ---- Preview content ----
        private PreviewStyle previewStyle = PreviewStyle.HighlightReel;
        public PreviewStyle PreviewStyle { get { return previewStyle; } set { SetValue(ref previewStyle, value); } }

        private int sceneCount = 8;
        /// <summary>Number of shots in a highlight reel.</summary>
        public int SceneCount { get { return sceneCount; } set { SetValue(ref sceneCount, value); } }

        private double sceneSeconds = 3.0;
        /// <summary>Length of each shot in a highlight reel.</summary>
        public double SceneSeconds { get { return sceneSeconds; } set { SetValue(ref sceneSeconds, value); } }

        // ---- Playback ----
        private PreviewPlaybackMode playbackMode = PreviewPlaybackMode.FocusedOnly;
        public PreviewPlaybackMode PlaybackMode { get { return playbackMode; } set { SetValue(ref playbackMode, value); } }

        private int maxSimultaneousVideos = 16;
        /// <summary>
        /// Upper limit of videos playing at once in "all visible" mode (0 = no limit). Playnite is a
        /// 32-bit process; every playing video costs roughly 25-30 MB, so dozens at once can exhaust memory.
        /// The focused game is always allowed to play.
        /// </summary>
        public int MaxSimultaneousVideos { get { return maxSimultaneousVideos; } set { SetValue(ref maxSimultaneousVideos, value); } }

        private int startDelayMs = 500;
        /// <summary>How long a tile must stay focused/visible before its video starts. 0 = instantly.</summary>
        public int StartDelayMs
        {
            get { return startDelayMs; }
            set { SetValue(ref startDelayMs, value, new[] { "StartDelayMs", "StartDelaySeconds" }); }
        }

        /// <summary>Same as <see cref="StartDelayMs"/>, in seconds, for the settings page.</summary>
        [DontSerialize]
        public double StartDelaySeconds
        {
            get { return startDelayMs / 1000.0; }
            set { StartDelayMs = (int)Math.Round(Math.Max(0, value) * 1000); }
        }

        private bool hideOverlayWhilePlaying = true;
        /// <summary>
        /// Fade out the theme's title, platform logo and store badge on a tile while its preview plays,
        /// so the video is unobstructed. They come back when the preview stops or the tile is focused again.
        /// </summary>
        public bool HideOverlayWhilePlaying { get { return hideOverlayWhilePlaying; } set { SetValue(ref hideOverlayWhilePlaying, value); } }

        private int overlayHideDelayMs = 2000;
        /// <summary>How long after a preview appears the overlay starts fading. 0 = right away.</summary>
        public int OverlayHideDelayMs { get { return overlayHideDelayMs; } set { SetValue(ref overlayHideDelayMs, value); } }

        private bool playSoundForFocused = false;
        /// <summary>Unmute the focused tile. All other tiles are always muted.</summary>
        public bool PlaySoundForFocused { get { return playSoundForFocused; } set { SetValue(ref playSoundForFocused, value); } }

        private double volume = 0.5;
        public double Volume { get { return volume; } set { SetValue(ref volume, value); } }

        private bool pauseWhenInactive = true;
        /// <summary>Stop previews while the Playnite window isn't the active window.</summary>
        public bool PauseWhenInactive { get { return pauseWhenInactive; } set { SetValue(ref pauseWhenInactive, value); } }

        // ---- Sources ----
        private bool useExtraMetadataVideos = true;
        /// <summary>Use videos that Extra Metadata Loader has already downloaded.</summary>
        public bool UseExtraMetadataVideos { get { return useExtraMetadataVideos; } set { SetValue(ref useExtraMetadataVideos, value); } }

        private bool preferMicrotrailer = true;
        public bool PreferMicrotrailer { get { return preferMicrotrailer; } set { SetValue(ref preferMicrotrailer, value); } }

        private bool allowOnlineFetch = true;
        /// <summary>Fetch videos from the internet when no local video exists. Off = offline only.</summary>
        public bool AllowOnlineFetch { get { return allowOnlineFetch; } set { SetValue(ref allowOnlineFetch, value); } }

        private bool useSteam = true;
        public bool UseSteam { get { return useSteam; } set { SetValue(ref useSteam, value); } }

        private bool useYouTubeFallback = true;
        public bool UseYouTubeFallback { get { return useYouTubeFallback; } set { SetValue(ref useYouTubeFallback, value); } }

        // ---- Storage ----
        private bool keepRetrievedVideos = true;
        /// <summary>
        /// Keep fetched videos on disk permanently. When off, fetched videos go to a temp folder
        /// that is wiped when Playnite closes.
        /// </summary>
        public bool KeepRetrievedVideos { get { return keepRetrievedVideos; } set { SetValue(ref keepRetrievedVideos, value); } }

        private bool downloadForOffline = true;
        /// <summary>
        /// Build previews for the whole library in the background as soon as Playnite starts (games on
        /// screen first), so videos are ready before you scroll to them. They're kept on disk, so this
        /// also gives offline support.
        /// </summary>
        public bool DownloadForOffline { get { return downloadForOffline; } set { SetValue(ref downloadForOffline, value); } }

        private int parallelBuilds = 6;
        /// <summary>Previews built at the same time (plus one lane reserved for the focused game).</summary>
        public int ParallelBuilds { get { return parallelBuilds; } set { SetValue(ref parallelBuilds, value); } }

        private bool includeHiddenGames = false;
        public bool IncludeHiddenGames { get { return includeHiddenGames; } set { SetValue(ref includeHiddenGames, value); } }

        private string cacheFolder = string.Empty;
        /// <summary>Custom cache folder. Empty = ExtensionsData\[plugin id]\Videos.</summary>
        public string CacheFolder { get { return cacheFolder; } set { SetValue(ref cacheFolder, value); } }

        // ---- Clip ----
        private int maxVideoHeight = 480;
        public int MaxVideoHeight { get { return maxVideoHeight; } set { SetValue(ref maxVideoHeight, value); } }

        private int clipStartSeconds = 4;
        public int ClipStartSeconds { get { return clipStartSeconds; } set { SetValue(ref clipStartSeconds, value); } }

        private int clipLengthSeconds = 30;
        /// <summary>Length of the stored preview clip. 0 = whole trailer.</summary>
        public int ClipLengthSeconds { get { return clipLengthSeconds; } set { SetValue(ref clipLengthSeconds, value); } }

        // ---- Playnite ----
        private bool preventFalseSafeModePrompt = true;
        /// <summary>
        /// Playnite only clears its "safestart.flag" after the startup library update has finished,
        /// which can take minutes. Closing it before that (e.g. Alt+F4) makes the next start ask to
        /// launch in safe mode. When on, the flag is cleared on a clean exit and once the UI has been
        /// up for a while; a real crash still leaves it, so the prompt keeps working for actual crashes.
        /// </summary>
        public bool PreventFalseSafeModePrompt { get { return preventFalseSafeModePrompt; } set { SetValue(ref preventFalseSafeModePrompt, value); } }

        // ---- Tools (empty = auto-detect from Extra Metadata Loader settings) ----
        private string ffmpegPath = string.Empty;
        public string FfmpegPath { get { return ffmpegPath; } set { SetValue(ref ffmpegPath, value); } }

        private string ytDlpPath = string.Empty;
        public string YtDlpPath { get { return ytDlpPath; } set { SetValue(ref ytDlpPath, value); } }

        private string ytDlpCookiesPath = string.Empty;
        public string YtDlpCookiesPath { get { return ytDlpCookiesPath; } set { SetValue(ref ytDlpCookiesPath, value); } }
    }

    public class VideoPreviewSettingsViewModel : ObservableObject, ISettings
    {
        private readonly VideoPreviewsPlugin plugin;
        private VideoPreviewSettings editingClone;

        private VideoPreviewSettings settings;
        public VideoPreviewSettings Settings
        {
            get { return settings; }
            set { settings = value; OnPropertyChanged("Settings"); }
        }

        public List<KeyValuePair<PreviewPlaybackMode, string>> PlaybackModes { get; private set; }

        public List<KeyValuePair<PreviewStyle, string>> PreviewStyles { get; private set; }

        public VideoPreviewSettingsViewModel(VideoPreviewsPlugin plugin)
        {
            this.plugin = plugin;
            var saved = plugin.LoadPluginSettings<VideoPreviewSettings>();
            Settings = saved ?? new VideoPreviewSettings();
            PlaybackModes = new List<KeyValuePair<PreviewPlaybackMode, string>>
            {
                new KeyValuePair<PreviewPlaybackMode, string>(PreviewPlaybackMode.FocusedOnly, "Only the focused / hovered game"),
                new KeyValuePair<PreviewPlaybackMode, string>(PreviewPlaybackMode.AllVisible, "All visible games at the same time"),
                new KeyValuePair<PreviewPlaybackMode, string>(PreviewPlaybackMode.Off, "Off")
            };
            PreviewStyles = new List<KeyValuePair<PreviewStyle, string>>
            {
                new KeyValuePair<PreviewStyle, string>(PreviewStyle.HighlightReel, "Highlight reel (short gameplay shots from the whole trailer)"),
                new KeyValuePair<PreviewStyle, string>(PreviewStyle.TrailerClip, "Continuous trailer clip")
            };
        }

        public void BeginEdit()
        {
            editingClone = Serialization.GetClone(Settings);
        }

        public void CancelEdit()
        {
            Settings = editingClone;
            PreviewHub.RaiseSettingsChanged();
        }

        public void EndEdit()
        {
            Save();
        }

        public void Save()
        {
            plugin.SavePluginSettings(Settings);
            PreviewHub.RaiseSettingsChanged();
            plugin.OnSettingsSaved();
        }

        public bool VerifySettings(out List<string> errors)
        {
            errors = new List<string>();
            if (Settings.SceneCount < 2 || Settings.SceneCount > 30) errors.Add("Highlight reel shots must be between 2 and 30.");
            if (Settings.SceneSeconds < 1 || Settings.SceneSeconds > 15) errors.Add("Seconds per shot must be between 1 and 15.");
            if (Settings.ParallelBuilds < 1 || Settings.ParallelBuilds > VideoService.MaxParallelBuilds)
                errors.Add("Parallel builds must be between 1 and " + VideoService.MaxParallelBuilds + ".");
            if (Settings.MaxSimultaneousVideos < 0) errors.Add("Max simultaneous videos can't be negative (use 0 for no limit).");
            if (Settings.StartDelayMs < 0 || Settings.StartDelayMs > 30000) errors.Add("Preview delay must be between 0 and 30 seconds.");
            if (Settings.OverlayHideDelayMs < 0 || Settings.OverlayHideDelayMs > 60000) errors.Add("Overlay delay must be between 0 and 60 seconds.");
            if (Settings.ClipStartSeconds < 0) errors.Add("Clip start can't be negative.");
            if (Settings.ClipLengthSeconds < 0) errors.Add("Clip length can't be negative (use 0 for the full trailer).");
            if (Settings.MaxVideoHeight < 144) errors.Add("Max video height must be at least 144.");
            if (!string.IsNullOrWhiteSpace(Settings.FfmpegPath) && !System.IO.File.Exists(Settings.FfmpegPath))
                errors.Add("ffmpeg path doesn't exist: " + Settings.FfmpegPath);
            if (!string.IsNullOrWhiteSpace(Settings.YtDlpPath) && !System.IO.File.Exists(Settings.YtDlpPath))
                errors.Add("yt-dlp path doesn't exist: " + Settings.YtDlpPath);
            return errors.Count == 0;
        }
    }
}
