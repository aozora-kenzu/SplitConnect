using SplitConnect.Core.Models;

namespace SplitConnect.Core.Launching;

/// <summary>
/// Representasi browser/aplikasi populer yang terdeteksi secara lokal tanpa membaca Registry.
/// </summary>
public sealed record DetectedApplication(
    string DisplayName,
    string ExecutablePath,
    AppLaunchMode LaunchMode);

/// <summary>
/// Mendeteksi lokasi instalasi browser umum (Edge, Firefox, Chrome, Brave, Vivaldi) dari folder standar Windows.
/// </summary>
public static class BrowserDetector
{
    public static IReadOnlyList<DetectedApplication> DetectInstalledBrowsers()
    {
        string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        var candidates = new (string Name, AppLaunchMode Mode, string[] Paths)[]
        {
            (
                "Microsoft Edge",
                AppLaunchMode.ChromiumBrowser,
                [
                    Path.Combine(programFilesX86, "Microsoft", "Edge", "Application", "msedge.exe"),
                    Path.Combine(programFiles, "Microsoft", "Edge", "Application", "msedge.exe"),
                    Path.Combine(localAppData, "Microsoft", "Edge", "Application", "msedge.exe")
                ]
            ),
            (
                "Mozilla Firefox",
                AppLaunchMode.FirefoxBrowser,
                [
                    Path.Combine(programFiles, "Mozilla Firefox", "firefox.exe"),
                    Path.Combine(programFilesX86, "Mozilla Firefox", "firefox.exe"),
                    Path.Combine(localAppData, "Mozilla Firefox", "firefox.exe")
                ]
            ),
            (
                "Google Chrome",
                AppLaunchMode.ChromiumBrowser,
                [
                    Path.Combine(programFiles, "Google", "Chrome", "Application", "chrome.exe"),
                    Path.Combine(programFilesX86, "Google", "Chrome", "Application", "chrome.exe"),
                    Path.Combine(localAppData, "Google", "Chrome", "Application", "chrome.exe")
                ]
            ),
            (
                "Brave Browser",
                AppLaunchMode.ChromiumBrowser,
                [
                    Path.Combine(programFiles, "BraveSoftware", "Brave-Browser", "Application", "brave.exe"),
                    Path.Combine(programFilesX86, "BraveSoftware", "Brave-Browser", "Application", "brave.exe"),
                    Path.Combine(localAppData, "BraveSoftware", "Brave-Browser", "Application", "brave.exe")
                ]
            ),
            (
                "Vivaldi",
                AppLaunchMode.ChromiumBrowser,
                [
                    Path.Combine(localAppData, "Vivaldi", "Application", "vivaldi.exe"),
                    Path.Combine(programFiles, "Vivaldi", "Application", "vivaldi.exe")
                ]
            )
        };

        var found = new List<DetectedApplication>();
        foreach (var (name, mode, paths) in candidates)
        {
            string? existing = paths.FirstOrDefault(p => !string.IsNullOrWhiteSpace(p) && File.Exists(p));
            if (existing is not null)
            {
                found.Add(new DetectedApplication(name, existing, mode));
            }
        }

        return found;
    }

    /// <summary>
    /// Menebak mode peluncuran terbaik berdasarkan nama file executable.
    /// </summary>
    public static AppLaunchMode InferLaunchMode(string executablePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath))
        {
            return AppLaunchMode.ManualProxy;
        }

        string fileName = Path.GetFileName(executablePath).ToLowerInvariant();
        if (fileName is "firefox.exe" or "librewolf.exe" or "waterfox.exe" or "zen.exe" or "floorp.exe")
        {
            return AppLaunchMode.FirefoxBrowser;
        }

        if (fileName is "msedge.exe" or "chrome.exe" or "brave.exe" or "vivaldi.exe" or "opera.exe" or "chromium.exe" or "thorium.exe")
        {
            return AppLaunchMode.ChromiumBrowser;
        }

        return AppLaunchMode.CliEnvironment;
    }
}
