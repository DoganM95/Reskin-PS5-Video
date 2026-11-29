using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Playnite.SDK;
using Playnite.SDK.Events;
using Playnite.SDK.Models;
using Playnite.SDK.Plugins;

namespace ReskinVideoPreviews
{
    public class VideoPreviewsPlugin : GenericPlugin
    {
        private static readonly ILogger logger = LogManager.GetLogger();
        public const string SourceName = "ReskinVideoPreviews";
        public const string CoverElementName = "CoverVideo";
        private const string MenuSection = "@Video Previews";
        private static bool classHandlerRegistered;

        private bool lastDownloadForOffline;

        public override Guid Id { get { return Guid.Parse("7c1e4a52-9d3b-4f6e-a8b1-5e2c0d9f7a31"); } }

        public VideoPreviewSettingsViewModel SettingsViewModel { get; private set; }

        public VideoService Service { get; private set; }

        public VideoPreviewsPlugin(IPlayniteAPI api) : base(api)
        {
            SettingsViewModel = new VideoPreviewSettingsViewModel(this);
            Properties = new GenericPluginProperties { HasSettings = true };
            PreviewHub.Plugin = this;
            Service = new VideoService(api, GetPluginUserDataPath(), () => SettingsViewModel.Settings);
            lastDownloadForOffline = SettingsViewModel.Settings.DownloadForOffline;

            AddCustomElementSupport(new AddCustomElementSupportArgs
            {
                SourceName = SourceName,
                ElementList = new List<string> { CoverElementName }
            });

            // Lets themes bind to settings, e.g. {PluginSettings Plugin=ReskinVideoPreviews, Path=PlaybackMode}
            AddSettingsSupport(new AddSettingsSupportArgs
            {
                SourceName = SourceName,
                SettingsRoot = "SettingsViewModel.Settings"
            });

            RegisterContentControlHook();
        }

        /// <summary>
        /// Fallback injection: any ContentControl named "ReskinVideoPreviews_CoverVideo" that Playnite
        /// didn't fill (e.g. inside list item templates) gets a cover video control.
        /// </summary>
        private static void RegisterContentControlHook()
        {
            if (classHandlerRegistered) return;
            classHandlerRegistered = true;
            Action register = () => EventManager.RegisterClassHandler(
                typeof(ContentControl), FrameworkElement.LoadedEvent, new RoutedEventHandler(ContentControl_Loaded));
            var app = Application.Current;
            if (app != null && !app.Dispatcher.CheckAccess()) app.Dispatcher.Invoke(register);
            else register();
        }

        private static void ContentControl_Loaded(object sender, RoutedEventArgs e)
        {
            var cc = sender as ContentControl;
            if (cc == null || cc.Content != null) return;
            if (cc.Name != SourceName + "_" + CoverElementName) return;
            cc.Focusable = false;
            cc.IsTabStop = false;
            cc.Content = new CoverVideoControl();
        }

        public override Control GetGameViewControl(GetGameViewControlArgs args)
        {
            if (args.Name == CoverElementName) return new CoverVideoControl();
            return null;
        }

        // ------------------------------------------------------------ settings

        public override ISettings GetSettings(bool firstRunSettings)
        {
            return SettingsViewModel;
        }

        public override UserControl GetSettingsView(bool firstRunView)
        {
            return new UserControl { Content = new SettingsScreen(this, false, null) };
        }

        public void OnSettingsSaved()
        {
            Service.InvalidateIndex();
            var s = SettingsViewModel.Settings;
            if (s.DownloadForOffline && !lastDownloadForOffline) QueueLibraryDownload(false, true);
            if (!s.DownloadForOffline && lastDownloadForOffline) Service.CancelBackground();
            lastDownloadForOffline = s.DownloadForOffline;
        }

        // ------------------------------------------------------------ events

        public override void OnApplicationStarted(OnApplicationStartedEventArgs args)
        {
            var app = Application.Current;
            if (app != null)
            {
                app.Dispatcher.Invoke(new Action(() =>
                {
                    app.Activated += (s, e) => PreviewHub.AppActive = true;
                    app.Deactivated += (s, e) => PreviewHub.AppActive = false;
                }));
            }

            try { Service.RematchRetroGames(PlayniteApi.Database.Games.ToList()); }
            catch (Exception e) { logger.Error(e, "Couldn't check previews of emulated games"); }

            var current = SettingsViewModel.Settings;
            if (current.AllowOnlineFetch && current.PlaybackMode != PreviewPlaybackMode.Off && Service.ResolveFfmpeg() == null)
            {
                PlayniteApi.Notifications.Add(new NotificationMessage(
                    SourceName + "_NoFfmpeg",
                    "Video Previews needs ffmpeg to build previews. Install ffmpeg (e.g. 'winget install Gyan.FFmpeg') " +
                    "or set its path in the Video Previews or Extra Metadata Loader settings. Click to open the settings.",
                    NotificationType.Error,
                    () => OpenSettingsScreen()));
            }

            // Once the UI has been up and stable for a while, startup clearly didn't crash.
            Task.Delay(TimeSpan.FromSeconds(20)).ContinueWith(t =>
            {
                var a = Application.Current;
                if (a == null) return;
                a.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
                {
                    var window = a.MainWindow;
                    if (window != null && window.IsLoaded && window.IsVisible) ClearSafeStartupFlag("UI is up and stable");
                }));
            });

