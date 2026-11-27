using System.Text.Json;

namespace C0n50le.Core.Browser;

/// <summary>A JoyChromium installer found in a release: its version, where to get it and the SHA-256 to check it against.</summary>
public sealed record JoyChromiumSetup(string Version, string Url, string Name, string Sha256, long Size);

/// <summary>
/// JoyChromium (github.com/lippdev/joychromium, MIT), the TV browser driven with the controller that Console Mode
/// suggests: what to look for, where it installs, and which installer of a release to take. Its install and launch
/// follow Console Mode's.
/// </summary>
public static class JoyChromium
{
    public const string ProcessName = "JoyChromium";

    /// <summary>Full screen, TV mode, for this run only.</summary>
    public const string TvArgument = "--tv";

    public const string Repository = "lippdev/joychromium";
    public const string ReleasesApi = "https://api.github.com/repos/" + Repository + "/releases?per_page=10";
    public const string DownloadPrefix = "https://github.com/" + Repository + "/releases/download/";

    /// <summary>NSIS one-click, per user: <c>/S</c> installs silently, without an admin prompt.</summary>
    public const string SilentArgument = "/S";

    /// <summary>The installer's uninstall key (HKCU), where its icon path says where the exe is.</summary>
    public const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\1fc20e06-e3c1-52c5-9ba1-fcb355e6851d";

    /// <summary>Where the per-user installer puts it: %LOCALAPPDATA%\Programs\joychromium\JoyChromium.exe.</summary>
    public static string DefaultPath(string localAppData) => Path.Combine(localAppData, "Programs", "joychromium", "JoyChromium.exe");

    /// <summary>The exe from the uninstall key's DisplayIcon (<c>"C:\…\JoyChromium.exe",0</c>), or null.</summary>
    public static string? ExeFromDisplayIcon(string? displayIcon)
    {
        var value = (displayIcon ?? "").Trim();
        var comma = value.LastIndexOf(',');
        if (comma > 0 && int.TryParse(value[(comma + 1)..].Trim(), out _)) value = value[..comma];
        value = value.Trim().Trim('"');
        return value.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? value : null;
    }

    /// <summary>The newest non-draft release's installer for this processor, when its URL and SHA-256 can be trusted.</summary>
    public static JoyChromiumSetup? PickSetup(JsonElement releases, bool arm64)
    {
        if (releases.ValueKind != JsonValueKind.Array) return null;
        var suffix = arm64 ? "-win-arm64.exe" : "-win-x64.exe";
        foreach (var release in releases.EnumerateArray())
        {
            if (release.ValueKind != JsonValueKind.Object) continue;
            if (release.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True) continue;
            if (release.TryGetProperty("prerelease", out var pre) && pre.ValueKind == JsonValueKind.True) continue;
            if (!release.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array) continue;
            foreach (var asset in assets.EnumerateArray())
            {
                var name = Text(asset, "name");
                if (!name.StartsWith("JoyChromium-", StringComparison.OrdinalIgnoreCase) || !name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) continue;
                var url = Text(asset, "browser_download_url");
                var digest = Text(asset, "digest");
                if (!url.StartsWith(DownloadPrefix, StringComparison.Ordinal) || Sha256(digest) is not { } sha) return null;
                var size = asset.TryGetProperty("size", out var bytes) && bytes.TryGetInt64(out var value) ? value : 0;
                return new JoyChromiumSetup(Text(release, "tag_name").TrimStart('v', 'V'), url, name, sha, size);
            }
        }
        return null;
    }

    /// <summary>The hex of a GitHub digest ("sha256:…", 64 hex digits), or null.</summary>
    public static string? Sha256(string? digest)
    {
        const string prefix = "sha256:";
        if (digest is null || !digest.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return null;
        var hex = digest[prefix.Length..];
        return hex.Length == 64 && hex.All(Uri.IsHexDigit) ? hex.ToLowerInvariant() : null;
    }

    private static string Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? "" : "";
}
