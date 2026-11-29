using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using Playnite.SDK;

namespace ReskinVideoPreviews
{
    /// <summary>
    /// Controller-first settings screen. Used full screen (its own window, opened from the
    /// Extensions menu in fullscreen mode) and embedded in Playnite's desktop add-on settings.
    ///
    /// Input: D-pad / arrows move and change values, A / Enter toggles or runs, LB / RB, triggers
    /// (PageUp/PageDown) switch sections, B / Esc goes back (fullscreen only). Nothing closes the
    /// screen except going back, and in fullscreen every change is saved automatically.
    /// </summary>
    public class SettingsScreen : UserControl
    {
        // ------------------------------------------------------------------ look
        private static readonly Brush PanelBrush = Frozen(new LinearGradientBrush(Color.FromRgb(0x1A, 0x1D, 0x24), Color.FromRgb(0x10, 0x12, 0x17), 90));
        private static readonly Brush BackdropBrush = Frozen(new SolidColorBrush(Color.FromArgb(0xB4, 0x03, 0x05, 0x0B)));
        private static readonly Brush TextBrush = Frozen(new SolidColorBrush(Color.FromRgb(0xF2, 0xF4, 0xF8)));
        private static readonly Brush DimTextBrush = Frozen(new SolidColorBrush(Color.FromArgb(0x99, 0xF2, 0xF4, 0xF8)));
        private static readonly Brush FaintBrush = Frozen(new SolidColorBrush(Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF)));
        private static readonly Brush PanelBorderBrush = Frozen(new SolidColorBrush(Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF)));
        private static readonly Brush AccentBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x2D, 0x8C, 0xFF)));
        private static readonly Brush DangerBrush = Frozen(new SolidColorBrush(Color.FromRgb(0xFF, 0x6B, 0x6B)));
        private static readonly Brush OkBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x5E, 0xD6, 0x8E)));
        private static readonly Brush FocusBrush = Frozen(new SolidColorBrush(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF)));
        private static readonly Brush FocusRingBrush = Frozen(new SolidColorBrush(Color.FromArgb(0x59, 0xFF, 0xFF, 0xFF)));
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        private static Brush Frozen(Brush b) { b.Freeze(); return b; }

        // ------------------------------------------------------------------ state
        private readonly VideoPreviewsPlugin plugin;
        private readonly bool fullscreen;
        private readonly Action close;
        private readonly double scale; // text/spacing scale: larger in fullscreen (TV distance)

        private readonly List<Section> sections = new List<Section>();
        private int sectionIndex;
        private readonly List<Row> rows = new List<Row>(); // rows[0] is always the section tab strip
        private int focusIndex;

        private StackPanel rowPanel;
        private ScrollViewer scroller;
        private StackPanel tabPanel;
        private TextBlock statusText;
        private readonly DispatcherTimer statusTimer;
        private readonly DispatcherTimer saveTimer;
        private int totalGames = -1;
        private DateTime lastCountTime = DateTime.MinValue;
        private long cacheBytes = -1;

        private VideoPreviewSettings S { get { return plugin.SettingsViewModel.Settings; } }

        private class Section
        {
            public string Title;
            public Func<List<Row>> Build;
        }

        private readonly ImageSource backdrop;

        public SettingsScreen(VideoPreviewsPlugin plugin, bool fullscreen, Action close, ImageSource backdrop = null)
        {
            this.backdrop = backdrop;
            this.plugin = plugin;
            this.fullscreen = fullscreen;
            this.close = close;
            scale = fullscreen ? 1.0 : 0.72;

            Focusable = true;
            FocusVisualStyle = null;
            SnapsToDevicePixels = true;
            UseLayoutRounding = true;
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);

            DefineSections();
            Content = BuildLayout();

            statusTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
            statusTimer.Tick += (s, e) => RefreshValues();
            saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            saveTimer.Tick += (s, e) => { saveTimer.Stop(); SaveNow(); };

            // handledEventsToo: Playnite's fullscreen window chrome may mark keys (notably Enter, which is
            // also what the controller's A button becomes) as handled before they tunnel down to us.
            AddHandler(Keyboard.PreviewKeyDownEvent, new KeyEventHandler(OnPreviewKeyDown), true);
            Loaded += (s, e) =>
            {
                ShowSection(0, true); // start on the first setting, like a console settings page
                statusTimer.Start();
            };
            Unloaded += (s, e) =>
            {
                statusTimer.Stop();
                FlushSave();
            };
        }

        // ================================================================== layout

        private double Px(double v) { return Math.Round(v * scale); }

        private UIElement BuildLayout()
        {
            var root = new DockPanel { LastChildFill = true };

            // ---- header
            var header = new Grid { Margin = new Thickness(Px(64), Px(44), Px(64), Px(10)) };
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var titles = new StackPanel();
            titles.Children.Add(new TextBlock { Text = "Video Previews", FontSize = Px(44), FontWeight = FontWeights.SemiBold, Foreground = TextBrush });
            titles.Children.Add(new TextBlock { Text = "Gameplay highlight reels inside your cover tiles", FontSize = Px(20), Foreground = DimTextBrush, Margin = new Thickness(0, Px(4), 0, 0) });
            header.Children.Add(titles);
            var statusChip = new Border
            {
                CornerRadius = new CornerRadius(Px(20)),
                Background = FaintBrush,
                Padding = new Thickness(Px(18), Px(8), Px(18), Px(8)),
                VerticalAlignment = VerticalAlignment.Center
            };
            statusText = new TextBlock { FontSize = Px(18), Foreground = TextBrush };
            statusChip.Child = statusText;
            Grid.SetColumn(statusChip, 1);
            header.Children.Add(statusChip);
            DockPanel.SetDock(header, Dock.Top);
            root.Children.Add(header);

            // ---- section tabs
            var tabsRow = new DockPanel { Margin = new Thickness(Px(64), Px(18), Px(64), Px(6)) };
            if (fullscreen)
            {
                lbPrompt = Prompt("LB", "", Dock.Left);
                rbPrompt = Prompt("RB", "", Dock.Right);
                tabsRow.Children.Add(lbPrompt);
                tabsRow.Children.Add(rbPrompt);
            }
            tabPanel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(Px(fullscreen ? 14 : 0), 0, Px(14), 0) };
            tabsRow.Children.Add(tabPanel);
            DockPanel.SetDock(tabsRow, Dock.Top);
            root.Children.Add(tabsRow);

            var divider = new Border { Height = 1, Background = FaintBrush, Margin = new Thickness(Px(64), Px(6), Px(64), Px(10)) };
            DockPanel.SetDock(divider, Dock.Top);
            root.Children.Add(divider);

            // ---- footer prompts
            var footer = new DockPanel { Margin = new Thickness(Px(64), Px(8), Px(64), Px(36)), LastChildFill = false };
            footerHint = new TextBlock
            {
                Text = fullscreen ? "Changes are saved automatically" : "Changes are saved when you click Save",
                FontSize = Px(17), Foreground = DimTextBrush, VerticalAlignment = VerticalAlignment.Center
            };
            DockPanel.SetDock(footerHint, Dock.Left);
            footer.Children.Add(footerHint);
            promptPanel = new StackPanel { Orientation = Orientation.Horizontal };
            DockPanel.SetDock(promptPanel, Dock.Right);
            footer.Children.Add(promptPanel);
            SetPrompts(false);
            DockPanel.SetDock(footer, Dock.Bottom);
            root.Children.Add(footer);

            // ---- rows
            rowPanel = new StackPanel { Margin = new Thickness(Px(48), 0, Px(48), Px(20)) };
            scroller = new ScrollViewer
            {
                Content = rowPanel,
                VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Focusable = false,
                CanContentScroll = false
            };
            root.Children.Add(scroller);

            if (!fullscreen)
            {
                return new Border { Background = PanelBrush, CornerRadius = new CornerRadius(8), Child = root, MinHeight = 560 };
            }

            // Fullscreen: fixed 1920x1080 design scaled to any TV / monitor resolution.
            var panel = new Border
            {
                Background = PanelBrush,
                CornerRadius = new CornerRadius(18),
                BorderBrush = PanelBorderBrush,
                BorderThickness = new Thickness(1),
                Margin = new Thickness(150, 70, 150, 70),
                Child = root
                // No DropShadowEffect/BlurEffect anywhere: live effects are re-rendered for every change and
                // make each controller input take seconds to show up when Playnite renders in software.
            };
            var design = new Grid { Width = 1920, Height = 1080 };
            design.Children.Add(panel);
            // Blurred, dimmed snapshot of the library fills the window; the 16:9 design is scaled on top.
            var layers = new Grid { Background = Brushes.Black, ClipToBounds = true };
            if (backdrop != null)
            {
                // The snapshot is tiny (~1/12 size); smooth upscaling turns it into a soft blur for free.
                var image = new Image { Source = backdrop, Stretch = Stretch.UniformToFill };
                RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.Linear);
                layers.Children.Add(image);
            }
            layers.Children.Add(new Border { Background = BackdropBrush });
            layers.Children.Add(new Viewbox { Stretch = Stretch.Uniform, Child = design });
            return layers;
        }

        private FrameworkElement lbPrompt, rbPrompt;
        private StackPanel promptPanel;

        /// <summary>Footer button hints for the settings list or the file browser.</summary>
        private void SetPrompts(bool browsing)
        {
            promptPanel.Children.Clear();
            if (browsing)
            {
                promptPanel.Children.Add(Prompt("A", "Open / choose", null));
                promptPanel.Children.Add(Prompt("LB", "Up a folder", null));
                promptPanel.Children.Add(Prompt("Y", "Type a path", null));
                promptPanel.Children.Add(Prompt("B", "Cancel", null));
            }
            else
            {
                promptPanel.Children.Add(Prompt("A", "Select", null));
                promptPanel.Children.Add(Prompt("DPad", "Change", null));
                if (fullscreen)
                {
                    promptPanel.Children.Add(Prompt("LBRB", "Section", null));
                    promptPanel.Children.Add(Prompt("B", "Back", null));
                }
            }
            if (footerHint != null)
            {
                footerHint.Text = browsing
                    ? (browser != null && !browser.PickFolder ? "Showing folders and " + browser.Extension + " files" : "Showing folders")
                    : fullscreen ? "Changes are saved automatically" : "Changes are saved when you click Save";
            }
            var tabVisibility = browsing ? Visibility.Collapsed : Visibility.Visible;
            if (lbPrompt != null) lbPrompt.Visibility = tabVisibility;
            if (rbPrompt != null) rbPrompt.Visibility = tabVisibility;
        }

        private TextBlock footerHint;

        /// <summary>Controller prompt: the theme's own button glyph (Xbox/PlayStation style) plus a label.</summary>
        private FrameworkElement Prompt(string button, string label, Dock? dock)
        {
            var panel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(Px(22), 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            Action<string> addGlyph = key =>
            {
                var template = fullscreen ? TryFindResource("ButtonPrompt" + key) as DataTemplate : null;
                if (template != null)
                {
                    panel.Children.Add(new ContentControl { ContentTemplate = template, Height = Px(34), Width = Px(34), Focusable = false, Margin = new Thickness(0, 0, Px(4), 0) });
                }
                else
                {
                    string text = key == "A" ? (fullscreen ? "A" : "Enter") : key == "B" ? "B" : key;
                    panel.Children.Add(new Border
                    {
                        CornerRadius = new CornerRadius(Px(17)),
                        BorderBrush = DimTextBrush,
                        BorderThickness = new Thickness(1.5),
                        MinWidth = Px(34),
                        Height = Px(34),
                        Padding = new Thickness(Px(8), 0, Px(8), 0),
                        Margin = new Thickness(0, 0, Px(4), 0),
                        Child = new TextBlock { Text = text, FontSize = Px(16), FontWeight = FontWeights.SemiBold, Foreground = TextBrush, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center }
                    });
                }
            };

            if (button == "DPad")
            {
                var glyph = fullscreen ? TryFindResource("ButtonPromptDPad") as DataTemplate : null;
                if (glyph != null) addGlyph("DPad");
                else panel.Children.Add(new TextBlock { Text = "◀ ▶", FontSize = Px(20), Foreground = TextBrush, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, Px(8), 0) });
            }
            else if (button == "LBRB")
            {
                addGlyph("LB");
                addGlyph("RB");
            }
            else
            {
                addGlyph(button);
            }

            if (!string.IsNullOrEmpty(label))
            {
                panel.Children.Add(new TextBlock { Text = label, FontSize = Px(19), Foreground = TextBrush, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(Px(4), 0, 0, 0) });
            }
            if (dock.HasValue)
            {
                panel.Margin = new Thickness(0);
                DockPanel.SetDock(panel, dock.Value);
            }
            return panel;
        }

        // ================================================================== sections

        private void DefineSections()
        {
            sections.Add(new Section { Title = "Playback", Build = BuildPlayback });
            sections.Add(new Section { Title = "Previews", Build = BuildPreviews });
            sections.Add(new Section { Title = "Storage & offline", Build = BuildStorage });
            sections.Add(new Section { Title = "Sources", Build = BuildSources });
            sections.Add(new Section { Title = "Advanced", Build = BuildAdvanced });
        }

        private List<Row> BuildPlayback()
        {
            return new List<Row>
            {
                Choice("Play previews",
                    "Which cover tiles play their preview.",
                    new[] { "Only the focused game", "All visible games", "Off" },
                    () => (int)S.PlaybackMode,
                    i => S.PlaybackMode = (PreviewPlaybackMode)i),
                Number("Delay before a preview starts",
                    "How long a game has to stay focused before its preview plays.",
                    () => S.StartDelayMs / 1000.0, v => S.StartDelayMs = (int)Math.Round(v * 1000),
                    0, 10, 0.25, v => v <= 0 ? "Instant" : v.ToString("0.##", Inv) + " s"),
                Toggle("Hide title and logos during previews",
                    "Fades out the game title, platform logo and store badge so the video is unobstructed.",
                    () => S.HideOverlayWhilePlaying, v => S.HideOverlayWhilePlaying = v),
                Number("Hide them after",
                    "Time from when the preview appears. They come back when the preview stops.",
                    () => S.OverlayHideDelayMs / 1000.0, v => S.OverlayHideDelayMs = (int)Math.Round(v * 1000),
                    0, 10, 0.25, v => v <= 0 ? "Right away" : v.ToString("0.##", Inv) + " s",
                    () => !S.HideOverlayWhilePlaying),
                Toggle("Sound for the focused game",
                    "All other tiles always stay muted.",
                    () => S.PlaySoundForFocused, v => S.PlaySoundForFocused = v),
                Number("Volume", null,
                    () => Math.Round(S.Volume * 100), v => S.Volume = v / 100.0,
                    0, 100, 5, v => v.ToString("0", Inv) + " %",
                    () => !S.PlaySoundForFocused),
                Number("Videos at once",
                    "Limit for \"All visible games\". Playnite is 32-bit; each video uses about 27 MB of memory.",
                    () => S.MaxSimultaneousVideos, v => S.MaxSimultaneousVideos = (int)v,
                    0, 48, 2, v => v <= 0 ? "No limit" : v.ToString("0", Inv),
                    () => S.PlaybackMode != PreviewPlaybackMode.AllVisible),
                Toggle("Pause when Playnite is in the background",
                    "Stops previews while another window is active.",
                    () => S.PauseWhenInactive, v => S.PauseWhenInactive = v)
            };
        }

        private List<Row> BuildPreviews()
        {
            return new List<Row>
            {
                Choice("Preview style",
                    "Highlight reels show short gameplay shots from across the whole trailer.",
                    new[] { "Highlight reel", "Continuous trailer clip" },
                    () => (int)S.PreviewStyle,
                    i => S.PreviewStyle = (PreviewStyle)i),
                Number("Shots per reel", null,
                    () => S.SceneCount, v => S.SceneCount = (int)v,
                    2, 20, 1, v => v.ToString("0", Inv),
                    () => S.PreviewStyle != PreviewStyle.HighlightReel),
                Number("Seconds per shot", null,
                    () => S.SceneSeconds, v => S.SceneSeconds = v,
                    1, 10, 0.5, v => v.ToString("0.#", Inv) + " s",
                    () => S.PreviewStyle != PreviewStyle.HighlightReel),
                Number("Clip starts at", "Seconds into the trailer.",
                    () => S.ClipStartSeconds, v => S.ClipStartSeconds = (int)v,
                    0, 60, 1, v => v.ToString("0", Inv) + " s",
                    () => S.PreviewStyle != PreviewStyle.TrailerClip),
                Number("Clip length", null,
                    () => S.ClipLengthSeconds, v => S.ClipLengthSeconds = (int)v,
                    0, 120, 5, v => v <= 0 ? "Whole trailer" : v.ToString("0", Inv) + " s",
                    () => S.PreviewStyle != PreviewStyle.TrailerClip),
                Choice("Video quality",
                    "Higher quality looks sharper on large screens but takes more space.",
                    new[] { "360p", "480p", "720p" },
                    () => S.MaxVideoHeight <= 360 ? 0 : S.MaxVideoHeight <= 480 ? 1 : 2,
                    i => S.MaxVideoHeight = i == 0 ? 360 : i == 1 ? 480 : 720),
                Info("These apply to previews built from now on. Use “Rebuild all previews” under Storage & offline to update existing ones.")
            };
        }

        private List<Row> BuildStorage()
        {
            var list = new List<Row>
            {
                Status(),
                Toggle("Build previews in the background",
                    "Starts with Playnite, games on screen first. Previews are kept on disk and also work offline.",
                    () => S.DownloadForOffline, v => S.DownloadForOffline = v),
                Number("Builds in parallel",
                    "One extra lane is always kept free for the focused game.",
                    () => S.ParallelBuilds, v => S.ParallelBuilds = (int)v,
                    1, VideoService.MaxParallelBuilds, 1, v => v.ToString("0", Inv)),
                Toggle("Include hidden games", null,
                    () => S.IncludeHiddenGames, v => S.IncludeHiddenGames = v),
                Toggle("Download from the internet",
                    "Off = only use videos that are already on this PC.",
                    () => S.AllowOnlineFetch, v => S.AllowOnlineFetch = v),
                Toggle("Keep downloaded previews",
                    "Off = previews are deleted when Playnite closes.",
                    () => S.KeepRetrievedVideos, v => S.KeepRetrievedVideos = v),
                Action("Build missing previews now", "Queues every game that doesn't have a preview yet.", "Start", false,
                    () => plugin.QueueLibraryDownload(true, true)),
                Action("Stop background building", null, "Stop", false,
                    () => plugin.Service.CancelBackground()),
                Action("Rebuild all previews", "Deletes all previews and builds them again with the current settings.", "Rebuild", true,
                    () =>
                    {
                        plugin.Service.CancelBackground();
                        plugin.Service.ClearCache();
                        PreviewHub.RaiseSettingsChanged();
                        plugin.QueueLibraryDownload(true, true);
                        cacheBytes = -1;
                    }),
                Action("Delete all previews", "Frees the disk space. Extra Metadata Loader videos are not touched.", "Delete", true,
                    () =>
                    {
                        plugin.Service.CancelBackground();
                        plugin.Service.ClearCache();
                        PreviewHub.RaiseSettingsChanged();
                        cacheBytes = -1;
                    })
            };
            if (!fullscreen)
            {
                list.Add(Action("Open preview folder", null, "Open", false, () =>
                {
                    try
                    {
                        Directory.CreateDirectory(plugin.Service.PersistentDir);
                        Process.Start("explorer.exe", "\"" + plugin.Service.PersistentDir + "\"");
                    }
                    catch { }
                }));
            }
            return list;
        }

        private List<Row> BuildSources()
        {
            return new List<Row>
            {
                Toggle("Steam store trailers",
                    "Ranked to prefer gameplay over anime, CGI, update, DLC and reaction videos.",
                    () => S.UseSteam, v => S.UseSteam = v),
                Toggle("YouTube fallback",
                    "For games that aren't on Steam. Needs yt-dlp.",
                    () => S.UseYouTubeFallback, v => S.UseYouTubeFallback = v),
                Toggle("Use Extra Metadata Loader videos",
                    "Shown while a reel is being built, and used to build reels offline.",
                    () => S.UseExtraMetadataVideos, v => S.UseExtraMetadataVideos = v),
                Toggle("Prefer microtrailers", "From Extra Metadata Loader.",
                    () => S.PreferMicrotrailer, v => S.PreferMicrotrailer = v,
                    () => !S.UseExtraMetadataVideos)
            };
        }

        private List<Row> BuildAdvanced()
        {
            return new List<Row>
            {
                PathRow("ffmpeg", "Needed to build previews. Empty = use Extra Metadata Loader's ffmpeg or the one on PATH.",
                    () => S.FfmpegPath, v => S.FfmpegPath = v, () => plugin.Service.ResolveFfmpeg(), "ffmpeg.exe", true),
                PathRow("yt-dlp", "Optional, for the YouTube fallback.",
                    () => S.YtDlpPath, v => S.YtDlpPath = v, () => plugin.Service.ResolveYtDlp(), "yt-dlp.exe", false),
                PathRow("yt-dlp cookies file", "Optional, helps when YouTube blocks downloads.",
                    () => S.YtDlpCookiesPath, v => S.YtDlpCookiesPath = v, () => plugin.Service.ResolveCookies(), "cookies.txt", false),
                PathRow("Preview folder", "Where previews are stored. Empty = inside Playnite's extension data.",
                    () => S.CacheFolder, v => { S.CacheFolder = v; plugin.Service.InvalidateIndex(); }, () => plugin.Service.PersistentDir, null, false),
                Toggle("Skip the bogus safe-mode prompt",
                    "Don't ask to start in safe mode after Playnite was closed normally (e.g. Alt+F4). Real crashes still ask.",
                    () => S.PreventFalseSafeModePrompt, v => S.PreventFalseSafeModePrompt = v),
                Action("Reset all settings", "Back to the defaults. Downloaded previews are kept.", "Reset", true, () =>
                {
                    plugin.SettingsViewModel.Settings = new VideoPreviewSettings();
                    plugin.Service.InvalidateIndex();
                })
            };
        }

        // ================================================================== row factories

        private Row Toggle(string label, string description, Func<bool> get, Action<bool> set, Func<bool> dimmed = null)
        {
            var row = new Row(this, label, description, dimmed);
            row.IsToggle = true;
            row.GetToggle = get;
            row.Activate = () => { set(!get()); Changed(); };
            row.Adjust = dir => { bool target = dir > 0; if (get() != target) { set(target); Changed(); } };
            return row;
        }

        private Row Choice(string label, string description, string[] options, Func<int> get, Action<int> set, Func<bool> dimmed = null)
        {
            var row = new Row(this, label, description, dimmed);
            row.HasArrows = true;
            row.ReadValue = () => options[Math.Max(0, Math.Min(options.Length - 1, get()))];
            row.Adjust = dir =>
            {
                int next = (get() + dir + options.Length) % options.Length;
                set(next);
                Changed();
            };
            row.Activate = () => row.Adjust(1);
            return row;
        }

        private Row Number(string label, string description, Func<double> get, Action<double> set,
            double min, double max, double step, Func<double, string> format, Func<bool> dimmed = null)
        {
            var row = new Row(this, label, description, dimmed);
            row.HasArrows = true;
            row.ReadValue = () => format(get());
            row.Adjust = dir =>
            {
                double current = get();
                double next = Math.Round((Math.Round(current / step) + dir) * step, 3);
                next = Math.Max(min, Math.Min(max, next));
                if (Math.Abs(next - current) > 1e-9) { set(next); Changed(); }
                else row.Nudge(dir);
            };
            row.Activate = () =>
            {
                // A steps forward and wraps around, so a controller user never gets stuck at the end.
                double current = get();
                double next = Math.Round((Math.Round(current / step) + 1) * step, 3);
                set(next > max + 1e-9 ? min : next);
                Changed();
            };
            return row;
        }

        private Row Action(string label, string description, string verb, bool needsConfirm, Action run)
        {
            var row = new Row(this, label, description, null);
            row.IsAction = true;
            row.ReadValue = () => verb;
            row.Activate = () =>
            {
                if (needsConfirm && !row.Armed)
                {
                    row.Arm("Press again to confirm");
                    return;
                }
                row.Disarm();
                run();
                row.Flash("Done");
                RefreshValues();
            };
            return row;
        }

        private Row PathRow(string label, string description, Func<string> get, Action<string> set, Func<string> detected, string fileName, bool required)
        {
            var row = new Row(this, label, description, null);
            row.IsAction = true;
            row.ReadValue = () =>
            {
                var value = get();
                if (!string.IsNullOrWhiteSpace(value)) return ShortPath(value);
                var auto = detected == null ? null : detected();
                if (auto != null) return "Auto · " + ShortPath(auto);
                return required ? "Not found" : "Not set";
            };
            row.ValueBrush = () =>
            {
                if (!string.IsNullOrWhiteSpace(get())) return File.Exists(get()) || Directory.Exists(get()) ? TextBrush : DangerBrush;
                var auto = detected == null ? null : detected();
                return auto == null && required ? DangerBrush : DimTextBrush;
            };
            row.Activate = () =>
            {
                if (fullscreen)
                {
                    // Controller-friendly file browser inside this screen.
                    OpenBrowser(new Browser
                    {
                        Label = label,
                        FileName = fileName,
                        Get = get,
                        Set = set,
                        Detected = detected
                    });
                    return;
                }

                // Desktop mode: Windows' own pickers.
                string chosen;
                if (fileName != null)
                {
                    var ext = System.IO.Path.GetExtension(fileName);
                    chosen = plugin.PlayniteApi.Dialogs.SelectFile(
                        fileName + "|" + fileName + "|" + ext.TrimStart('.').ToUpperInvariant() + " files|*" + ext + "|All files|*.*");
                }
                else
                {
                    chosen = plugin.PlayniteApi.Dialogs.SelectFolder();
                }
                if (!string.IsNullOrEmpty(chosen))
                {
                    set(chosen);
                    Changed();
                }
                FocusRow(focusIndex);
            };
            return row;
        }

        // ================================================================== file browser (fullscreen)

        /// <summary>State of the in-screen file / folder browser opened from a path row.</summary>
        private class Browser
        {
            public string Label;          // "yt-dlp"
            public string FileName;       // preferred file name ("yt-dlp.exe"); null = pick a folder
            public Func<string> Get;
            public Action<string> Set;
            public Func<string> Detected;
            public int ReturnSection, ReturnFocus;
            public string Dir;            // folder shown; null = "This PC" (options, shortcuts, drives)

            public bool PickFolder { get { return FileName == null; } }
            public string Extension { get { return FileName == null ? null : System.IO.Path.GetExtension(FileName); } }
            public string Current
            {
                get
                {
                    var value = Get();
                    if (!string.IsNullOrWhiteSpace(value)) return value;
                    return Detected == null ? null : Detected();
                }
            }
        }

        private Browser browser;
        private const int MaxBrowserEntries = 400;

        // Segoe Fluent Icons / Segoe MDL2 Assets glyphs.
        private const string GlyphFolder = "\uE8B7", GlyphFile = "\uE8A5", GlyphUp = "\uE74A", GlyphDrive = "\uEDA2",
            GlyphKeyboard = "\uE765", GlyphReset = "\uE7A7", GlyphDownload = "\uE896", GlyphDesktop = "\uE7F4",
            GlyphCheck = "\uE73E", GlyphHome = "\uE80F", GlyphApp = "\uE756", GlyphPackage = "\uE7B8", GlyphGame = "\uE7FC";

        private void OpenBrowser(Browser b)
        {
            b.ReturnSection = sectionIndex;
            b.ReturnFocus = focusIndex;
            browser = b;
            SetPrompts(true);

            // Start where the current (or auto-detected) file lives, with it selected.
            string dir = null, focusKey = null;
            var start = b.Current;
            if (!string.IsNullOrWhiteSpace(start))
            {
                try
                {
                    start = Environment.ExpandEnvironmentVariables(start.Trim().Trim('"'));
                    if (File.Exists(start))
                    {
                        dir = System.IO.Path.GetDirectoryName(start);
                        focusKey = start;
                    }
                    else if (Directory.Exists(start))
                    {
                        if (b.PickFolder && ParentOf(start) != null)
                        {
                            dir = ParentOf(start);
                            focusKey = new DirectoryInfo(start).FullName;
                        }
                        else dir = start;
                    }
                    else
                    {
                        var parent = System.IO.Path.GetDirectoryName(start);
                        if (!string.IsNullOrEmpty(parent) && Directory.Exists(parent)) dir = parent;
                    }
                }
                catch { dir = null; }
            }
            ShowFolder(dir, focusKey);
        }

        private void CloseBrowser(string picked)
        {
            if (browser == null) return;
            var b = browser;
            browser = null;
            SetPrompts(false);
            if (picked != null)
            {
                b.Set(picked);
                Changed();
            }
            ShowSection(b.ReturnSection, false);
            FocusRow(b.ReturnFocus);
            if (picked != null && b.ReturnFocus < rows.Count) rows[b.ReturnFocus].Flash(picked.Length == 0 ? "Using the default" : "Saved");
        }

        private static string ParentOf(string dir)
        {
            try
            {
                var parent = new DirectoryInfo(dir).Parent;
                return parent == null ? null : parent.FullName;
            }
            catch { return null; }
        }

        private void ShowFolder(string dir, string focusKey)
        {
            var b = browser;
            b.Dir = dir;
            var list = new List<Row>();
            if (dir == null)
            {
                list.AddRange(BrowserHomeRows());
            }
            else
            {
                var parent = ParentOf(dir);
                var up = BrowseRow(GlyphUp, parent == null ? "This PC" : "Up one level",
                    parent == null ? "Shortcuts, drives and options" : null, "",
                    () => GoUp());
                list.Add(up);
                if (b.PickFolder)
                {
                    list.Add(BrowseRow(GlyphCheck, "Use this folder", dir, "Select", () => CloseBrowser(dir)));
                }

                int shown = 0, total = 0;
                var entries = new List<Row>();
                string error = null;
                try
                {
                    var info = new DirectoryInfo(dir);
                    foreach (var sub in info.EnumerateDirectories()
                        .Where(d => (d.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0)
                        .OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase))
                    {
                        total++;
                        if (shown >= MaxBrowserEntries) continue;
                        shown++;
                        var path = sub.FullName;
                        var row = BrowseRow(GlyphFolder, sub.Name, null, "", () => ShowFolder(path, null));
                        row.Key = path;
                        row.OpensFolder = true;
                        entries.Add(row);
                    }
                    if (!b.PickFolder)
                    {
                        var ext = b.Extension;
                        foreach (var file in info.EnumerateFiles("*" + ext)
                            .Where(f => (f.Attributes & FileAttributes.Hidden) == 0)
                            .OrderBy(f => string.Equals(f.Name, b.FileName, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                            .ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase))
                        {
                            total++;
                            if (shown >= MaxBrowserEntries) continue;
                            shown++;
                            var path = file.FullName;
                            bool exact = string.Equals(file.Name, b.FileName, StringComparison.OrdinalIgnoreCase);
                            var row = BrowseRow(exact ? GlyphApp : GlyphFile, file.Name, null, FormatSize(file.Length), () => CloseBrowser(path));
                            row.Key = path;
                            if (exact) row.ValueBrush = () => OkBrush;
                            entries.Add(row);
                        }
                    }
                }
                catch (Exception e)
                {
                    error = e is UnauthorizedAccessException ? "You don't have access to this folder." : "Can't open this folder: " + e.Message;
                }

                if (error != null) list.Add(Info(error));
                else if (entries.Count == 0) list.Add(Info(b.PickFolder ? "No subfolders here." : "No " + b.Extension + " files or subfolders here."));
                list.AddRange(entries);
                if (total > shown) list.Add(Info(string.Format(Inv, "{0} more not shown. Press Y to type a path instead.", total - shown)));
            }

            ShowRows(list, focusKey);
            UpdateBrowserHeader();
        }

        private IEnumerable<Row> BrowserHomeRows()
        {
            var b = browser;
            var list = new List<Row>();
            list.Add(BrowseRow(GlyphKeyboard, "Type a path", "Opens the on-screen keyboard.", "", () => TypePath()));

            bool hasValue = !string.IsNullOrWhiteSpace(b.Get());
            string auto = b.Detected == null ? null : b.Detected();
            string defaultDescription = b.PickFolder
                ? "Inside Playnite's extension data."
                : hasValue ? "Clears the path set here."
                : auto != null ? "Currently finds " + auto
                : "Nothing is found automatically right now.";
            var useDefault = BrowseRow(GlyphReset, b.PickFolder ? "Use the default folder" : "Find it automatically",
                defaultDescription, "", () => CloseBrowser(string.Empty));
            useDefault.Key = "::default";
            list.Add(useDefault);

            list.Add(Info("Shortcuts"));
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Action<string, string, string> place = (glyph, name, path) =>
            {
                if (string.IsNullOrEmpty(path)) return;
                try
                {
                    path = System.IO.Path.GetFullPath(path).TrimEnd('\\');
                    if (path.EndsWith(":")) path += "\\";
                    if (!Directory.Exists(path) || !seen.Add(path)) return;
                }
                catch { return; }
                var target = path;
                var row = BrowseRow(glyph, name, path, "", () => ShowFolder(target, null));
                row.OpensFolder = true;
                list.Add(row);
            };

            var current = b.Current;
            if (!string.IsNullOrWhiteSpace(current))
            {
                try
                {
                    var folder = Directory.Exists(current) ? current : System.IO.Path.GetDirectoryName(current);
                    place(GlyphCheck, hasValue ? "Current location" : "Found automatically", folder);
                }
                catch { }
            }
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!b.PickFolder && b.Extension == ".exe")
            {
                place(GlyphPackage, "WinGet apps", System.IO.Path.Combine(local, @"Microsoft\WinGet\Links"));
                place(GlyphPackage, "WinGet packages", System.IO.Path.Combine(local, @"Microsoft\WinGet\Packages"));
            }
            place(GlyphDownload, "Downloads", System.IO.Path.Combine(profile, "Downloads"));
            place(GlyphDesktop, "Desktop", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
            place(GlyphFolder, "Documents", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
            place(GlyphHome, "User folder", profile);
            if (!b.PickFolder && b.Extension == ".exe")
            {
                place(GlyphFolder, "Program Files", Environment.GetEnvironmentVariable("ProgramW6432") ?? Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
                place(GlyphFolder, "Program Files (x86)", Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86));
            }
            try { place(GlyphGame, "Playnite", plugin.PlayniteApi.Paths.ApplicationPath); } catch { }

            list.Add(Info("Drives"));
            foreach (var drive in DriveInfo.GetDrives())
            {
                try
                {
                    // Only local drives: IsReady on network drives can block for a long time.
                    if (drive.DriveType != DriveType.Fixed && drive.DriveType != DriveType.Removable) continue;
                    if (!drive.IsReady) continue;
                    var root = drive.RootDirectory.FullName;
                    var name = string.IsNullOrWhiteSpace(drive.VolumeLabel)
                        ? (drive.DriveType == DriveType.Removable ? "USB drive" : "Local disk")
                        : drive.VolumeLabel;
                    var row = BrowseRow(GlyphDrive, name + " (" + root.TrimEnd('\\') + ")", null,
                        FormatSize(drive.AvailableFreeSpace) + " free", () => ShowFolder(root, null));
                    row.Key = root;
                    row.OpensFolder = true;
                    list.Add(row);
                }
                catch { }
            }
            return list;
        }

        private Row BrowseRow(string glyph, string label, string description, string value, Action activate)
        {
            var row = new Row(this, label, description, null);
            row.IsAction = true;
            row.ReadValue = () => value;
            row.Activate = activate;
            row.SetIcon(glyph);
            return row;
        }

        private void GoUp()
        {
            if (browser == null || browser.Dir == null) return;
            var from = browser.Dir;
            ShowFolder(ParentOf(from), new DirectoryInfo(from).FullName);
        }

        private void TypePath()
        {
            var b = browser;
            if (b == null) return;
            var prefill = b.Get();
            if (string.IsNullOrWhiteSpace(prefill)) prefill = b.Detected == null ? null : b.Detected();
            if (string.IsNullOrWhiteSpace(prefill) && b.Dir != null)
            {
                prefill = b.PickFolder ? b.Dir : System.IO.Path.Combine(b.Dir, b.FileName);
            }
            var result = plugin.PlayniteApi.Dialogs.SelectString(
                (b.PickFolder ? "Folder" : "Full path to " + b.FileName) + ". Leave empty to use the default.",
                b.Label, prefill ?? string.Empty);
            if (browser != b) return;
            if (result == null || !result.Result)
            {
                FocusRow(focusIndex);
                return;
            }
            var text = Environment.ExpandEnvironmentVariables((result.SelectedString ?? string.Empty).Trim().Trim('"'));
            if (text.Length > 0 && !b.PickFolder && Directory.Exists(text))
            {
                ShowFolder(text, null); // typed a folder: browse it
                return;
            }
            CloseBrowser(text);
        }

        private static string FormatSize(long bytes)
        {
            if (bytes >= 1L << 40) return (bytes / (double)(1L << 40)).ToString("0.#", Inv) + " TB";
            if (bytes >= 1L << 30) return (bytes / (double)(1L << 30)).ToString(bytes >= 100L << 30 ? "0" : "0.#", Inv) + " GB";
            if (bytes >= 1L << 20) return (bytes / (double)(1L << 20)).ToString("0.#", Inv) + " MB";
            if (bytes >= 1L << 10) return (bytes / 1024.0).ToString("0", Inv) + " KB";
            return bytes.ToString(Inv) + " B";
        }

        private void UpdateBrowserHeader()
        {
            tabPanel.Children.Clear();
            var b = browser;
            var line = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(Px(6), Px(8), 0, Px(8)) };
            line.Children.Add(new TextBlock
            {
                Text = b.PickFolder ? "Choose a folder for " + b.Label.ToLowerInvariant() : "Choose " + b.FileName,
                FontSize = Px(22),
                FontWeight = FontWeights.SemiBold,
                Foreground = TextBrush,
                VerticalAlignment = VerticalAlignment.Center
            });
            line.Children.Add(new TextBlock
            {
                Text = b.Dir ?? "This PC",
                FontSize = Px(20),
                Foreground = DimTextBrush,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = Px(1000),
                Margin = new Thickness(Px(22), 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            });
            tabPanel.Children.Add(line);
        }

        private Row Info(string text)
        {
            var row = new Row(this, text, null, null);
            row.IsInfo = true;
            return row;
        }

        private Row Status()
        {
            var row = new Row(this, "Previews", null, null);
            row.IsInfo = true;
            row.IsStatus = true;
            row.ReadValue = () => StatusLine(true);
            return row;
        }

        private static string ShortPath(string path)
        {
            if (path.Length <= 46) return path;
            return path.Substring(0, 14) + "…" + path.Substring(path.Length - 30);
        }

        // ================================================================== behaviour

        private void Changed()
        {
            PreviewHub.RaiseSettingsChanged(); // tiles behind the screen react immediately
            if (fullscreen)
            {
                saveTimer.Stop();
                saveTimer.Start();
            }
            RefreshValues();
        }

        private void SaveNow()
        {
            plugin.SettingsViewModel.Save();
        }

        private void FlushSave()
        {
            if (saveTimer.IsEnabled)
            {
                saveTimer.Stop();
                SaveNow();
            }
        }

        private void ShowSection(int index, bool focusFirstSetting)
        {
            sectionIndex = (index + sections.Count) % sections.Count;
            rows.Clear();
            rowPanel.Children.Clear();

            // Tab strip (row 0): left/right switches sections.
            tabPanel.Children.Clear();
            for (int i = 0; i < sections.Count; i++)
            {
                int target = i;
                bool selected = i == sectionIndex;
                var tab = new Border
                {
                    Padding = new Thickness(Px(20), Px(8), Px(20), Px(8)),
                    Margin = new Thickness(0, 0, Px(6), 0),
                    CornerRadius = new CornerRadius(Px(22)),
                    Background = selected ? TextBrush : Brushes.Transparent,
                    Cursor = Cursors.Hand,
                    Child = new TextBlock
                    {
                        Text = sections[i].Title,
                        FontSize = Px(21),
                        FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal,
                        Foreground = selected ? new SolidColorBrush(Color.FromRgb(0x10, 0x12, 0x17)) : DimTextBrush
                    }
                };
                tab.MouseLeftButtonUp += (s, e) => { ShowSection(target, false); e.Handled = true; };
                tabPanel.Children.Add(tab);
            }
            var tabRow = new Row(this, null, null, null) { IsTabStrip = true };
            tabRow.Adjust = dir => ShowSection(sectionIndex + dir, false);
            tabRow.Activate = () => ShowSection(sectionIndex + 1, false);
            rows.Add(tabRow);
            AddRows(sections[sectionIndex].Build());

            int first = rows.FindIndex(1, r => r.CanFocus);
            FocusRow(focusFirstSetting && first > 0 ? first : 0);
        }

        private void AddRows(IEnumerable<Row> list)
        {
            foreach (var row in list)
            {
                rows.Add(row);
                rowPanel.Children.Add(row);
            }
            scroller.ScrollToTop();
            RefreshValues();
        }

        /// <summary>Browser listing: row 0 is an inert placeholder for the header, focus starts on <paramref name="focusKey"/>.</summary>
        private void ShowRows(List<Row> list, string focusKey)
        {
            if (focusIndex >= 0 && focusIndex < rows.Count) rows[focusIndex].Disarm();
            rows.Clear();
            rowPanel.Children.Clear();
            rows.Add(new Row(this, null, null, null) { IsTabStrip = true });
            AddRows(list);

            int target = focusKey == null ? -1
                : rows.FindIndex(1, r => r.CanFocus && string.Equals(r.Key, focusKey, StringComparison.OrdinalIgnoreCase));
            if (target < 0) target = rows.FindIndex(1, r => r.CanFocus);
            focusIndex = -1;
            if (target > 0)
            {
                // Rows only have a size after layout; bring the target into view once they do.
                FocusRow(target);
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => { if (target < rows.Count && focusIndex == target) FocusRow(target); }));
            }
        }

        private void FocusRow(int index)
        {
            if (rows.Count == 0) return;
            index = Math.Max(0, Math.Min(rows.Count - 1, index));
            if (browser != null && index == 0)
            {
                // The browser has no tab strip to land on.
                int first = rows.FindIndex(1, r => r.CanFocus);
                if (first < 0) { Keyboard.Focus(this); return; }
                index = first;
            }
            if (focusIndex >= 0 && focusIndex < rows.Count && focusIndex != index) rows[focusIndex].Disarm();
            focusIndex = index;
            for (int i = 0; i < rows.Count; i++) rows[i].SetFocused(i == index);
            UpdateTabStripFocus(index == 0);

            if (index == 0)
            {
                Keyboard.Focus(this);
                scroller.ScrollToTop();
            }
            else
            {
                Keyboard.Focus(rows[index]);
                rows[index].BringIntoView(new Rect(0, -Px(60), rows[index].ActualWidth, rows[index].ActualHeight + Px(120)));
            }
        }

        private void UpdateTabStripFocus(bool focused)
        {
            for (int i = 0; i < tabPanel.Children.Count; i++)
            {
                var tab = tabPanel.Children[i] as Border;
                if (tab == null) continue;
                tab.BorderBrush = focused && i == sectionIndex ? AccentBrush : Brushes.Transparent;
                tab.BorderThickness = new Thickness(focused && i == sectionIndex ? Px(3) : 0);
            }
        }

        private void Move(int dir)
        {
            int i = focusIndex;
            do { i += dir; } while (i > 0 && i < rows.Count && !rows[i].CanFocus);
            if (i < 0 || i >= rows.Count) return;
            if (i == 0 && browser != null) return; // top of the browser list
            if (i == 0 || rows[i].CanFocus) FocusRow(i);
        }

        /// <summary>Jump a page in long lists (triggers / PageUp / PageDown in the browser).</summary>
        private void MoveBy(int count)
        {
            int target = Math.Max(1, Math.Min(rows.Count - 1, focusIndex + count));
            int step = count < 0 ? -1 : 1;
            int i = target;
            while (i >= 1 && i < rows.Count && !rows[i].CanFocus) i += step;
            if (i < 1 || i >= rows.Count)
            {
                i = target;
                while (i >= 1 && i < rows.Count && !rows[i].CanFocus) i -= step;
            }
            if (i >= 1 && i < rows.Count) FocusRow(i);
        }

        internal void OnRowClicked(Row row, bool activate)
        {
            int index = rows.IndexOf(row);
            if (index < 0) return;
            FocusRow(index);
            if (activate && row.Activate != null) row.Activate();
        }

        private Point lastMouse = new Point(double.NaN, double.NaN);

        internal void OnRowHover(Row row, MouseEventArgs e)
        {
            var position = e.GetPosition(this);
            bool moved = !double.IsNaN(lastMouse.X) &&
                (Math.Abs(position.X - lastMouse.X) > 2 || Math.Abs(position.Y - lastMouse.Y) > 2);
            lastMouse = position;
            if (!moved) return;
            int index = rows.IndexOf(row);
            if (index > 0 && index != focusIndex) FocusRow(index);
        }

        private void RefreshValues()
        {
            if (statusText != null) statusText.Text = StatusLine(false);
            foreach (var row in rows) row.Refresh();
        }

        private string StatusLine(bool detailed)
        {
            var service = plugin.Service;
            if (totalGames < 0 || DateTime.Now - lastCountTime > TimeSpan.FromSeconds(10))
            {
                var include = S.IncludeHiddenGames;
                try { totalGames = plugin.PlayniteApi.Database.Games.Count(g => include || !g.Hidden); } catch { totalGames = 0; }
                cacheBytes = -1;
                lastCountTime = DateTime.Now;
            }
            int ready = service.CountOwnVideos();
            int queued = service.QueuedCount;
            int running = service.RunningCount;
            string line = string.Format(Inv, "{0} of {1} ready", ready, totalGames);
            if (running > 0 || queued > 0) line += string.Format(Inv, " · building {0}, {1} queued", running, queued);
            else if (service.ResolveFfmpeg() == null) line += " · ffmpeg missing";
            if (detailed)
            {
                if (cacheBytes < 0) cacheBytes = service.GetCacheSizeBytes();
                line += string.Format(Inv, " · {0:0.0} GB on disk", cacheBytes / 1024.0 / 1024.0 / 1024.0);
            }
            return line;
        }

        // ------------------------------------------------------------------ input

        private static PropertyInfo controllerButtonProperty;

        /// <summary>
        /// Playnite turns D-pad/stick into arrow keys and A into Enter, but B, LB, RB, X, Y only arrive as
        /// its own GameControllerInputEventArgs (a KeyEventArgs with Key.None) carrying the button.
        /// </summary>
        private static string ControllerButton(KeyEventArgs e)
        {
            if (e.Key != Key.None) return null;
            var type = e.GetType();
            if (type.Name != "GameControllerInputEventArgs") return null;
            if (controllerButtonProperty == null || controllerButtonProperty.DeclaringType != type)
            {
                controllerButtonProperty = type.GetProperty("Button");
            }
            var value = controllerButtonProperty == null ? null : controllerButtonProperty.GetValue(e, null);
            return value == null ? null : value.ToString();
        }

        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            // Playnite swallows Alt+F4 in its child windows; treat it as "close this screen".
            if (fullscreen && e.Key == Key.System && e.SystemKey == Key.F4)
            {
                GoBack();
                e.Handled = true;
                return;
            }

            if (browser != null)
            {
                if (HandleBrowserKey(e)) e.Handled = true;
                return;
            }

            var button = ControllerButton(e);
            if (button != null)
            {
                switch (button)
                {
                    case "B":
                        if (fullscreen) GoBack();
                        e.Handled = true;
                        break;
                    case "LeftShoulder":
                        ShowSection(sectionIndex - 1, focusIndex > 0);
                        e.Handled = true;
                        break;
                    case "RightShoulder":
                        ShowSection(sectionIndex + 1, focusIndex > 0);
                        e.Handled = true;
                        break;
                }
                // D-pad, sticks, A, triggers also arrive as real keys below; ignore their controller copy.
                return;
            }

            var current = focusIndex >= 0 && focusIndex < rows.Count ? rows[focusIndex] : null;
            switch (e.Key)
            {
                case Key.Up: Move(-1); break;
                case Key.Down: Move(1); break;
                case Key.Left: if (current != null && current.Adjust != null && !current.IsDimmedNow) current.Adjust(-1); break;
                case Key.Right: if (current != null && current.Adjust != null && !current.IsDimmedNow) current.Adjust(1); break;
                case Key.Enter:
                case Key.Space:
                    if (current != null && current.Activate != null && !current.IsDimmedNow) current.Activate();
                    break;
                case Key.PageUp: ShowSection(sectionIndex - 1, focusIndex > 0); break;
                case Key.PageDown: ShowSection(sectionIndex + 1, focusIndex > 0); break;
                case Key.Home: FocusRow(0); break;
                case Key.End: FocusRow(rows.Count - 1); break;
                case Key.Escape:
                case Key.Back:
                    if (!fullscreen) return; // desktop dialog handles Esc itself
                    GoBack();
                    break;
                case Key.Tab:
                    Move(Keyboard.Modifiers == ModifierKeys.Shift ? -1 : 1);
                    break;
                default:
                    return;
            }
            e.Handled = true;
        }

        private bool HandleBrowserKey(KeyEventArgs e)
        {
            var button = ControllerButton(e);
            if (button != null)
            {
                switch (button)
                {
                    case "B": CloseBrowser(null); return true;
                    case "Y": TypePath(); return true;
                    case "LeftShoulder": GoUp(); return true;
                    case "RightShoulder": return true;
                }
                return false; // D-pad, A, triggers also arrive as real keys
            }

            var current = focusIndex > 0 && focusIndex < rows.Count ? rows[focusIndex] : null;
            switch (e.Key)
            {
                case Key.Up: Move(-1); break;
                case Key.Down: Move(1); break;
                case Key.Left:
                case Key.Back:
                    GoUp();
                    break;
                case Key.Right:
                    if (current != null && current.OpensFolder) current.Activate();
                    break;
                case Key.Enter:
                case Key.Space:
                    // A held key must not open folder after folder.
                    if (!e.IsRepeat && current != null && current.Activate != null) current.Activate();
                    break;
                case Key.PageUp: MoveBy(-8); break;
                case Key.PageDown: MoveBy(8); break;
                case Key.Home: FocusRow(1); break;
                case Key.End: MoveBy(rows.Count); break;
                case Key.Escape: CloseBrowser(null); break;
                case Key.F2: TypePath(); break;
                case Key.Tab: Move(Keyboard.Modifiers == ModifierKeys.Shift ? -1 : 1); break;
                default: return false;
            }
            return true;
        }

        private void GoBack()
        {
            FlushSave();
            if (close != null) close();
        }

        // ================================================================== row

        internal class Row : Border
        {
            private readonly SettingsScreen screen;
            private readonly Func<bool> dimmed;
            private TextBlock labelText, descriptionText, valueText, leftArrow, rightArrow;
            private Border toggleTrack;
            private Ellipse toggleKnob;
            private TranslateTransform knobShift;
            private Border accentBar;
            private DispatcherTimer armTimer;
            private string flashText;
            private DateTime flashUntil;

            public bool IsToggle, HasArrows, IsAction, IsInfo, IsStatus, IsTabStrip;
            public bool OpensFolder;   // browser: Right opens it, like A
            public string Key;         // browser: full path, to restore the selection
            private TextBlock iconText;
            public bool Armed { get; private set; }
            public Func<bool> GetToggle;
            public Func<string> ReadValue;
            public Func<Brush> ValueBrush;
            public Action<int> Adjust;
            public Action Activate;

            public bool CanFocus { get { return IsTabStrip || !IsInfo; } }
            public bool IsDimmedNow { get { return dimmed != null && dimmed(); } }

            public Row(SettingsScreen screen, string label, string description, Func<bool> dimmed)
            {
                this.screen = screen;
                this.dimmed = dimmed;
                Tag = label;
                if (label == null) return; // tab strip: no visuals of its own

                Focusable = true;
                FocusVisualStyle = null;
                CornerRadius = new CornerRadius(screen.Px(14));
                Padding = new Thickness(screen.Px(26), screen.Px(16), screen.Px(22), screen.Px(16));
                Margin = new Thickness(0, 0, 0, screen.Px(4));
                Background = Brushes.Transparent;
                BorderThickness = new Thickness(screen.Px(2));
                BorderBrush = Brushes.Transparent;
                Loaded += (s, e) => Refresh();
                Build(label, description);

                // Kind flags are set after construction, so check them when the event fires.
                // Hover only moves focus when the mouse really moves: WPF also raises mouse events when
                // content slides under a resting pointer, which would steal focus from the controller.
                MouseMove += (s, e) => { if (!IsInfo) screen.OnRowHover(this, e); };
                MouseLeftButtonUp += (s, e) =>
                {
                    if (IsInfo) return;
                    screen.OnRowClicked(this, !HasArrows);
                    e.Handled = true;
                };
            }

            private void Build(string label, string description)
            {
                var grid = new Grid();
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                accentBar = new Border { Width = screen.Px(4), CornerRadius = new CornerRadius(2), Background = Brushes.Transparent, Margin = new Thickness(-screen.Px(14), 0, screen.Px(10), 0) };
                grid.Children.Add(accentBar);

                iconText = new TextBlock
                {
                    FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                    FontSize = screen.Px(26),
                    Foreground = DimTextBrush,
                    VerticalAlignment = VerticalAlignment.Center,
                    Width = screen.Px(44),
                    Visibility = Visibility.Collapsed
                };
                Grid.SetColumn(iconText, 1);
                grid.Children.Add(iconText);

                var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                labelText = new TextBlock { Text = label, FontSize = screen.Px(24), Foreground = TextBrush, TextWrapping = TextWrapping.Wrap };
                texts.Children.Add(labelText);
                if (!string.IsNullOrEmpty(description))
                {
                    descriptionText = new TextBlock { Text = description, FontSize = screen.Px(17), Foreground = DimTextBrush, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, screen.Px(3), screen.Px(30), 0) };
                    texts.Children.Add(descriptionText);
                }
                Grid.SetColumn(texts, 2);
                grid.Children.Add(texts);

                var value = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
                Grid.SetColumn(value, 3);
                grid.Children.Add(value);
                Child = grid;
                // Value visuals are created lazily in Refresh() once the kind flags are set.
                valueHost = value;
            }

            private StackPanel valueHost;
            private bool built;

            public void SetIcon(string glyph)
            {
                if (iconText == null) return;
                iconText.Text = glyph;
                iconText.Visibility = string.IsNullOrEmpty(glyph) ? Visibility.Collapsed : Visibility.Visible;
            }

            private void EnsureValueVisuals()
            {
                if (built || valueHost == null) return;
                built = true;
                if (!IsInfo) Cursor = Cursors.Hand;
                if (IsInfo && !IsStatus)
                {
                    labelText.Foreground = DimTextBrush;
                    labelText.FontSize = screen.Px(18);
                    labelText.FontStyle = FontStyles.Italic;
                    Padding = new Thickness(screen.Px(26), screen.Px(10), screen.Px(22), screen.Px(10));
                    return;
                }
                if (IsToggle)
                {
                    knobShift = new TranslateTransform();
                    toggleKnob = new Ellipse { Width = screen.Px(26), Height = screen.Px(26), Fill = Brushes.White, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(screen.Px(4), 0, 0, 0), RenderTransform = knobShift };
                    toggleTrack = new Border
                    {
                        Width = screen.Px(64),
                        Height = screen.Px(34),
                        CornerRadius = new CornerRadius(screen.Px(17)),
                        Child = toggleKnob
                    };
                    valueText = new TextBlock { FontSize = screen.Px(20), Foreground = DimTextBrush, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, screen.Px(14), 0), MinWidth = screen.Px(36), TextAlignment = TextAlignment.Right };
                    valueHost.Children.Add(valueText);
                    valueHost.Children.Add(toggleTrack);
                    return;
                }

                valueText = new TextBlock { FontSize = screen.Px(22), Foreground = TextBrush, VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Center };
                if (HasArrows)
                {
                    leftArrow = Arrow("‹", -1);
                    rightArrow = Arrow("›", 1);
                    valueText.MinWidth = screen.Px(250);
                    valueHost.Children.Add(leftArrow);
                    valueHost.Children.Add(valueText);
                    valueHost.Children.Add(rightArrow);
                }
                else if (IsAction)
                {
                    valueText.TextAlignment = TextAlignment.Right;
                    valueText.MaxWidth = screen.Px(560);
                    valueText.TextTrimming = TextTrimming.CharacterEllipsis;
                    valueHost.Children.Add(valueText);
                    valueHost.Children.Add(new TextBlock { Text = "›", FontSize = screen.Px(30), Foreground = DimTextBrush, Margin = new Thickness(screen.Px(14), -screen.Px(4), 0, 0), VerticalAlignment = VerticalAlignment.Center });
                }
                else
                {
                    // status row
                    valueText.FontSize = screen.Px(20);
                    valueText.Foreground = DimTextBrush;
                    valueHost.Children.Add(valueText);
                }
            }

            private TextBlock Arrow(string glyph, int dir)
            {
                var arrow = new TextBlock
                {
                    Text = glyph,
                    FontSize = screen.Px(34),
                    Foreground = DimTextBrush,
                    Padding = new Thickness(screen.Px(14), 0, screen.Px(14), screen.Px(4)),
                    VerticalAlignment = VerticalAlignment.Center,
                    Background = Brushes.Transparent,
                    Cursor = Cursors.Hand
                };
                arrow.MouseLeftButtonUp += (s, e) =>
                {
                    screen.OnRowClicked(this, false);
                    if (Adjust != null && !IsDimmedNow) Adjust(dir);
                    e.Handled = true;
                };
                return arrow;
            }

            public void Refresh()
            {
                if (IsTabStrip || valueHost == null) return;
                EnsureValueVisuals();
                bool dim = IsDimmedNow;
                Opacity = dim ? 0.42 : 1.0;

                if (IsToggle && GetToggle != null)
                {
                    bool on = GetToggle();
                    valueText.Text = on ? "On" : "Off";
                    toggleTrack.Background = on ? AccentBrush : FaintBrush;
                    // Set state directly: WPF animations don't tick reliably in Playnite's translucent overlay window.
                    knobShift.X = on ? screen.Px(30) : 0;
                    valueText.Foreground = on ? TextBrush : DimTextBrush;
                    return;
                }
                if (valueText == null) return;
                if (flashText != null && DateTime.Now < flashUntil)
                {
                    valueText.Text = flashText;
                    valueText.Foreground = Armed ? DangerBrush : OkBrush;
                    return;
                }
                flashText = null;
                valueText.Text = ReadValue != null ? ReadValue() : string.Empty;
                valueText.Foreground = ValueBrush != null ? ValueBrush() : (IsStatus ? DimTextBrush : TextBrush);
            }

            public void SetFocused(bool focused)
            {
                if (IsTabStrip || valueHost == null) return;
                Background = focused ? FocusBrush : Brushes.Transparent;
                BorderBrush = focused ? FocusRingBrush : Brushes.Transparent;
                accentBar.Background = focused ? AccentBrush : Brushes.Transparent;
                if (iconText != null) iconText.Foreground = focused ? TextBrush : DimTextBrush;
                if (leftArrow != null) leftArrow.Foreground = focused ? TextBrush : DimTextBrush;
                if (rightArrow != null) rightArrow.Foreground = focused ? TextBrush : DimTextBrush;
            }

            /// <summary>Short visual bump when a value can't go further.</summary>
            public void Nudge(int dir)
            {
                // At the end of the range: dim the arrow on that side for a moment.
                var arrow = dir < 0 ? leftArrow : rightArrow;
                if (arrow == null) return;
                arrow.Foreground = FaintBrush;
                var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
                t.Tick += (s, e) => { t.Stop(); arrow.Foreground = TextBrush; };
                t.Start();
            }

            public void Arm(string message)
            {
                Armed = true;
                flashText = message;
                flashUntil = DateTime.Now.AddSeconds(4);
                Refresh();
                if (armTimer == null)
                {
                    armTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
                    armTimer.Tick += (s, e) => Disarm();
                }
                armTimer.Stop();
                armTimer.Start();
            }

            public void Disarm()
            {
                if (armTimer != null) armTimer.Stop();
                if (!Armed) return;
                Armed = false;
                flashText = null;
                Refresh();
            }

            public void Flash(string message)
            {
                flashText = message;
                flashUntil = DateTime.Now.AddSeconds(2);
                Refresh();
            }
        }
    }
}
