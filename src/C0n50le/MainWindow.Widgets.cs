using System.Globalization;
using C0n50le.Core.Audio;
using C0n50le.Core.Localization;
using C0n50le.Core.Widgets;
using C0n50le.Services;
using C0n50le.Ui;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace C0n50le;

/// <summary>The home widgets on the right of the top shelf: weather, news and a gallery, each from a source set in Settings.</summary>
public sealed partial class MainWindow
{
    private static readonly HttpClient WidgetHttp = CreateWidgetClient();
    private static readonly TimeSpan FeedRefresh = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan GalleryInterval = TimeSpan.FromSeconds(12);

    private DispatcherQueueTimer? _feedTimer, _galleryTimer;
    private CancellationTokenSource? _widgetRequest;
    private Gallery _gallery = new([]);
    private string? _galleryLoaded;
    private int _galleryRequest;

    private static HttpClient CreateWidgetClient()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("c0n50le/" + Updater.CurrentVersion);
        return http;
    }

    private string GalleryFolder =>
        _prefs.GalleryFolder.Length > 0 ? _prefs.GalleryFolder : Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);

    private void InitializeWidgets()
    {
        _feedTimer = DispatcherQueue.CreateTimer();
        _feedTimer.Interval = FeedRefresh;
        _feedTimer.Tick += (_, _) => _ = RefreshFeedsAsync(skeleton: false);
        _galleryTimer = DispatcherQueue.CreateTimer();
        _galleryTimer.Interval = GalleryInterval;
        // The folder is watched: a new picture (a screenshot just taken) is read at the next tick.
        _galleryTimer.Tick += (_, _) =>
        {
            if (_galleryDirty) { _galleryDirty = false; _ = LoadGalleryAsync(); }
            else ShowNextPicture();
        };
        ElementCompositionPreview.GetElementVisual(GalleryGrid).Opacity = 0;
        // ApplyTexts, right after, shows them and fetches the first time.
    }

    /// <summary>Shows or hides the widgets and, after a change of source, fetches them again.</summary>
    private void ApplyWidgets(bool reload)
    {
        if (_feedTimer is null || _galleryTimer is null) return;
        var show = _prefs.ShowWidgets && (_prefs.ShowWeather || _prefs.ShowBatteries || _prefs.ShowNews || _prefs.ShowGallery);
        WidgetColumn.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        WeatherWidget.Visibility = _prefs.ShowWeather ? Visibility.Visible : Visibility.Collapsed;
        BatteryWidget.Visibility = _prefs.ShowBatteries ? Visibility.Visible : Visibility.Collapsed;
        SmallWidgets.Visibility = _prefs.ShowWeather || _prefs.ShowBatteries ? Visibility.Visible : Visibility.Collapsed;
        // One of the two alone takes the whole row.
        Grid.SetColumnSpan(WeatherWidget, _prefs.ShowBatteries ? 1 : 2);
        Grid.SetColumn(BatteryWidget, _prefs.ShowWeather ? 1 : 0);
        Grid.SetColumnSpan(BatteryWidget, _prefs.ShowWeather ? 1 : 2);
        NewsWidget.Visibility = _prefs.ShowNews ? Visibility.Visible : Visibility.Collapsed;
        GalleryWidget.Visibility = _prefs.ShowGallery ? Visibility.Visible : Visibility.Collapsed;
        if (show && _prefs.ShowBatteries) StartBatteries();
        else _batteryTimer?.Stop();
        if (!show)
        {
            _feedTimer.Stop();
            _galleryTimer.Stop();
            _widgetRequest?.Cancel();
            return;
        }
        if (reload || !_feedTimer.IsRunning) _ = RefreshFeedsAsync(skeleton: reload);
        _feedTimer.Start();
        if (_prefs.ShowGallery && (reload || _galleryLoaded != GalleryFolder)) _ = LoadGalleryAsync();
        _galleryTimer.Start();
    }

    private async Task RefreshFeedsAsync(bool skeleton)
    {
        _widgetRequest?.Cancel();
        var request = _widgetRequest = new CancellationTokenSource();
        // While a source loads the widget keeps its shape, as a softly pulsing skeleton, instead of an empty panel.
        if (_prefs.ShowWeather && _prefs.WeatherCity.Length > 0 && (skeleton || WeatherWidget.Content is null))
            WeatherWidget.Content = WeatherSkeleton();
        if (_prefs.ShowNews && (skeleton || NewsWidget.Content is null)) NewsWidget.Content = NewsSkeleton();
        var work = new List<Task>();
        if (_prefs.ShowWeather) work.Add(RefreshWeatherAsync(request.Token));
        if (_prefs.ShowNews) work.Add(RefreshNewsAsync(request.Token));
        await Task.WhenAll(work);
    }

    // ───────── Skeletons ─────────

    private static Border Bone(double width, double height, double radius = 8) => new()
    {
        Width = width, Height = height, CornerRadius = new CornerRadius(radius), HorizontalAlignment = HorizontalAlignment.Left,
        Background = ThemeManager.Brush("GlyphCircleBrush")
    };

    private static FrameworkElement Pulse(FrameworkElement element)
    {
        element.Loaded += (_, _) => StartPulse(element);
        element.Unloaded += (_, _) => StopPulse(element);
        return element;
    }

    private static void StartPulse(UIElement element)
    {
        if (!Motion.Enabled(Motion.Reduce)) return;
        var visual = ElementCompositionPreview.GetElementVisual(element);
        var pulse = visual.Compositor.CreateScalarKeyFrameAnimation();
        pulse.InsertKeyFrame(0, 1f);
        pulse.InsertKeyFrame(0.5f, 0.45f);
        pulse.InsertKeyFrame(1, 1f);
        pulse.Duration = TimeSpan.FromMilliseconds(1400);
        pulse.IterationBehavior = Microsoft.UI.Composition.AnimationIterationBehavior.Forever;
        visual.StartAnimation("Opacity", pulse);
    }

    private static void StopPulse(UIElement element)
    {
        var visual = ElementCompositionPreview.GetElementVisual(element);
        visual.StopAnimation("Opacity");
        visual.Opacity = 1;
    }

    private void HideGallerySkeleton()
    {
        StopPulse(GallerySkeleton);
        GallerySkeleton.Visibility = Visibility.Collapsed;
    }

    private static FrameworkElement WeatherSkeleton()
    {
        var panel = new StackPanel { Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
        var top = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        top.Children.Add(new Border { Width = 36, Height = 36, CornerRadius = new CornerRadius(18), Background = ThemeManager.Brush("GlyphCircleBrush") });
        top.Children.Add(Bone(70, 36, 10));
        panel.Children.Add(top);
        panel.Children.Add(Bone(120, 16));
        panel.Children.Add(Bone(90, 12));
        return Pulse(panel);
    }
    private static FrameworkElement NewsSkeleton()
    {
        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(Bone(140, 14, 7));
        foreach (var width in new[] { 380.0, 330.0, 360.0 })
        {
            var item = new StackPanel { Spacing = 7 };
            item.Children.Add(Bone(width, 18));
            item.Children.Add(Bone(width * 0.6, 18));
            panel.Children.Add(item);
        }
        return Pulse(panel);
    }

    // ───────── Weather ─────────

    private async Task RefreshWeatherAsync(CancellationToken token)
    {
        var city = _prefs.WeatherCity;
        if (city.Length == 0)
        {
            WeatherWidget.Content = WidgetMessage("WidgetWeather", Strings.Get("WeatherSetCity"));
            return;
        }
        try
        {
            var report = await new WeatherClient(WidgetHttp).GetAsync(city, _prefs.WeatherFahrenheit, Strings.Language, token);
            if (token.IsCancellationRequested) return;
            WeatherWidget.Content = report is null
                ? WidgetMessage("WidgetWeather", Strings.Format("CityNotFound", city))
                : WeatherView(report);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            AppLog.Write($"Meteo: {ex.Message}");
            WeatherWidget.Content = WidgetMessage("WidgetWeather", Strings.Get("WeatherUnavailable"));
        }
    }

    /// <summary>The weather, small: the sky and the temperature, then the place and the day's range.</summary>
    private FrameworkElement WeatherView(WeatherReport report)
    {
        var panel = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        var top = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        top.Children.Add(new TextBlock
        {
            Text = WeatherEmoji(report.Kind, report.IsDay), FontSize = 34, FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Segoe UI Emoji"),
            VerticalAlignment = VerticalAlignment.Center
        });
        top.Children.Add(new TextBlock
        {
            Text = Degrees(report.Temperature) + "°", FontSize = 44, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center,
            Foreground = ThemeManager.Brush("TextBrush")
        });
        panel.Children.Add(top);
        panel.Children.Add(new TextBlock
        {
            Text = report.Place, FontSize = 19, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = ThemeManager.Brush("TextBrush")
        });
        panel.Children.Add(new TextBlock
        {
            Text = Strings.Format("WeatherRange", Degrees(report.Low), Degrees(report.High)), FontSize = 16, FontWeight = FontWeights.Medium,
            TextTrimming = TextTrimming.CharacterEllipsis, Foreground = ThemeManager.Brush("TextSecondaryBrush")
        });
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(panel,
            $"{report.Place}, {Strings.Get("Weather_" + report.Kind)}, {Degrees(report.Temperature)}°");
        return panel;
    }

    // ───────── Batteries ─────────

    private DispatcherQueueTimer? _batteryTimer;

    /// <summary>Reads the devices' charge now and then every minute while the widget is shown.</summary>
    private void StartBatteries()
    {
        if (_batteryTimer is null)
        {
            _batteryTimer = DispatcherQueue.CreateTimer();
            _batteryTimer.Interval = TimeSpan.FromMinutes(1);
            _batteryTimer.Tick += (_, _) => _ = RefreshBatteriesAsync();
        }
        if (BatteryWidget.Content is null) BatteryWidget.Content = WidgetMessage("WidgetBatteries", Strings.Get("BatteriesLooking"));
        _ = RefreshBatteriesAsync();
        _batteryTimer.Start();
    }

    private async Task RefreshBatteriesAsync()
    {
        if (!_prefs.ShowWidgets || !_prefs.ShowBatteries) { _batteryTimer?.Stop(); return; }
        var devices = await DeviceBatteries.ReadAsync();
        if (_exiting) return;
        BatteryWidget.Content = BatteryView(devices);
    }

    private static string DeviceGlyph(DeviceKind kind) => kind switch
    {
        DeviceKind.Controller => "",
        DeviceKind.Mouse => "",
        DeviceKind.Keyboard => "",
        DeviceKind.Headset => "",
        _ => ""
    };

    /// <summary>
    /// Up to three devices, each with its name, a small bar and the percentage (red under 20%), or "connected" when it
    /// tells no charge. With no controller connected, the first row says so, with the controller's icon.
    /// </summary>
    private static FrameworkElement BatteryView(IReadOnlyList<DeviceBattery> devices)
    {
        var rows = devices.Count;
        if (!devices.Any(device => device.IsController)) rows++;
        var panel = new StackPanel { Spacing = rows > 2 ? 6 : 12, VerticalAlignment = VerticalAlignment.Center };
        if (!devices.Any(device => device.IsController))
        {
            // Alone, the controller's icon is large; above other devices it is one row like theirs.
            var alone = devices.Count == 0;
            var none = new Grid { ColumnSpacing = 8, RowSpacing = 8 };
            none.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            none.ColumnDefinitions.Add(new ColumnDefinition());
            none.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            none.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            none.Children.Add(new FontIcon
            {
                Glyph = "", FontSize = alone ? 32 : 18, HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center, Foreground = ThemeManager.Brush("TextSecondaryBrush")
            });
            var noneText = new TextBlock
            {
                Text = Strings.Get("BatteriesNoController"), FontSize = alone ? 18 : 16, FontWeight = FontWeights.Medium, TextWrapping = TextWrapping.Wrap,
                MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
                Foreground = ThemeManager.Brush("TextSecondaryBrush")
            };
            // Alone: the icon on top and the text under it across the whole width. Otherwise one row.
            Grid.SetRow(noneText, alone ? 1 : 0);
            Grid.SetColumn(noneText, alone ? 0 : 1);
            Grid.SetColumnSpan(noneText, alone ? 2 : 1);
            none.Children.Add(noneText);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(none, Strings.Get("BatteriesNoController"));
            panel.Children.Add(none);
        }
        foreach (var device in devices.Take(devices.Any(device => device.IsController) ? 3 : 2))
        {
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(new FontIcon
            {
                Glyph = DeviceGlyph(device.Kind), FontSize = 18, VerticalAlignment = VerticalAlignment.Center,
                Foreground = ThemeManager.Brush("TextSecondaryBrush")
            });
            var name = new TextBlock
            {
                Text = device.Name, FontSize = 16, FontWeight = FontWeights.Medium, TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center, Foreground = ThemeManager.Brush("TextBrush")
            };
            Grid.SetColumn(name, 1);
            row.Children.Add(name);
            if (device.Percent is not { } percent)
            {
                // Connected, but it tells nobody its charge (a DualSense over Bluetooth, for one).
                var connected = new TextBlock
                {
                    Text = Strings.Get("BatteryConnected"), FontSize = 16, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center,
                    Foreground = ThemeManager.Brush("TextSecondaryBrush")
                };
                Grid.SetColumn(connected, 2);
                row.Children.Add(connected);
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(row, $"{device.Name}, {Strings.Get("BatteryConnected")}");
                panel.Children.Add(row);
                continue;
            }
            var low = percent < 20;
            var gauge = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
            gauge.Children.Add(new Grid
            {
                Width = 34, Height = 12, CornerRadius = new CornerRadius(6), VerticalAlignment = VerticalAlignment.Center,
                Background = ThemeManager.Brush("GlyphCircleBrush"),
                Children =
                {
                    new Border
                    {
                        Width = Math.Max(4, 34 * percent / 100.0), HorizontalAlignment = HorizontalAlignment.Left, CornerRadius = new CornerRadius(6),
                        Background = low ? new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0xFF, 0x45, 0x3A)) : ThemeManager.Brush("TextBrush")
                    }
                }
            });
            gauge.Children.Add(new TextBlock
            {
                Text = percent + "%", FontSize = 16, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center,
                Foreground = ThemeManager.Brush("TextSecondaryBrush")
            });
            Grid.SetColumn(gauge, 2);
            row.Children.Add(gauge);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(row, $"{device.Name} {device.Percent}%");
            panel.Children.Add(row);
        }
        return panel;
    }
    private static string Degrees(double value) => Math.Round(value).ToString("0", CultureInfo.CurrentCulture);

    private static string WeatherEmoji(WeatherKind kind, bool day) => kind switch
    {
        WeatherKind.Clear => day ? "☀️" : "🌙",
        WeatherKind.PartlyCloudy => day ? "⛅" : "☁️",
        WeatherKind.Cloudy => "☁️",
        WeatherKind.Fog => "🌫️",
        WeatherKind.Drizzle => "🌦️",
        WeatherKind.Rain => "🌧️",
        WeatherKind.Snow => "❄️",
        WeatherKind.Showers => "🌦️",
        WeatherKind.Thunderstorm => "⛈️",
        _ => "☁️"
    };

    // ───────── News ─────────

    private async Task RefreshNewsAsync(CancellationToken token)
    {
        try
        {
            var feed = await News.GetAsync(WidgetHttp, News.Resolve(_prefs.NewsFeed, Strings.Language), 3, token);
            if (token.IsCancellationRequested) return;
            NewsWidget.Content = feed.Items.Count == 0 ? WidgetMessage("WidgetNews", Strings.Get("NewsUnavailable")) : NewsView(feed);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            AppLog.Write($"Notizie: {ex.Message}");
            NewsWidget.Content = WidgetMessage("WidgetNews", Strings.Get("NewsUnavailable"));
        }
    }

    private static FrameworkElement NewsView(NewsFeed feed)
    {
        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(WidgetHeader(feed.Source.Length > 0 ? $"{Strings.Get("WidgetNews")} · {feed.Source}" : Strings.Get("WidgetNews")));
        foreach (var item in feed.Items)
            panel.Children.Add(new TextBlock
            {
                Text = item.Title, FontSize = 21, FontWeight = FontWeights.Medium, LineHeight = 27,
                LineStackingStrategy = LineStackingStrategy.BlockLineHeight, TextWrapping = TextWrapping.Wrap, MaxLines = 2,
                TextTrimming = TextTrimming.CharacterEllipsis, Foreground = ThemeManager.Brush("TextBrush")
            });
        return panel;
    }

    // ───────── Gallery ─────────

    private readonly List<FileSystemWatcher> _galleryWatchers = [];
    private volatile bool _galleryDirty;
    private IReadOnlyList<string> _galleryShown = [];

    /// <summary>The folders the gallery reads: the chosen pictures folder and the screen recordings.</summary>
    private string[] GalleryFolders => [GalleryFolder, RecordingsFolder];

    private void WatchGallery(string[] folders)
    {
        var wanted = folders.Where(Directory.Exists).Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (wanted.SequenceEqual(_galleryWatchers.Select(watcher => watcher.Path), StringComparer.OrdinalIgnoreCase)) return;
        foreach (var old in _galleryWatchers) old.Dispose();
        _galleryWatchers.Clear();
        foreach (var folder in wanted)
        {
            try
            {
                var watcher = new FileSystemWatcher(folder)
                {
                    IncludeSubdirectories = true, NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.DirectoryName
                };
                FileSystemEventHandler changed = (_, args) => { if (Gallery.Extensions.Contains(Path.GetExtension(args.FullPath))) _galleryDirty = true; };
                watcher.Created += changed;
                watcher.Deleted += changed;
                watcher.Changed += changed;
                watcher.Renamed += (_, _) => _galleryDirty = true;
                watcher.EnableRaisingEvents = true;
                _galleryWatchers.Add(watcher);
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
            {
                AppLog.Write($"Galleria: impossibile osservare {folder}: {ex.Message}");
            }
        }
    }

    private async Task LoadGalleryAsync()
    {
        var folders = GalleryFolders;
        var folder = GalleryFolder;
        _galleryLoaded = folder;
        WatchGallery(folders);
        GalleryMessage.Text = "";
        if (GalleryGrid.Children.Count == 0)
        {
            GallerySkeleton.Visibility = Visibility.Visible;
            StartPulse(GallerySkeleton);
        }
        _gallery = await Task.Run(() => Gallery.Load(folders));
        if (_galleryLoaded != folder) return;
        GalleryMessage.Text = _gallery.Count == 0 ? Strings.Get("GalleryEmpty") : "";
        GalleryOpen.IsEnabled = _gallery.Count > 0;
        AutomationProperties.SetName(GalleryOpen, Strings.Get("ShowGallery"));
        if (_gallery.Count == 0)
        {
            HideGallerySkeleton();
            GalleryGrid.Children.Clear();
            _galleryShown = [];
        }
        ShowNextPicture();
    }

    /// <summary>
    /// Shows the newest screenshots and videos, up to four, laid out by how many there are; the set fades in once they
    /// have opened. It changes only when the folders do.
    /// </summary>
    private void ShowNextPicture()
    {
        if (!_prefs.ShowWidgets || !_prefs.ShowGallery || !AppWindow.IsVisible || HomePage.Visibility != Visibility.Visible || ViewerOpen) return;
        var batch = _gallery.Newest();
        if (batch.Count == 0 || (batch.SequenceEqual(_galleryShown) && GalleryGrid.Children.Count > 0)) return;
        _galleryShown = batch;
        var request = ++_galleryRequest;
        var cells = Gallery.Layout(batch.Count);
        var scale = Math.Max(1, Root.XamlRoot?.RasterizationScale ?? 1);
        var tiles = new List<FrameworkElement>();
        var pending = batch.Count;
        void Opened()
        {
            if (--pending > 0 || request != _galleryRequest) return;
            HideGallerySkeleton();
            Motion.Fade(GalleryGrid, 1, 500, _prefs.ReduceMotion);
        }
        for (var index = 0; index < batch.Count; index++)
        {
            var cell = cells[index];
            var width = (int)Math.Ceiling((cell.ColumnSpan == 2 ? 460 : 230) * scale);
            tiles.Add(GalleryTile(batch[index], cell, batch.Count == 1 ? 22 : 14, width, Opened));
        }
        // The old set fades out first, so the widget never shows half of each.
        Motion.Fade(GalleryGrid, 0, 250, _prefs.ReduceMotion);
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, async () =>
        {
            if (!_prefs.ReduceMotion) await Task.Delay(260);
            if (request != _galleryRequest) return;
            GalleryGrid.Children.Clear();
            foreach (var tile in tiles) GalleryGrid.Children.Add(tile);
        });
    }

    /// <summary>One picture of the widget (not focusable: the widget is). A video shows its frame and a play sign.</summary>
    private FrameworkElement GalleryTile(string path, GalleryCell cell, double corner, int width, Action opened)
    {
        var brush = new ImageBrush { Stretch = Stretch.UniformToFill };
        var tile = new Grid { CornerRadius = new CornerRadius(corner), Background = ThemeManager.Brush("GlyphCircleBrush") };
        tile.Children.Add(new Border { CornerRadius = new CornerRadius(corner), Background = brush });
        Grid.SetRow(tile, cell.Row);
        Grid.SetColumn(tile, cell.Column);
        Grid.SetRowSpan(tile, cell.RowSpan);
        Grid.SetColumnSpan(tile, cell.ColumnSpan);
        if (Gallery.IsVideo(path))
        {
            tile.Children.Add(new Border
            {
                Width = 52, Height = 52, CornerRadius = new CornerRadius(26), Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x99, 0, 0, 0)),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                Child = new FontIcon { Glyph = "\uE768", FontSize = 22, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White), Margin = new Thickness(3, 0, 0, 0) }
            });
            _ = LoadVideoFrameAsync(path, brush, opened);
            return tile;
        }
        try
        {
            var picture = new BitmapImage { DecodePixelWidth = width, UriSource = new Uri(path) };
            picture.ImageOpened += (_, _) => opened();
            picture.ImageFailed += (_, args) => { AppLog.Write($"Galleria: {args.ErrorMessage}"); opened(); };
            brush.ImageSource = picture;
        }
        catch (Exception ex) when (ex is UriFormatException or ArgumentException) { opened(); }
        return tile;
    }

    /// <summary>A video's frame for its tile, from the Windows thumbnail cache.</summary>
    private static async Task LoadVideoFrameAsync(string path, ImageBrush brush, Action opened)
    {
        try
        {
            var file = await Windows.Storage.StorageFile.GetFileFromPathAsync(path);
            using var thumbnail = await file.GetThumbnailAsync(Windows.Storage.FileProperties.ThumbnailMode.VideosView, 480);
            if (thumbnail is not null)
            {
                var picture = new BitmapImage();
                await picture.SetSourceAsync(thumbnail);
                brush.ImageSource = picture;
            }
        }
        catch (Exception ex) { AppLog.Write($"Galleria: anteprima video: {ex.Message}"); }
        finally { opened(); }
    }

    private void OnGalleryOpen(object sender, RoutedEventArgs args)
    {
        Sounds.Play(UiSound.Open);
        OpenGalleryViewer(_gallery.At(0));
    }

    // ───────── Gallery viewer ─────────

    private int _viewerIndex;

    private bool ViewerOpen => GalleryViewer.Visibility == Visibility.Visible;

    /// <summary>Every screenshot and video, one at a time over the whole screen, from the newest.</summary>
    private void OpenGalleryViewer(string? path)
    {
        if (_gallery.Count == 0 || path is null) return;
        _viewerIndex = Math.Max(0, _gallery.IndexOf(path));
        GalleryViewer.Visibility = Visibility.Visible;
        ElementCompositionPreview.GetElementVisual(GalleryViewer).Opacity = 0;
        Motion.Fade(GalleryViewer, 1, 200, _prefs.ReduceMotion);
        ShowViewerPicture();
        AutomationProperties.SetName(GalleryViewerClose, Strings.Get("Close"));
        // A video starts on its play button; a picture on "next" (or close when it is the only one).
        (Gallery.IsVideo(path) ? GalleryVideoPlay : _gallery.Count > 1 ? GalleryViewerNext : GalleryViewerClose).Focus(FocusState.Keyboard);
    }

    private void StepGalleryViewer(int step)
    {
        if (!ViewerOpen || _gallery.Count < 2) return;
        Sounds.Play(UiSound.Move);
        _viewerIndex = ((_viewerIndex + step) % _gallery.Count + _gallery.Count) % _gallery.Count;
        ShowViewerPicture();
    }

    private void ShowViewerPicture()
    {
        if (_gallery.At(_viewerIndex) is not { } path) return;
        StopViewerVideo();
        if (Gallery.IsVideo(path))
        {
            // A video plays with its sound, so the home music steps aside meanwhile.
            HomeMusic.Set(false, DispatcherQueue);
            GalleryViewerImage.Source = null;
            GalleryViewerImage.Visibility = Visibility.Collapsed;
            GalleryViewerVideo.Visibility = Visibility.Visible;
            GalleryViewerVideo.Source = Windows.Media.Core.MediaSource.CreateFromUri(new Uri(path));
            GalleryVideoBar.Visibility = Visibility.Visible;
            StartVideoClock();
        }
        else
        {
            GalleryViewerVideo.Visibility = Visibility.Collapsed;
            GalleryVideoBar.Visibility = Visibility.Collapsed;
            GalleryViewerImage.Visibility = Visibility.Visible;
            var width = (int)Math.Ceiling(1540 * Math.Max(1, Root.XamlRoot?.RasterizationScale ?? 1));
            try { GalleryViewerImage.Source = new BitmapImage { DecodePixelWidth = width, UriSource = new Uri(path) }; }
            catch (Exception ex) when (ex is UriFormatException or ArgumentException) { GalleryViewerImage.Source = null; }
        }
        GalleryViewerName.Text = Path.GetFileNameWithoutExtension(path);
        GalleryViewerCount.Text = $"{_viewerIndex + 1} / {_gallery.Count}";
        var several = _gallery.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        GalleryViewerPrevious.Visibility = GalleryViewerNext.Visibility = several;
        AutomationProperties.SetName(GalleryViewerPrevious, Strings.Get("GalleryPrevious"));
        AutomationProperties.SetName(GalleryViewerNext, Strings.Get("GalleryNext"));
    }

    private void StopViewerVideo()
    {
        _videoClock?.Stop();
        if (GalleryViewerVideo.Source is null) return;
        GalleryViewerVideo.MediaPlayer?.Pause();
        (GalleryViewerVideo.Source as IDisposable)?.Dispose();
        GalleryViewerVideo.Source = null;
    }

    private void CloseGalleryViewer()
    {
        if (!ViewerOpen) return;
        Sounds.Play(UiSound.Back);
        StopViewerVideo();
        GalleryViewer.Visibility = Visibility.Collapsed;
        AnimateHomeArrival();
        GalleryViewerImage.Source = null;
        UpdateMusic(IsForeground);
        GalleryOpen.Focus(FocusState.Keyboard);
    }

    private void OnGalleryClose(object sender, RoutedEventArgs args) => CloseGalleryViewer();

    /// <summary>A click outside the picture and the buttons closes the viewer.</summary>
    private void OnGalleryViewerTapped(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs args)
    {
        if (ReferenceEquals(args.OriginalSource, GalleryViewer)) CloseGalleryViewer();
    }

    // ───────── Video controls ─────────

    private DispatcherQueueTimer? _videoClock;

    private Windows.Media.Playback.MediaPlaybackSession? VideoSession => GalleryViewerVideo.MediaPlayer?.PlaybackSession;

    /// <summary>The time, the bar and the play and sound signs follow the video four times a second.</summary>
    private void StartVideoClock()
    {
        if (_videoClock is null)
        {
            _videoClock = DispatcherQueue.CreateTimer();
            _videoClock.Interval = TimeSpan.FromMilliseconds(250);
            _videoClock.Tick += (_, _) => UpdateVideoBar();
        }
        AutomationProperties.SetName(GalleryVideoBack, Strings.Get("VideoBack"));
        AutomationProperties.SetName(GalleryVideoAhead, Strings.Get("VideoAhead"));
        AutomationProperties.SetName(GalleryVideoSound, Strings.Get("VideoSound"));
        UpdateVideoBar();
        _videoClock.Start();
    }

    private void UpdateVideoBar()
    {
        if (VideoSession is not { } session) return;
        var length = session.NaturalDuration;
        var position = session.Position;
        GalleryVideoProgress.Value = length.TotalSeconds > 0 ? Math.Clamp(position.TotalSeconds / length.TotalSeconds, 0, 1) : 0;
        GalleryVideoTime.Text = Clock(position);
        GalleryVideoLength.Text = Clock(length);
        var playing = session.PlaybackState == Windows.Media.Playback.MediaPlaybackState.Playing;
        GalleryVideoPlayGlyph.Glyph = playing ? "\uE769" : "\uE768";
        AutomationProperties.SetName(GalleryVideoPlay, Strings.Get(playing ? "VideoPause" : "VideoPlay"));
        GalleryVideoSoundGlyph.Glyph = GalleryViewerVideo.MediaPlayer?.IsMuted == true ? "\uE74F" : "\uE767";
    }

    private static string Clock(TimeSpan time) => time.TotalHours >= 1 ? time.ToString(@"h\:mm\:ss") : time.ToString(@"m\:ss");

    private void SeekVideo(double seconds)
    {
        if (VideoSession is not { } session) return;
        var target = session.Position + TimeSpan.FromSeconds(seconds);
        session.Position = target < TimeSpan.Zero ? TimeSpan.Zero : target > session.NaturalDuration ? session.NaturalDuration : target;
        UpdateVideoBar();
    }

    private void OnGalleryVideoBack(object sender, RoutedEventArgs args) => SeekVideo(-10);

    private void OnGalleryVideoAhead(object sender, RoutedEventArgs args) => SeekVideo(10);

    private void OnGalleryVideoPlay(object sender, RoutedEventArgs args)
    {
        if (GalleryViewerVideo.MediaPlayer is not { } player) return;
        if (player.PlaybackSession.PlaybackState == Windows.Media.Playback.MediaPlaybackState.Playing) player.Pause();
        else
        {
            // At the end, play starts it over.
            if (player.PlaybackSession.Position >= player.PlaybackSession.NaturalDuration - TimeSpan.FromMilliseconds(300))
                player.PlaybackSession.Position = TimeSpan.Zero;
            player.Play();
        }
        UpdateVideoBar();
    }

    private void OnGalleryVideoSound(object sender, RoutedEventArgs args)
    {
        if (GalleryViewerVideo.MediaPlayer is not { } player) return;
        player.IsMuted = !player.IsMuted;
        UpdateVideoBar();
    }

    private void OnGalleryPrevious(object sender, RoutedEventArgs args) => StepGalleryViewer(-1);

    private void OnGalleryNext(object sender, RoutedEventArgs args) => StepGalleryViewer(1);

    /// <summary>
    /// The controller around the gallery, which is one stop: up from the dock reaches it, up again the app bar; down or
    /// left goes back to the dock. Returns true when it took care of the move.
    /// </summary>
    private bool MoveAroundGallery(FocusNavigationDirection direction, DependencyObject focused)
    {
        if (ViewerOpen)
        {
            // Among the video controls the pad moves the focus; elsewhere left and right change picture (LB/RB always do).
            var sideways = direction is FocusNavigationDirection.Left or FocusNavigationDirection.Right;
            if (sideways && !IsInside(focused, GalleryVideoBar))
                StepGalleryViewer(direction == FocusNavigationDirection.Left ? -1 : 1);
            else if (!FocusManager.TryMoveFocus(direction, new FindNextElementOptions { SearchRoot = GalleryViewer }) && sideways)
                StepGalleryViewer(direction == FocusNavigationDirection.Left ? -1 : 1);
            return true;
        }
        var gallery = WidgetColumn.Visibility == Visibility.Visible && GalleryWidget.Visibility == Visibility.Visible && GalleryOpen.IsEnabled;
        var inBar = IsInside(focused, TopBar);
        if (gallery && IsInside(focused, GalleryOpen))
        {
            if (direction == FocusNavigationDirection.Up) FocusTopBar();
            else if (direction != FocusNavigationDirection.Right) FocusSelection();
            return true;
        }
        if (direction == FocusNavigationDirection.Up && IsInside(focused, DockRow))
        {
            if (gallery) GalleryOpen.Focus(FocusState.Keyboard);
            else FocusTopBar();
            return true;
        }
        if (inBar && direction == FocusNavigationDirection.Down)
        {
            if (gallery) GalleryOpen.Focus(FocusState.Keyboard);
            else FocusSelection();
            return true;
        }
        if (inBar && direction is FocusNavigationDirection.Left or FocusNavigationDirection.Right)
            return FocusManager.TryMoveFocus(direction, new FindNextElementOptions { SearchRoot = TopBar }) || true;
        return inBar && direction == FocusNavigationDirection.Up;
    }

    /// <summary>The app bar's first button (it opens as soon as the focus is inside it).</summary>
    private void FocusTopBar()
    {
        if (FocusManager.FindFirstFocusableElement(TopBar) is Control control) control.Focus(FocusState.Keyboard);
    }
    // ───────── Pieces ─────────

    private static TextBlock WidgetHeader(string text) => new()
    {
        Text = text.ToUpper(CultureInfo.CurrentCulture), FontSize = 17, FontWeight = FontWeights.Bold, CharacterSpacing = 60,
        TextTrimming = TextTrimming.CharacterEllipsis, Foreground = ThemeManager.Brush("TextSecondaryBrush")
    };

    private static FrameworkElement WidgetMessage(string titleKey, string message)
    {
        var panel = new StackPanel { Spacing = 10 };
        panel.Children.Add(WidgetHeader(Strings.Get(titleKey)));
        panel.Children.Add(new TextBlock
        {
            Text = message, FontSize = 21, FontWeight = FontWeights.Medium, TextWrapping = TextWrapping.Wrap, MaxLines = 2,
            TextTrimming = TextTrimming.CharacterEllipsis, Foreground = ThemeManager.Brush("TextSecondaryBrush")
        });
        return panel;
    }
}
