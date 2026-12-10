using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using C0n50le.Core.Library;

namespace C0n50le.Core.Settings;

/// <summary>Everything c0n50le remembers, saved as one JSON file in the data folder.</summary>
public sealed class Preferences
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    // Library
    public string GamesFolder { get; set; } = "";
    public bool ScanSteam { get; set; } = true;
    public bool ScanEpic { get; set; } = true;
    /// <summary>The starter cards (well-known games to look at) next to your own.</summary>
    public bool ShowPresets { get; set; } = true;
    /// <summary>The widget with the charge of the connected controllers and devices.</summary>
    public bool ShowBatteries { get; set; } = true;
    /// <summary>The TV browser (JoyChromium) installs with the app, on its first start.</summary>
    public bool InstallBrowser { get; set; } = true;
    /// <summary>Italian descriptions translated from LaunchBox on this PC (the model is downloaded once).</summary>
    public bool OfflineTranslation { get; set; } = true;
    public List<Game> Manual { get; set; } = [];
    public List<string> Hidden { get; set; } = [];
    public Dictionary<string, string> Watched { get; set; } = [];
    public Dictionary<string, Artwork> Art { get; set; } = [];
    public Dictionary<string, DateTimeOffset> Played { get; set; } = [];
    /// <summary>The same last plays keyed by exe (upper case), so a game found again under another id keeps its place.</summary>
    public Dictionary<string, DateTimeOffset> PlayedPaths { get; set; } = [];
    public string LastPlayed { get; set; } = "";

    // Screen
    public string Screen { get; set; } = "";
    public double UiScale { get; set; } = 1.0;
    /// <summary>The size of the game's logo and description above the cards, as a factor.</summary>
    public double HeroScale { get; set; } = 1.0;

    // Controls
    public string KeyboardShortcut { get; set; } = "F11";
    public int ControllerShortcut { get; set; } = Input.ControllerButtons.View | Input.ControllerButtons.Y;
    /// <summary>The controller combination that saves a screenshot of the screen in front (0 = off).</summary>
    public int ScreenshotShortcut { get; set; } = Input.ShortcutChoices.DefaultScreenshot;
    /// <summary>The controller combination that starts and stops a screen recording (0 = off).</summary>
    public int RecordingShortcut { get; set; } = Input.ShortcutChoices.DefaultRecording;

    // Look and sound
    public string Theme { get; set; } = Theming.ThemeCatalog.DefaultId;
    /// <summary>Liquid Glass: 0 off, 1–3 the depths.</summary>
    public int Glass { get; set; } = (int)Theming.ThemeCatalog.DefaultGlass;
    public bool ShowSystemCard { get; set; } = true;
    public bool ReduceMotion { get; set; }
    public bool Sounds { get; set; } = true;
    public bool Music { get; set; } = true;
    public bool Intro { get; set; } = true;
    public string IntroStyle { get; set; } = "classic";
    public bool TourDone { get; set; }

    // Home widgets: weather, news and gallery, on the right of the top shelf.
    public bool ShowWidgets { get; set; } = true;
    public bool ShowWeather { get; set; } = true;
    public bool ShowNews { get; set; } = true;
    public bool ShowGallery { get; set; } = true;
    public string WeatherCity { get; set; } = "";
    public bool WeatherFahrenheit { get; set; }
    /// <summary>RSS or Atom address; "" follows the interface language.</summary>
    public string NewsFeed { get; set; } = "";
    /// <summary>Pictures folder; "" is the Windows Pictures folder.</summary>
    public string GalleryFolder { get; set; } = "";

    // Start
    public bool OpenFullscreen { get; set; } = true;
    public bool CloseToTray { get; set; } = true;

    // Updates
    public bool CheckUpdates { get; set; } = true;
    public bool BetaUpdates { get; set; }
    public string IgnoredUpdate { get; set; } = "";

    // Language: "" follows Windows.
    public string Language { get; set; } = "";

    public Artwork ArtFor(Game game)
    {
        if (!Art.TryGetValue(game.Id, out var art)) Art[game.Id] = art = new Artwork();
        return art;
    }

    public void MarkPlayed(Game game, DateTimeOffset when)
    {
        LastPlayed = game.Id;
        Played[game.Id] = when;
        if (game.Path.Length > 0) PlayedPaths[PathKey(game.Path)] = when;
    }

    /// <summary>
    /// When the game was last started: by its id, or by its exe. A found game's id comes from the folder it was found
    /// in, so the same exe found through another games folder gets another id; its exe still recognizes it.
    /// </summary>
    public DateTimeOffset LastPlayedAt(Game game)
    {
        var byId = Played.TryGetValue(game.Id, out var when) ? when : DateTimeOffset.MinValue;
        var byPath = game.Path.Length > 0 && PlayedPaths.TryGetValue(PathKey(game.Path), out var at) ? at : DateTimeOffset.MinValue;
        return byId > byPath ? byId : byPath;
    }

    /// <summary>
    /// Turns a starter card into a game of the library once it has an exe: a game added by hand that keeps the card's
    /// pictures, texts, last play and watched process, while the starter card itself leaves the home.
    /// </summary>
    public Game AdoptPreset(Game preset, string executable, string name, string arguments)
    {
        var game = new Game
        {
            Id = Guid.NewGuid().ToString("N"), Name = name, Path = executable, Arguments = arguments,
            Source = GameSource.Manual, FromPreset = preset.Id
        };
        Manual.Add(game);
        if (Art.TryGetValue(preset.Id, out var art))
            Art[game.Id] = JsonSerializer.Deserialize<Artwork>(JsonSerializer.Serialize(art, Json), Json)!;
        if (Played.TryGetValue(preset.Id, out var played)) Played[game.Id] = played;
        if (Watched.TryGetValue(preset.Id, out var watched)) Watched[game.Id] = watched;
        if (LastPlayed == preset.Id) LastPlayed = game.Id;
        return game;
    }

    public void ForgetPlayed(Game game)
    {
        Played.Remove(game.Id);
        if (game.Path.Length > 0) PlayedPaths.Remove(PathKey(game.Path));
    }

    private static string PathKey(string path) => path.Trim().ToUpperInvariant();

    /// <summary>Reads the file. A missing file gives the defaults; an unreadable one throws, so it is never overwritten.</summary>
    public static Preferences Load(string file)
    {
        if (!File.Exists(file)) return new Preferences();
        var preferences = JsonSerializer.Deserialize<Preferences>(File.ReadAllText(file), Json) ?? new Preferences();
        preferences.Normalize();
        return preferences;
    }

    /// <summary>Writes a temporary file and moves it over the old one, so a crash never leaves half a file.</summary>
    public void Save(string file)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var stage = file + ".tmp";
        File.WriteAllText(stage, JsonSerializer.Serialize(this, Json));
        File.Move(stage, file, overwrite: true);
    }

    /// <summary>Repairs values a hand edit could break.</summary>
    public void Normalize()
    {
        Manual ??= [];
        Hidden ??= [];
        Watched ??= [];
        Art ??= [];
        Played ??= [];
        PlayedPaths ??= [];
        foreach (var art in Art.Values.Where(art => art is not null))
        {
            art.Backgrounds ??= [];
            art.CardImage ??= "";
        }
        Manual.RemoveAll(game => game is null || string.IsNullOrWhiteSpace(game.Path));
        foreach (var game in Manual)
        {
            if (string.IsNullOrWhiteSpace(game.Id)) game.Id = Guid.NewGuid().ToString("N");
            game.Source = GameSource.Manual;
        }
        UiScale = Theming.UiScale.Clamp(UiScale);
        HeroScale = Theming.HeroSize.Nearest(HeroScale);
        Theme = Theming.ThemeCatalog.Normalize(Theme);
        Glass = (int)Theming.ThemeCatalog.NormalizeGlass(Glass);
        if (!Input.ShortcutChoices.IsKnownKeyboard(KeyboardShortcut)) KeyboardShortcut = "F11";
        if (!Input.ShortcutChoices.IsKnownController(ControllerShortcut))
            ControllerShortcut = Input.ControllerButtons.View | Input.ControllerButtons.Y;
        if (!Input.ShortcutChoices.IsKnownScreenshot(ScreenshotShortcut)) ScreenshotShortcut = Input.ShortcutChoices.DefaultScreenshot;
        // One combination can't do two things.
        if (ScreenshotShortcut != 0 && (ScreenshotShortcut & ControllerShortcut) == ControllerShortcut) ScreenshotShortcut = 0;
        if (!Input.ShortcutChoices.IsKnownRecording(RecordingShortcut)) RecordingShortcut = Input.ShortcutChoices.DefaultRecording;
        if (RecordingShortcut != 0 && RecordingShortcut == ScreenshotShortcut) RecordingShortcut = 0;
        WeatherCity = (WeatherCity ?? "").Trim();
        NewsFeed = (NewsFeed ?? "").Trim();
        if (NewsFeed.Length > 0 && !Widgets.News.IsValidUrl(NewsFeed)) NewsFeed = "";
        GalleryFolder = (GalleryFolder ?? "").Trim();
        IgnoredUpdate = (IgnoredUpdate ?? "").Trim();
        if (Language is not ("" or "it-IT" or "en-US")) Language = "";
    }

    /// <summary>Copies a downloaded picture into the art folder under a name tied to the game.</summary>
    public static string StoreImage(string artFolder, string gameId, string kind, string source)
    {
        Directory.CreateDirectory(artFolder);
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(gameId)))[..20];
        var destination = Path.Combine(artFolder, $"{key}-{kind}-{Guid.NewGuid():N}{Path.GetExtension(source).ToLowerInvariant()}");
        File.Copy(source, destination + ".tmp", overwrite: true);
        File.Move(destination + ".tmp", destination, overwrite: true);
        return destination;
    }

    /// <summary>Deletes pictures in the art folder that no game points at any more.</summary>
    public int PruneArt(string artFolder)
    {
        if (!Directory.Exists(artFolder)) return 0;
        var used = Art.Values.SelectMany(art => new[] { art.Card, art.Background, art.Logo, art.Banner, art.CardImage, art.LogoImage }
                .Concat(art.Backgrounds ?? []).Concat(art.MoreBackgrounds ?? []))
            .Where(path => path.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var removed = 0;
        foreach (var file in Directory.GetFiles(artFolder))
        {
            if (used.Contains(file)) continue;
            try { File.Delete(file); removed++; }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return removed;
    }
}
