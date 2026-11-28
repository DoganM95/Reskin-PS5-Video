using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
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
            return new SettingsView(this);
        }

        public void OnSettingsSaved()
        {
            Service.InvalidateIndex();
            var s = SettingsViewModel.Settings;
            if (s.DownloadForOffline && !lastDownloadForOffline) QueueLibraryDownload(false, true);
            if (!s.DownloadForOffline && lastDownloadForOffline) Service.CancelBackground();
            lastDownloadForOffline = s.DownloadForOffline;
        }

        public void SetStartDelay(int milliseconds)
        {
            SettingsViewModel.Settings.StartDelayMs = milliseconds;
            SettingsViewModel.Save();
        }

        public void SetPlaybackMode(PreviewPlaybackMode mode)
        {
            SettingsViewModel.Settings.PlaybackMode = mode;
            SettingsViewModel.Save();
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

            var current = SettingsViewModel.Settings;
            if (current.AllowOnlineFetch && current.PlaybackMode != PreviewPlaybackMode.Off && Service.ResolveFfmpeg() == null)
            {
                PlayniteApi.Notifications.Add(new NotificationMessage(
                    SourceName + "_NoFfmpeg",
                    "Video Previews needs ffmpeg to build previews. Install ffmpeg (e.g. 'winget install Gyan.FFmpeg') " +
                    "or set its path in the Video Previews or Extra Metadata Loader settings. Click to open the settings.",
                    NotificationType.Error,
                    () => PlayniteApi.MainView.OpenPluginSettings(Id)));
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
            var mode = SettingsViewModel.Settings.PlaybackMode;
            Func<PreviewPlaybackMode, string, MainMenuItem> modeItem = (m, label) => new MainMenuItem
            {
                Description = (mode == m ? "● " : "○ ") + "Play: " + label,
                MenuSection = MenuSection,
                Action = a => SetPlaybackMode(m)
            };

            yield return modeItem(PreviewPlaybackMode.FocusedOnly, "only the focused game");
            yield return modeItem(PreviewPlaybackMode.AllVisible, "all visible games");
            yield return modeItem(PreviewPlaybackMode.Off, "off");
            yield return new MainMenuItem { Description = "-", MenuSection = MenuSection };
            var delayMs = SettingsViewModel.Settings.StartDelayMs;
            foreach (var preset in new[] { 0, 500, 1000, 2000, 5000 })
            {
                int ms = preset;
                yield return new MainMenuItem
                {
                    Description = (delayMs == ms ? "● " : "○ ") + "Preview delay: " + (ms == 0 ? "instant" : (ms / 1000.0).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " s"),
                    MenuSection = MenuSection,
                    Action = a => SetStartDelay(ms)
                };
            }
            yield return new MainMenuItem { Description = "-", MenuSection = MenuSection };
            yield return new MainMenuItem
            {
                Description = "Download preview videos for the whole library (offline)",
                MenuSection = MenuSection,
                Action = a => QueueLibraryDownload(true, true)
            };
            yield return new MainMenuItem
            {
                Description = "Stop background downloads",
                MenuSection = MenuSection,
                Action = a => { Service.CancelBackground(); Notify("Video previews: background downloads stopped."); }
            };
            yield return new MainMenuItem
            {
                Description = "Clear downloaded preview videos",
                MenuSection = MenuSection,
                Action = a => ConfirmClearCache()
            };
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

        public void ConfirmClearCache()
        {
            var result = PlayniteApi.Dialogs.ShowMessage(
                "Delete all preview videos downloaded by Video Previews?\n(Extra Metadata Loader videos are not touched.)",
                "Video Previews", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (result == MessageBoxResult.Yes)
            {
                Service.CancelBackground();
                Service.ClearCache();
                PreviewHub.RaiseSettingsChanged();
            }
        }
    }
}
