using System;

namespace ReskinVideoPreviews
{
    /// <summary>
    /// Global playback state shared by every cover video control.
    /// All members are expected to be used from the UI thread.
    /// </summary>
    public static class PreviewHub
    {
        private static int suspendCount;
        private static bool appActive = true;

        /// <summary>Raised whenever anything that affects playback changes.</summary>
        public static event EventHandler StateChanged;

        /// <summary>Raised when a video for a game became available (argument: game id).</summary>
        public static event EventHandler<Guid> VideoAvailable;

        public static VideoPreviewsPlugin Plugin { get; set; }

        public static VideoPreviewSettings Settings
        {
            get { return Plugin == null ? null : Plugin.SettingsViewModel.Settings; }
        }

        /// <summary>True while a game is running.</summary>
        public static bool Suspended { get { return suspendCount > 0; } }

        public static bool AppActive
        {
            get { return appActive; }
            set { if (appActive != value) { appActive = value; Raise(); } }
        }

        private static readonly System.Collections.Generic.HashSet<object> playing = new System.Collections.Generic.HashSet<object>();

        /// <summary>Number of preview videos currently open.</summary>
        public static int PlayingCount { get { return playing.Count; } }

        /// <summary>
        /// Reserve a playback slot. In "all visible" mode the number of simultaneous videos is capped;
        /// the focused tile may always play.
        /// </summary>
        public static bool TryAcquireSlot(object owner, bool isFocused)
        {
            if (playing.Contains(owner)) return true;
            var s = Settings;
            if (!isFocused && s != null && s.PlaybackMode == PreviewPlaybackMode.AllVisible
                && s.MaxSimultaneousVideos > 0 && playing.Count >= s.MaxSimultaneousVideos)
            {
                return false;
            }
            playing.Add(owner);
            return true;
        }

        public static void ReleaseSlot(object owner)
        {
            if (playing.Remove(owner))
            {
                var s = Settings;
                // Let tiles that were waiting for a free slot try again. Deferred and coalesced so a
                // burst of stops (e.g. window deactivated) results in a single re-evaluation pass.
                if (s != null && s.PlaybackMode == PreviewPlaybackMode.AllVisible && s.MaxSimultaneousVideos > 0
                    && !slotRaisePending && System.Windows.Application.Current != null)
                {
                    slotRaisePending = true;
                    System.Windows.Application.Current.Dispatcher.BeginInvoke(
                        System.Windows.Threading.DispatcherPriority.Background,
                        new Action(() => { slotRaisePending = false; Raise(); }));
                }
            }
        }

        private static bool slotRaisePending;

        public static void Suspend() { suspendCount++; Raise(); }

        public static void Resume() { if (suspendCount > 0) suspendCount--; Raise(); }

        public static void RaiseSettingsChanged() { Raise(); }

        public static void RaiseVideoAvailable(Guid gameId)
        {
            var handler = VideoAvailable;
            if (handler != null) handler(null, gameId);
        }

        private static void Raise()
        {
            var handler = StateChanged;
            if (handler != null) handler(null, EventArgs.Empty);
        }
    }
}
