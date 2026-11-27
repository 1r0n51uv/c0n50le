using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using C0n50le.Core.Browser;
using Microsoft.Win32;

namespace C0n50le.Services;

/// <summary>
/// The TV browser that comes with c0n50le: JoyChromium, installed on first start from its newest release (checked against
/// GitHub's SHA-256, silent and per user, as Console Mode does) and opened full screen from the dock.
/// </summary>
public static class BrowserService
{
    private static readonly HttpClient Http = CreateClient();
    private static Task<bool>? _install;

    public static double Progress { get; private set; }
    public static bool IsInstalling => _install is { IsCompleted: false };
    public static event Action? Changed;

    private static HttpClient CreateClient()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromMinutes(15) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("c0n50le/" + Updater.CurrentVersion);
        return http;
    }

    /// <summary>The installed JoyChromium.exe, or null.</summary>
    public static string? FindExe()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var standard = JoyChromium.DefaultPath(local);
        if (File.Exists(standard)) return standard;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(JoyChromium.UninstallKey);
            return JoyChromium.ExeFromDisplayIcon(key?.GetValue("DisplayIcon") as string) is { } exe && File.Exists(exe) ? exe : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return null; }
    }

    public static bool IsInstalled => FindExe() is not null;

    /// <summary>Opens it full screen (or hands --tv to the open one, which comes to the front). False when it isn't there.</summary>
    public static bool Open()
    {
        if (FindExe() is not { } exe) return false;
        try
        {
            var start = new ProcessStartInfo { FileName = exe, UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe)! };
            start.ArgumentList.Add(JoyChromium.TvArgument);
            Process.Start(start)?.Dispose();
            AppLog.Write("Browser: aperto");
            return true;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            AppLog.Write($"Browser: apertura non riuscita: {ex.Message}");
            return false;
        }
    }

    /// <summary>Installs it if it isn't there; true once it is. Safe to call again while it runs.</summary>
    public static Task<bool> EnsureInstalledAsync()
    {
        if (IsInstalled) return Task.FromResult(true);
        return _install is { IsCompleted: false } running ? running : _install = InstallAsync();
    }

    private static async Task<bool> InstallAsync()
    {
        var folder = Path.Combine(Path.GetTempPath(), "c0n50le-browser");
        try
        {
            Progress = 0;
            Changed?.Invoke();
            using var listing = new HttpRequestMessage(HttpMethod.Get, JoyChromium.ReleasesApi);
            listing.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var response = await Http.SendAsync(listing);
            response.EnsureSuccessStatusCode();
            using var releases = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var setup = JoyChromium.PickSetup(releases.RootElement, RuntimeInformation.OSArchitecture == Architecture.Arm64)
                ?? throw new InvalidOperationException("nessun installer verificabile");

            Directory.CreateDirectory(folder);
            var file = Path.Combine(folder, setup.Name);
            using (var download = await Http.GetAsync(setup.Url, HttpCompletionOption.ResponseHeadersRead))
            {
                download.EnsureSuccessStatusCode();
                var total = download.Content.Headers.ContentLength ?? setup.Size;
                await using var input = await download.Content.ReadAsStreamAsync();
                await using var output = File.Create(file);
                var buffer = new byte[1 << 16];
                long done = 0;
                int read;
                while ((read = await input.ReadAsync(buffer)) > 0)
                {
                    await output.WriteAsync(buffer.AsMemory(0, read));
                    done += read;
                    if (total > 0 && done * 100 / total != (done - read) * 100 / total)
                    {
                        Progress = Math.Min(0.99, (double)done / total);
                        Changed?.Invoke();
                    }
                }
            }
            await using (var check = File.OpenRead(file))
            {
                var hash = Convert.ToHexString(await SHA256.HashDataAsync(check)).ToLowerInvariant();
                if (hash != setup.Sha256) throw new InvalidDataException("lo SHA-256 dell'installer non corrisponde");
            }
            AppLog.Write($"Browser: installer {setup.Version} scaricato e verificato");
            using var installer = Process.Start(new ProcessStartInfo { FileName = file, Arguments = JoyChromium.SilentArgument, UseShellExecute = false })
                ?? throw new InvalidOperationException("l'installer non è partito");
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            await installer.WaitForExitAsync(timeout.Token);
            if (installer.ExitCode != 0) throw new InvalidOperationException($"l'installer ha restituito {installer.ExitCode}");
            AppLog.Write("Browser: JoyChromium installato");
            return IsInstalled;
        }
        catch (Exception ex)
        {
            AppLog.Write($"Browser: installazione non riuscita: {ex.Message}");
            return false;
        }
        finally
        {
            try { if (Directory.Exists(folder)) Directory.Delete(folder, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            Progress = IsInstalled ? 1 : 0;
            Changed?.Invoke();
        }
    }
}