            if (SettingsViewModel.Settings.DownloadForOffline)
            {
                // Start almost immediately; on-screen tiles have already queued themselves ahead of this.
                Task.Delay(TimeSpan.FromSeconds(3)).ContinueWith(t => QueueLibraryDownload(false, false));
            }
        }

        public override void OnApplicationStopped(OnApplicationStoppedEventArgs args)
        {
            // Only reached on a graceful exit (Alt+F4, menu, etc.), never on a crash.
            ClearSafeStartupFlag("clean exit");
            Service.Shutdown();
            // The temp folder only ever holds session-only videos (when "keep videos" is off).
            Service.PurgeTempDir();
        }

        public override void OnLibraryUpdated(OnLibraryUpdatedEventArgs args)
        {
            Service.InvalidateIndex(); // Extra Metadata Loader may have downloaded new videos

            if (SettingsViewModel.Settings.DownloadForOffline) QueueLibraryDownload(false, false);
        }

        public override void OnGameStarted(OnGameStartedEventArgs args)
        {
            OnUi(PreviewHub.Suspend);
        }

        public override void OnGameStopped(OnGameStoppedEventArgs args)
        {
            OnUi(PreviewHub.Resume);
        }

        private static void OnUi(Action action)
        {
            var app = Application.Current;
            if (app == null) return;
            app.Dispatcher.BeginInvoke(action);
        }

        // ------------------------------------------------------------ downloads

        public int QueueLibraryDownload(bool ignoreMissing, bool notify)
        {
            if (!SettingsViewModel.Settings.AllowOnlineFetch)
            {
                if (notify) Notify("Online fetching is disabled in the Video Previews settings.");
                return 0;
            }
            var games = GetLibraryInBuildOrder();
            int queued = Service.QueueBackground(games, ignoreMissing, notify);
            logger.Info("Queued " + queued + " games for preview video download.");
            if (notify)
            {
                Notify(queued == 0
                    ? "Video previews: every game already has a local video (or none could be found)."
                    : string.Format("Video previews: downloading videos for {0} games in the background.", queued));
            }
            return queued;
        }

        /// <summary>
        /// Library in the order the user is most likely to see it: games in the current fullscreen
        /// filter first, then recently played, then installed, then everything else by name.
        /// </summary>
        private List<Game> GetLibraryInBuildOrder()
        {
            var include = SettingsViewModel.Settings.IncludeHiddenGames;
            var all = PlayniteApi.Database.Games.Where(g => include || !g.Hidden).ToList();

            List<Game> filtered = null;
            try
            {
                var app = Application.Current;
                Func<List<Game>> get = () => PlayniteApi.MainView.FilteredGames;
                filtered = app != null && !app.Dispatcher.CheckAccess() ? app.Dispatcher.Invoke(get) : get();
            }
            catch (Exception e)
            {
                logger.Warn(e, "Couldn't read the current game list");
            }

            Func<IEnumerable<Game>, IEnumerable<Game>> likelyFirst = list => list
                .OrderByDescending(g => g.LastActivity ?? DateTime.MinValue)
                .ThenByDescending(g => g.IsInstalled)
                .ThenBy(g => g.SortingName ?? g.Name);

            var ordered = new List<Game>();
            var seen = new HashSet<Guid>();
            if (filtered != null)
            {
                foreach (var g in likelyFirst(filtered.Where(g => include || !g.Hidden)))
                {
                    if (seen.Add(g.Id)) ordered.Add(g);
                }
            }
            foreach (var g in likelyFirst(all))
            {
                if (seen.Add(g.Id)) ordered.Add(g);
            }
            return ordered;
        }

        /// <summary>
        /// Removes Playnite's "safestart.flag". Playnite itself only does that after the startup
        /// library update finishes (often minutes), so a normal close before then triggers a bogus
        /// "closed unexpectedly, start in safe mode?" prompt on the next start.
        /// </summary>
        private void ClearSafeStartupFlag(string reason)
        {
            if (!SettingsViewModel.Settings.PreventFalseSafeModePrompt) return;
            try
            {
                var flag = System.IO.Path.Combine(PlayniteApi.Paths.ConfigurationPath, "safestart.flag");
                if (System.IO.File.Exists(flag))
                {
                    System.IO.File.Delete(flag);
                    logger.Info("Cleared Playnite's safe-startup flag (" + reason + ").");
                }
            }
            catch (Exception e)
            {
                logger.Warn(e, "Couldn't clear Playnite's safe-startup flag");
            }
        }

        private void Notify(string text)
        {
            PlayniteApi.Notifications.Add(new NotificationMessage(SourceName + "_" + Guid.NewGuid(), text, NotificationType.Info));
        }

        // ------------------------------------------------------------ menus

        public override IEnumerable<MainMenuItem> GetMainMenuItems(GetMainMenuItemsArgs args)
        {
            // One entry: everything lives on the settings screen, which stays open while you change things.
            yield return new MainMenuItem
            {
                Description = "Settings",
                MenuSection = MenuSection,
                Action = a => OpenSettingsScreen()
            };
        }

        /// <summary>
        /// Fullscreen: a controller-friendly settings screen in its own window. Desktop: Playnite's
        /// add-on settings dialog, which hosts the same panel.
        /// </summary>
        public void OpenSettingsScreen()
        {
            if (PlayniteApi.ApplicationInfo.Mode == ApplicationMode.Desktop)
            {
                PlayniteApi.MainView.OpenPluginSettings(Id);
                return;
            }

            var window = PlayniteApi.Dialogs.CreateWindow(new WindowCreationOptions
            {
                ShowCloseButton = false,
                ShowMaximizeButton = false,
                ShowMinimizeButton = false
            });
            window.Title = "Video Previews";
            if (window.Owner == null)
            {
                var current = PlayniteApi.Dialogs.GetCurrentAppWindow();
                if (current != null && current != window) window.Owner = current;
            }

            // Opaque window over the whole Playnite screen. (A transparent/layered window would show the
            // library live, but it presents frames late, so the last controller input isn't drawn.)
            // The library is shown instead as a blurred, dimmed snapshot behind the panel.
            var backdrop = SnapshotOf(window.Owner);
            window.Background = Brushes.Black;
            window.ResizeMode = ResizeMode.NoResize;
            window.ShowInTaskbar = false;
            var owner = window.Owner;
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            if (owner != null)
            {
                window.Left = owner.Left;
                window.Top = owner.Top;
                window.Width = owner.ActualWidth > 0 ? owner.ActualWidth : SystemParameters.PrimaryScreenWidth;
                window.Height = owner.ActualHeight > 0 ? owner.ActualHeight : SystemParameters.PrimaryScreenHeight;
                if (owner.WindowState == WindowState.Maximized) window.WindowState = WindowState.Maximized;
            }
            else
            {
                window.WindowState = WindowState.Maximized;
            }
            window.Content = new SettingsScreen(this, true, () => window.Close(), backdrop);

            // The library is hidden behind the screen (only a blurred snapshot shows), so pause the tile
            // videos meanwhile: they share WPF's render thread and would make the screen feel laggy.
            PreviewHub.Suspend();
            try
            {
                window.ShowDialog();
            }
            finally
            {
                PreviewHub.Resume();
            }
        }

        /// <summary>
        /// Tiny (~1/12 size) picture of a window. Shown stretched to full screen it looks like a soft blur,
        /// without any per-frame blur effect.
        /// </summary>
        private static ImageSource SnapshotOf(Window source)
        {
            try
            {
                if (source == null || source.ActualWidth < 1 || source.ActualHeight < 1) return null;
                int w = Math.Max(1, (int)(source.ActualWidth / 12));
                int h = Math.Max(1, (int)(source.ActualHeight / 12));
                var visual = new DrawingVisual();
                using (var dc = visual.RenderOpen())
                {
                    var brush = new VisualBrush(source) { Stretch = Stretch.Fill };
                    RenderOptions.SetBitmapScalingMode(brush, BitmapScalingMode.HighQuality); // average, don't skip pixels
                    dc.DrawRectangle(brush, null, new Rect(0, 0, w, h));
                }
                var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(visual);
                bitmap.Freeze();
                return bitmap;
            }
            catch (Exception e)
            {
                logger.Warn(e, "Couldn't capture the settings backdrop");
                return null;
            }
        }

        public override IEnumerable<GameMenuItem> GetGameMenuItems(GetGameMenuItemsArgs args)
        {
            var games = args.Games.ToList();
            yield return new GameMenuItem
            {
                Description = "Download preview video",
                MenuSection = "Video Previews",
                Action = a => DownloadForGames(games)
            };
            yield return new GameMenuItem
            {
                Description = "Delete preview video",
                MenuSection = "Video Previews",
                Action = a =>
                {
                    foreach (var g in games) Service.DeleteCachedVideo(g.Id);
                    PreviewHub.RaiseSettingsChanged();
                }
            };
        }

        private void DownloadForGames(List<Game> games)
        {
            if (games.Count == 1)
            {
                var game = games[0];
                Service.DeleteCachedVideo(game.Id); // force a fresh fetch from our cache
                Service.RequestAsync(game, true, true).ContinueWith(t =>
                {
                    var ok = t.Status == TaskStatus.RanToCompletion && t.Result != null;
                    Notify(ok ? "Video previews: got a video for " + game.Name + "."
                              : "Video previews: no video found for " + game.Name + ".");
                });
            }
            else
            {
                int queued = Service.QueueBackground(games, true);
                Notify(string.Format("Video previews: downloading videos for {0} games in the background.", queued));
            }
        }
    }
}
