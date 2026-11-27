using System.Text.Json;
using C0n50le.Core.Browser;

namespace C0n50le.Tests;

public sealed class BrowserTests
{
    private const string Digest = "sha256:39bd4fcba90d6fe8c0ebb32b514a0209f9ea4867f5dee20a6a6edb87fa555830";

    private static JsonElement Releases(string json) => JsonDocument.Parse(json).RootElement;

    [Fact]
    public void The_newest_stable_installer_for_the_processor_is_picked()
    {
        var json = $$"""
            [
              {"tag_name":"v0.1.6-beta","prerelease":true,"assets":[{"name":"JoyChromium-0.1.6-beta-win-x64.exe","browser_download_url":"https://github.com/lippdev/joychromium/releases/download/v0.1.6-beta/JoyChromium-0.1.6-beta-win-x64.exe","digest":"{{Digest}}"}]},
              {"tag_name":"v0.1.5","assets":[
                {"name":"JoyChromium-0.1.5-win-arm64.exe","browser_download_url":"https://github.com/lippdev/joychromium/releases/download/v0.1.5/JoyChromium-0.1.5-win-arm64.exe","digest":"{{Digest}}"},
                {"name":"JoyChromium-0.1.5-win-x64.exe","size":122414763,"browser_download_url":"https://github.com/lippdev/joychromium/releases/download/v0.1.5/JoyChromium-0.1.5-win-x64.exe","digest":"{{Digest}}"},
                {"name":"JoyChromium-0.1.5-win.exe","browser_download_url":"https://github.com/lippdev/joychromium/releases/download/v0.1.5/JoyChromium-0.1.5-win.exe","digest":"{{Digest}}"}]}
            ]
            """;
        var setup = JoyChromium.PickSetup(Releases(json), arm64: false);
        Assert.NotNull(setup);
        Assert.Equal("0.1.5", setup.Version);
        Assert.Equal("JoyChromium-0.1.5-win-x64.exe", setup.Name);
        Assert.Equal(Digest[7..], setup.Sha256);
        Assert.Equal("JoyChromium-0.1.5-win-arm64.exe", JoyChromium.PickSetup(Releases(json), arm64: true)?.Name);
    }

    [Fact]
    public void An_installer_from_elsewhere_or_without_a_valid_digest_is_refused()
    {
        var elsewhere = $$"""[{"tag_name":"v1","assets":[{"name":"JoyChromium-1-win-x64.exe","browser_download_url":"https://evil.example/JoyChromium-1-win-x64.exe","digest":"{{Digest}}"}]}]""";
        Assert.Null(JoyChromium.PickSetup(Releases(elsewhere), false));
        var noDigest = """[{"tag_name":"v1","assets":[{"name":"JoyChromium-1-win-x64.exe","browser_download_url":"https://github.com/lippdev/joychromium/releases/download/v1/JoyChromium-1-win-x64.exe","digest":"sha256:abc"}]}]""";
        Assert.Null(JoyChromium.PickSetup(Releases(noDigest), false));
    }

    [Theory]
    [InlineData(@"""C:\Users\x\AppData\Local\Programs\joychromium\JoyChromium.exe"",0", @"C:\Users\x\AppData\Local\Programs\joychromium\JoyChromium.exe")]
    [InlineData(@"C:\Apps\JoyChromium.exe", @"C:\Apps\JoyChromium.exe")]
    [InlineData(@"C:\Apps\icon.ico,0", null)]
    [InlineData("", null)]
    public void The_exe_is_read_from_the_uninstall_icon(string icon, string? expected) =>
        Assert.Equal(expected, JoyChromium.ExeFromDisplayIcon(icon));
}
