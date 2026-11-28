using System;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Playnite.SDK;
using Playnite.SDK.Controls;
using Playnite.SDK.Models;

namespace ReskinVideoPreviews
{
    /// <summary>
    /// Plays a game's preview video on top of its cover, cropped (UniformToFill) to the cover frame.
    /// Placed by themes as: &lt;ContentControl x:Name="ReskinVideoPreviews_CoverVideo" /&gt;
    /// inside the game list item template.
    /// </summary>
    public class CoverVideoControl : PluginUserControl
    {
        private static readonly ILogger logger = LogManager.GetLogger();
        private static readonly Random random = new Random();
        private static readonly System.Collections.Generic.Dictionary<Type, PropertyInfo> gamePropertyCache =
            new System.Collections.Generic.Dictionary<Type, PropertyInfo>();

        private readonly Grid host;
        private readonly DispatcherTimer startTimer;
        private readonly DispatcherTimer overlayTimer;
        private MediaElement media;
        private bool mediaShown;     // the current video has opened and is visible
        private bool overlayHidden;  // the theme's overlay (title, logos) is faded out
        private bool wasActive;
        private Game game;
        private ListBoxItem item;
        private ItemsControl list;
        private bool hooked;
        private bool waitingForFetch;
        private string currentPath;
        private int generation; // bumps whenever the game changes, to drop stale fetch results

        public CoverVideoControl()
        {
            Focusable = false;
            IsHitTestVisible = false;
            IsTabStop = false;
            HorizontalAlignment = HorizontalAlignment.Stretch;
            VerticalAlignment = VerticalAlignment.Stretch;

            host = new Grid { ClipToBounds = true, IsHitTestVisible = false };
            Content = host;

            startTimer = new DispatcherTimer(DispatcherPriority.Normal);
            startTimer.Tick += StartTimer_Tick;
            overlayTimer = new DispatcherTimer(DispatcherPriority.Normal);
            overlayTimer.Tick += (s, e) => { overlayTimer.Stop(); HideOverlay(); };

            Loaded += OnLoaded;
            Unloaded += OnUnloaded;
            DataContextChanged += (s, e) => UpdateGame();
            IsVisibleChanged += (s, e) => Evaluate();
        }

        // ------------------------------------------------------------ game context

        public override void GameContextChanged(Game oldContext, Game newContext)
        {
            UpdateGame();
        }

        /// <summary>
        /// The game of the list item this control sits in. List item data contexts are
        /// GamesCollectionViewEntry objects (Playnite internal), which expose a Game property.
        /// </summary>
        private Game ResolveGame()
        {
            var dc = DataContext;
            var direct = dc as Game;
            if (direct != null) return direct;
            if (dc != null)
            {
                PropertyInfo prop;
                var type = dc.GetType();
                lock (gamePropertyCache)
                {
                    if (!gamePropertyCache.TryGetValue(type, out prop))
                    {
                        prop = type.GetProperty("Game", BindingFlags.Public | BindingFlags.Instance);
                        gamePropertyCache[type] = prop;
                    }
                }
                if (prop != null)
                {
                    var g = prop.GetValue(dc, null) as Game;
                    if (g != null) return g;
                }
            }
            return GameContext;
        }

        private void UpdateGame()
        {
            var newGame = ResolveGame();
            if (game != null && newGame != null && game.Id == newGame.Id) return;
            ReleaseVisibleRequest();
            game = newGame;
            generation++;
            StopVideo(false);
            ShowOverlay(false);
            RequestBuildIfMissing();
            Evaluate();
        }

        /// <summary>This tile is on screen: get its preview built soon, even if it isn't focused.</summary>
        private void RequestBuildIfMissing()
        {
            if (game == null || !IsLoaded) return;
            var s = PreviewHub.Settings;
            var service = PreviewHub.Plugin == null ? null : PreviewHub.Plugin.Service;
            if (s == null || service == null || s.PlaybackMode == PreviewPlaybackMode.Off) return;
            if (service.FindOwnVideo(game.Id) != null) return;
            if (s.AllowOnlineFetch ? service.IsKnownMissing(game.Id)
                                   : (s.PreviewStyle != PreviewStyle.HighlightReel || service.FindEmlVideo(game.Id) == null)) return;
            service.RequestVisible(game);
        }

