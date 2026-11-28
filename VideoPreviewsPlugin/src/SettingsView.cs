using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace ReskinVideoPreviews
{
    /// <summary>Settings page, built in code so the plugin compiles without the XAML build pipeline.</summary>
    public class SettingsView : UserControl
    {
        private readonly VideoPreviewsPlugin plugin;
        private readonly TextBlock cacheInfo;

        public SettingsView(VideoPreviewsPlugin plugin)
        {
            this.plugin = plugin;
            DataContext = plugin.SettingsViewModel;

            var root = new StackPanel { Margin = new Thickness(20) };

            // ---- Playback
            root.Children.Add(MakeHeader("Playback"));
            var mode = new ComboBox
            {
                DisplayMemberPath = "Value",
                SelectedValuePath = "Key",
                ItemsSource = plugin.SettingsViewModel.PlaybackModes,
                MinWidth = 300,
                HorizontalAlignment = HorizontalAlignment.Left
            };
            mode.SetBinding(Selector_SelectedValue, TwoWay("Settings.PlaybackMode"));
            root.Children.Add(MakeRow("Play preview videos on cover tiles:", mode));
            root.Children.Add(MakeNumber("Max videos at once in \"all visible\" mode (0 = no limit, ~27 MB each):", "Settings.MaxSimultaneousVideos"));
            root.Children.Add(MakeSeconds("Delay before a preview starts (seconds, 0 = instantly):", "Settings.StartDelaySeconds"));
            root.Children.Add(MakeCheck("Play sound for the focused game (all other tiles stay muted)", "Settings.PlaySoundForFocused"));
            var volume = new Slider { Minimum = 0, Maximum = 1, Width = 200, TickFrequency = 0.05, IsSnapToTickEnabled = true, HorizontalAlignment = HorizontalAlignment.Left };
            volume.SetBinding(Slider.ValueProperty, TwoWay("Settings.Volume"));
            root.Children.Add(MakeRow("Volume:", volume));
            root.Children.Add(MakeCheck("Stop previews while Playnite isn't the active window", "Settings.PauseWhenInactive"));

            // ---- Content
            root.Children.Add(MakeHeader("Preview content"));
            var style = new ComboBox
            {
                DisplayMemberPath = "Value",
                SelectedValuePath = "Key",
                ItemsSource = plugin.SettingsViewModel.PreviewStyles,
                MinWidth = 300,
                HorizontalAlignment = HorizontalAlignment.Left
            };
            style.SetBinding(Selector_SelectedValue, TwoWay("Settings.PreviewStyle"));
            root.Children.Add(MakeRow("Preview style:", style));
            root.Children.Add(MakeNumber("Highlight reel: number of shots:", "Settings.SceneCount"));
            root.Children.Add(MakeNumber("Highlight reel: seconds per shot:", "Settings.SceneSeconds"));
            root.Children.Add(new TextBlock
            {
                Text = "Trailers are ranked to prefer gameplay over anime/CGI, update, DLC and pre-order trailers. "
                     + "Changing the style re-generates previews the next time a game is shown.",
                Opacity = 0.7, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0)
            });

            // ---- Storage
            root.Children.Add(MakeHeader("Storage & offline"));
            root.Children.Add(MakeCheck("Fetch videos from the internet when no local video exists (off = offline only)", "Settings.AllowOnlineFetch"));
            root.Children.Add(MakeCheck("Keep fetched videos on disk (off = delete them when Playnite closes)", "Settings.KeepRetrievedVideos"));
            root.Children.Add(MakeCheck("Build previews for the whole library in the background when Playnite starts (games on screen first; also gives offline support)", "Settings.DownloadForOffline"));
            root.Children.Add(MakeNumber("Previews built in parallel (one extra lane is always kept free for the focused game):", "Settings.ParallelBuilds"));
            root.Children.Add(MakeCheck("Include hidden games in background downloads", "Settings.IncludeHiddenGames", 20));
            root.Children.Add(MakeText("Custom cache folder (empty = default):", "Settings.CacheFolder"));

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
            buttons.Children.Add(MakeButton("Download for whole library now", () => plugin.QueueLibraryDownload(true, true)));
            buttons.Children.Add(MakeButton("Open cache folder", OpenCacheFolder));
            buttons.Children.Add(MakeButton("Clear downloaded videos", () => { plugin.ConfirmClearCache(); RefreshCacheInfo(); }));
            root.Children.Add(buttons);
            cacheInfo = new TextBlock { Margin = new Thickness(0, 6, 0, 0), Opacity = 0.7 };
            root.Children.Add(cacheInfo);

            // ---- Sources
            root.Children.Add(MakeHeader("Sources"));
            root.Children.Add(MakeCheck("Use videos already downloaded by Extra Metadata Loader", "Settings.UseExtraMetadataVideos"));
            root.Children.Add(MakeCheck("Prefer Extra Metadata Loader microtrailers over full trailers", "Settings.PreferMicrotrailer", 20));
            root.Children.Add(MakeCheck("Steam store trailers", "Settings.UseSteam"));
            root.Children.Add(MakeCheck("YouTube fallback via yt-dlp (for games not on Steam)", "Settings.UseYouTubeFallback"));
            root.Children.Add(MakeNumber("Max video height (px):", "Settings.MaxVideoHeight"));
            root.Children.Add(MakeNumber("Clip starts at (seconds into the trailer):", "Settings.ClipStartSeconds"));
            root.Children.Add(MakeNumber("Clip length (seconds, 0 = whole trailer):", "Settings.ClipLengthSeconds"));

            // ---- Playnite
            root.Children.Add(MakeHeader("Playnite"));
            root.Children.Add(MakeCheck("Don't ask to start in safe mode after Playnite was closed normally (real crashes still ask)", "Settings.PreventFalseSafeModePrompt"));

            // ---- Tools
            root.Children.Add(MakeHeader("Tools (empty = use Extra Metadata Loader's paths)"));
            root.Children.Add(MakeText("ffmpeg.exe:", "Settings.FfmpegPath"));
            root.Children.Add(MakeText("yt-dlp.exe:", "Settings.YtDlpPath"));
            root.Children.Add(MakeText("yt-dlp cookies.txt:", "Settings.YtDlpCookiesPath"));
            var detected = new TextBlock { Margin = new Thickness(0, 6, 0, 0), Opacity = 0.7, TextWrapping = TextWrapping.Wrap };
            detected.Text = "Detected ffmpeg: " + (plugin.Service.ResolveFfmpeg() ?? "not found — Steam videos need ffmpeg")
                + "\nDetected yt-dlp: " + (plugin.Service.ResolveYtDlp() ?? "not found");
            root.Children.Add(detected);

            Content = new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            Loaded += (s, e) => RefreshCacheInfo();
        }

        private static readonly DependencyProperty Selector_SelectedValue = System.Windows.Controls.Primitives.Selector.SelectedValueProperty;

        private void RefreshCacheInfo()
        {
            long bytes = plugin.Service.GetCacheSizeBytes();
            cacheInfo.Text = string.Format("Cache: {0} ({1:0.0} MB)", plugin.Service.PersistentDir, bytes / 1024.0 / 1024.0);
        }

        private void OpenCacheFolder()
        {
            try
            {
                var dir = plugin.Service.PersistentDir;
                Directory.CreateDirectory(dir);
                Process.Start("explorer.exe", "\"" + dir + "\"");
            }
            catch (Exception) { }
        }

        private static Binding TwoWay(string path)
        {
            return new Binding(path) { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged };
        }

        private static TextBlock MakeHeader(string text)
        {
            return new TextBlock { Text = text, FontSize = 16, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 18, 0, 8) };
        }

        private static FrameworkElement MakeRow(string label, FrameworkElement control)
        {
            var panel = new DockPanel { Margin = new Thickness(0, 4, 0, 4), LastChildFill = true };
            var tb = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0), MinWidth = 300 };
            DockPanel.SetDock(tb, Dock.Left);
            panel.Children.Add(tb);
            panel.Children.Add(control);
            return panel;
        }

        private static FrameworkElement MakeCheck(string label, string path, double indent = 0)
        {
            var cb = new CheckBox { Content = label, Margin = new Thickness(indent, 4, 0, 4) };
            cb.SetBinding(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, TwoWay(path));
            return cb;
        }

        private static FrameworkElement MakeNumber(string label, string path)
        {
            var tb = new TextBox { Width = 100, HorizontalAlignment = HorizontalAlignment.Left };
            tb.SetBinding(TextBox.TextProperty, new Binding(path) { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.LostFocus });
            return MakeRow(label, tb);
        }

        /// <summary>Seconds field that accepts both "0.5" and "0,5", whatever the system locale.</summary>
        private static FrameworkElement MakeSeconds(string label, string path)
        {
            var tb = new TextBox { Width = 100, HorizontalAlignment = HorizontalAlignment.Left };
            tb.SetBinding(TextBox.TextProperty, new Binding(path)
            {
                Mode = BindingMode.TwoWay,
                UpdateSourceTrigger = UpdateSourceTrigger.LostFocus,
                Converter = new SecondsConverter()
            });
            return MakeRow(label, tb);
        }

        private class SecondsConverter : IValueConverter
        {
            public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
            {
                return value is double ? ((double)value).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) : "0";
            }

            public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
            {
                double result;
                var text = (value as string ?? string.Empty).Trim().Replace(',', '.');
                return double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out result) && result >= 0
                    ? (object)result
                    : Binding.DoNothing;
            }
        }

        private static FrameworkElement MakeText(string label, string path)
        {
            var tb = new TextBox { MinWidth = 300 };
            tb.SetBinding(TextBox.TextProperty, new Binding(path) { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.LostFocus });
            return MakeRow(label, tb);
        }

        private static Button MakeButton(string label, Action action)
        {
            var b = new Button { Content = label, Margin = new Thickness(0, 0, 10, 0), Padding = new Thickness(10, 4, 10, 4) };
            b.Click += (s, e) => action();
            return b;
        }
    }
}