        // ------------------------------------------------------------ lifecycle

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            Hook();
            UpdateGame();
            RequestBuildIfMissing();
            Evaluate();
        }

        private void ReleaseVisibleRequest()
        {
            var service = PreviewHub.Plugin == null ? null : PreviewHub.Plugin.Service;
            if (service != null && game != null) service.ReleaseVisible(game.Id);
        }

        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            ReleaseVisibleRequest();
            ShowOverlay(false);
            Unhook();
            StopVideo(false);
        }

        private void Hook()
        {
            if (hooked) return;
            hooked = true;
            PreviewHub.StateChanged += Hub_StateChanged;
            PreviewHub.VideoAvailable += Hub_VideoAvailable;

            item = FindAncestor<ListBoxItem>(this);
            list = item != null ? ItemsControl.ItemsControlFromItemContainer(item) : null;
            wasActive = IsActiveTile;
            if (item != null)
            {
                item.IsKeyboardFocusWithinChanged += Focus_Changed;
                item.MouseEnter += Mouse_Changed;
                item.MouseLeave += Mouse_Changed;
            }
            if (list != null)
            {
                list.IsKeyboardFocusWithinChanged += Focus_Changed;
                list.MouseEnter += Mouse_Changed;
                list.MouseLeave += Mouse_Changed;
            }
        }

        private void Unhook()
        {
            if (!hooked) return;
            hooked = false;
            PreviewHub.StateChanged -= Hub_StateChanged;
            PreviewHub.VideoAvailable -= Hub_VideoAvailable;
            if (item != null)
            {
                item.IsKeyboardFocusWithinChanged -= Focus_Changed;
                item.MouseEnter -= Mouse_Changed;
                item.MouseLeave -= Mouse_Changed;
            }
            if (list != null)
            {
                list.IsKeyboardFocusWithinChanged -= Focus_Changed;
                list.MouseEnter -= Mouse_Changed;
                list.MouseLeave -= Mouse_Changed;
            }
            item = null;
            list = null;
        }

        private void Hub_StateChanged(object sender, EventArgs e)
        {
            var s = PreviewHub.Settings;
            if (s == null || !s.HideOverlayWhilePlaying) ShowOverlay(true);
            else if (mediaShown && !overlayHidden) ScheduleOverlayHide(); // delay may have changed
            Evaluate();
        }

        private void Focus_Changed(object sender, DependencyPropertyChangedEventArgs e) { ActiveMaybeChanged(); Evaluate(); }
        private void Mouse_Changed(object sender, System.Windows.Input.MouseEventArgs e) { ActiveMaybeChanged(); Evaluate(); }

        /// <summary>
        /// A tile that becomes focused shows its title and logos again (the theme only shows them on
        /// the focused tile), then hides them after the delay if its preview is already playing.
        /// </summary>
        private void ActiveMaybeChanged()
        {
            bool active = IsActiveTile;
            if (active == wasActive) return;
            wasActive = active;
            if (active) ShowOverlay(true);
            if (mediaShown && !overlayHidden) ScheduleOverlayHide();
        }

        private void Hub_VideoAvailable(object sender, Guid gameId)
        {
            if (game == null || game.Id != gameId) return;
            // A background build finished for this game: start if we'd like to be playing, or
            // switch over from Extra Metadata Loader's video to the new highlight reel right away.
            if (media == null)
            {
                if (!waitingForFetch) Evaluate();
                return;
            }
            var service = PreviewHub.Plugin == null ? null : PreviewHub.Plugin.Service;
            if (service == null || service.IsOwnCacheFile(currentPath) || !ShouldPlay()) return;
            var own = service.FindOwnVideo(gameId);
            if (own == null) return;
            StopVideo(true);
            TryPlayFile(own);
        }

        // ------------------------------------------------------------ state

        private bool IsActiveTile
        {
            get { return item != null && (item.IsKeyboardFocusWithin || item.IsMouseOver); }
        }

        private bool ShouldPlay()
        {
            var s = PreviewHub.Settings;
            if (s == null || game == null || !IsLoaded || !IsVisible) return false;
            if (s.PlaybackMode == PreviewPlaybackMode.Off) return false;
            if (PreviewHub.Suspended) return false;
            if (s.PauseWhenInactive && !PreviewHub.AppActive) return false;

            if (s.PlaybackMode == PreviewPlaybackMode.FocusedOnly) return IsActiveTile;

            // All visible: play while the user is browsing the game list (stops when a
            // menu or the game details view takes focus).
            if (list == null) return true;
            return IsActiveTile || list.IsKeyboardFocusWithin || list.IsMouseOver;
        }

        private void Evaluate()
        {
            if (ShouldPlay())
            {
                if (media != null)
                {
                    ApplyAudio();
                }
                else if (!startTimer.IsEnabled && !waitingForFetch)
                {
                    var s = PreviewHub.Settings;
                    int delay = Math.Max(0, s.StartDelayMs);
                    if (s.PlaybackMode == PreviewPlaybackMode.AllVisible && !IsActiveTile)
                    {
                        lock (random) delay += random.Next(0, 400); // stagger decoder start-up
                    }
                    if (delay == 0)
                    {
                        StartTimer_Tick(startTimer, EventArgs.Empty); // instant preview: no timer round-trip
                        return;
                    }
                    startTimer.Interval = TimeSpan.FromMilliseconds(delay);
                    startTimer.Start();
                }
            }
            else
            {
                startTimer.Stop();
                StopVideo(true);
                ShowOverlay(true);
            }
        }

        private void StartTimer_Tick(object sender, EventArgs e)
        {
            startTimer.Stop();
            if (!ShouldPlay() || media != null) return;

            var service = PreviewHub.Plugin == null ? null : PreviewHub.Plugin.Service;
            if (service == null) return;

            // Our own highlight reel is the best preview; play it straight away if we have it.
            var own = service.FindOwnVideo(game.Id);
            if (own != null)
            {
                TryPlayFile(own);
                return;
            }

            // Otherwise show Extra Metadata Loader's video (if any) right now, and build the reel
            // in the background; the tile switches over once it's ready.
            var fallback = service.FindEmlVideo(game.Id);
            if (fallback != null) TryPlayFile(fallback);

            var s = PreviewHub.Settings;
            bool canBuild = s.AllowOnlineFetch
                ? !service.IsKnownMissing(game.Id)
                : fallback != null && s.PreviewStyle == PreviewStyle.HighlightReel; // offline: reel from EML's trailer
            if (!canBuild) return;

            waitingForFetch = true;
            int requestGeneration = generation;
            var requestedGame = game;
            service.RequestAsync(requestedGame).ContinueWith(t =>
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    waitingForFetch = false;
                    if (requestGeneration != generation) return;
                    var result = t.Status == System.Threading.Tasks.TaskStatus.RanToCompletion ? t.Result : null;
                    if (result == null || !ShouldPlay()) return;
                    if (media != null && string.Equals(result, currentPath, StringComparison.OrdinalIgnoreCase)) return;
                    if (media != null) StopVideo(true);
                    TryPlayFile(result);
                }));
            });
        }

        // ------------------------------------------------------------ playback

        private void TryPlayFile(string path)
        {
            // When the cap is reached this tile simply keeps showing its cover; it gets another
            // chance whenever a slot frees up (PreviewHub raises StateChanged).
            if (!PreviewHub.TryAcquireSlot(this, IsActiveTile))
            {
                ShowOverlay(true);
                return;
            }
            PlayFile(path);
        }

        private void PlayFile(string path)
        {
            if (media != null) StopVideo(false);
            currentPath = path;
            media = new MediaElement
            {
                LoadedBehavior = MediaState.Manual,
                UnloadedBehavior = MediaState.Close,
                Stretch = Stretch.UniformToFill,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false,
                Focusable = false,
                Opacity = 0,
                ScrubbingEnabled = false
            };
            RenderOptions.SetBitmapScalingMode(media, BitmapScalingMode.LowQuality);
            media.MediaOpened += Media_MediaOpened;
            media.MediaEnded += Media_MediaEnded;
            media.MediaFailed += Media_MediaFailed;
            ApplyAudio();
            host.Children.Add(media);
            try
            {
                media.Source = new Uri(path, UriKind.Absolute);
                media.Play();
            }
            catch (Exception e)
            {
                logger.Error(e, "Failed to start preview video " + path);
                StopVideo(false);
                PreviewHub.ReleaseSlot(this);
                ShowOverlay(true);
            }
        }

        private void ApplyAudio()
        {
            if (media == null) return;
            var s = PreviewHub.Settings;
            bool sound = s != null && s.PlaySoundForFocused && IsActiveTile;
            media.IsMuted = !sound;
            media.Volume = s == null ? 0 : Math.Max(0, Math.Min(1, s.Volume));
        }

        private void Media_MediaOpened(object sender, RoutedEventArgs e)
        {
            var m = sender as MediaElement;
            if (m == null || m != media) return;
            m.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200)));
            mediaShown = true;
            if (!overlayHidden) ScheduleOverlayHide();
        }

        private void Media_MediaEnded(object sender, RoutedEventArgs e)
        {
            var m = sender as MediaElement;
            if (m == null || m != media) return;
            m.Position = TimeSpan.Zero;
            m.Play();
        }

        private void Media_MediaFailed(object sender, ExceptionRoutedEventArgs e)
        {
            var m = sender as MediaElement;
            if (m == null || m != media) return;
            var service = PreviewHub.Plugin == null ? null : PreviewHub.Plugin.Service;
            if (service != null && game != null) service.ReportPlaybackFailure(game.Id, currentPath);
            StopVideo(false);
            ShowOverlay(true);
        }

        private void StopVideo(bool fade)
        {
            if (media == null) return;
            PreviewHub.ReleaseSlot(this);
            var m = media;
            media = null;
            mediaShown = false;
            overlayTimer.Stop();
            currentPath = null;
            m.MediaOpened -= Media_MediaOpened;
            m.MediaEnded -= Media_MediaEnded;
            m.MediaFailed -= Media_MediaFailed;

            if (fade && m.Opacity > 0.01)
            {
                var anim = new DoubleAnimation(m.Opacity, 0, TimeSpan.FromMilliseconds(250));
                anim.Completed += (s, e) => CloseMedia(m);
                m.BeginAnimation(OpacityProperty, anim);
            }
            else
            {
                CloseMedia(m);
            }
        }

        private void CloseMedia(MediaElement m)
        {
            try
            {
                m.Stop();
                m.Close();
                m.Source = null;
            }
            catch { }
            host.Children.Remove(m);
        }

        // ------------------------------------------------------------ theme overlay

        /// <summary>
        /// The theme's title / platform logo / store badge layer on this tile, placed by themes as
        /// &lt;Grid x:Name="ReskinVideoPreviews_Overlay"&gt; in the list item container template.
        /// </summary>
        private UIElement Overlay
        {
            get
            {
                if (item == null || item.Template == null) return null;
                try { return item.Template.FindName("ReskinVideoPreviews_Overlay", item) as UIElement; }
                catch { return null; }
            }
        }

        private void ScheduleOverlayHide()
        {
            var s = PreviewHub.Settings;
            if (s == null || !s.HideOverlayWhilePlaying || media == null) return;
            overlayTimer.Stop();
            int delay = Math.Max(0, s.OverlayHideDelayMs);
            if (delay == 0)
            {
                HideOverlay();
                return;
            }
            overlayTimer.Interval = TimeSpan.FromMilliseconds(delay);
            overlayTimer.Start();
        }

        private void HideOverlay()
        {
            if (overlayHidden || media == null) return;
            var overlay = Overlay;
            if (overlay == null) return;
            overlayHidden = true;
            overlay.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(400))
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseInOut }
            });
        }

        private void ShowOverlay(bool fade)
        {
            overlayTimer.Stop();
            if (!overlayHidden) return;
            overlayHidden = false;
            var overlay = Overlay;
            if (overlay == null) return;
            if (fade) overlay.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(200)));
            else overlay.BeginAnimation(OpacityProperty, null);
        }

        private static T FindAncestor<T>(DependencyObject start) where T : DependencyObject
        {
            var current = start;
            while (current != null)
            {
                current = current is Visual || current is System.Windows.Media.Media3D.Visual3D
                    ? VisualTreeHelper.GetParent(current)
                    : LogicalTreeHelper.GetParent(current);
                var match = current as T;
                if (match != null) return match;
            }
            return null;
        }
    }
}
