using System.Text.Json;
using System.Text.Json.Serialization;
using SplitConnect.Core.Launching;
using SplitConnect.Core.Models;

namespace SplitConnect.Core.Storage;

/// <summary>
/// Layanan baca/tulis JSON secara atomik di dalam folder portable data/.
/// </summary>
public sealed class JsonStorageService
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly PortablePaths _paths;

    public event Action<string>? StorageWarning;
    public string? LastLoadWarning { get; private set; }

    public JsonStorageService(PortablePaths paths)
    {
        _paths = paths;
        _paths.EnsureDirectoriesExist();
    }

    public AppSettings LoadSettings() =>
        ReadJsonOrDefault(_paths.SettingsFilePath, () => new AppSettings());

    public void SaveSettings(AppSettings settings) =>
        WriteJsonAtomic(_paths.SettingsFilePath, settings);

    public WindowStateModel? LoadWindowState()
    {
        if (!File.Exists(_paths.WindowStateFilePath))
        {
            return null;
        }
        return ReadJsonOrDefault<WindowStateModel?>(_paths.WindowStateFilePath, () => null);
    }

    public void SaveWindowState(WindowStateModel state) =>
        WriteJsonAtomic(_paths.WindowStateFilePath, state);

    public List<AppRouteRule> LoadRules(IReadOnlyList<NetworkAdapterInfo>? availableAdapters = null)
    {
        if (!File.Exists(_paths.RulesFilePath))
        {
            var empty = new List<AppRouteRule>();
            SaveRules(empty);
            return empty;
        }

        return ReadJsonOrDefault(_paths.RulesFilePath, () => new List<AppRouteRule>());
    }

    public void SaveRules(IReadOnlyList<AppRouteRule> rules) =>
        WriteJsonAtomic(_paths.RulesFilePath, rules);

    public List<OpenVpnProfile> LoadVpnProfiles() =>
        ReadJsonOrDefault(_paths.VpnProfilesFilePath, () => new List<OpenVpnProfile>());

    public void SaveVpnProfiles(IReadOnlyList<OpenVpnProfile> profiles) =>
        WriteJsonAtomic(_paths.VpnProfilesFilePath, profiles);

    /// <summary>
    /// Membuat preset rule awal (misalnya Microsoft Edge & Mozilla Firefox) saat aplikasi dibuka pertama kali.
    /// </summary>
    public static List<AppRouteRule> BuildStarterRules(IReadOnlyList<NetworkAdapterInfo> adapters)
    {
        IReadOnlyList<DetectedApplication> browsers = BrowserDetector.DetectInstalledBrowsers();
        NetworkAdapterInfo? primary = adapters.FirstOrDefault(a => a.IsUp && a.HasIPv4);
        NetworkAdapterInfo? secondary = adapters.Skip(1).FirstOrDefault(a => a.IsUp && a.HasIPv4) ?? primary;

        var rules = new List<AppRouteRule>();
        DetectedApplication? edge = browsers.FirstOrDefault(b => b.DisplayName.Contains("Edge", StringComparison.OrdinalIgnoreCase));
        DetectedApplication? firefox = browsers.FirstOrDefault(b => b.DisplayName.Contains("Firefox", StringComparison.OrdinalIgnoreCase));

        rules.Add(new AppRouteRule
        {
            Id = "rule-edge-01",
            Name = "Microsoft Edge",
            LaunchMode = AppLaunchMode.ChromiumBrowser,
            ExecutablePath = edge?.ExecutablePath ?? string.Empty,
            AdapterId = primary?.Id ?? string.Empty,
            AdapterName = primary?.Name ?? string.Empty,
            LocalPort = 10801,
            UseIsolatedProfile = true,
            ProfileFolderName = "edge-route-1",
            UseBoundDns = true,
            Notes = "Primary browser route (e.g. Wi-Fi / Main ISP)"
        });

        rules.Add(new AppRouteRule
        {
            Id = "rule-ff-02",
            Name = "Mozilla Firefox",
            LaunchMode = AppLaunchMode.FirefoxBrowser,
            ExecutablePath = firefox?.ExecutablePath ?? string.Empty,
            AdapterId = secondary?.Id ?? string.Empty,
            AdapterName = secondary?.Name ?? string.Empty,
            LocalPort = 10802,
            UseIsolatedProfile = true,
            ProfileFolderName = "firefox-route-2",
            UseBoundDns = true,
            Notes = "Secondary browser route (e.g. USB Tethering / Mobile Hotspot)"
        });

        return rules;
    }

    private T ReadJsonOrDefault<T>(string path, Func<T> fallbackFactory)
    {
        try
        {
            if (!File.Exists(path))
            {
                return fallbackFactory();
            }

            string json = File.ReadAllText(path);
            if (string.IsNullOrWhiteSpace(json))
            {
                return fallbackFactory();
            }

            T? parsed = JsonSerializer.Deserialize<T>(json, SerializerOptions);
            return parsed ?? fallbackFactory();
        }
        catch (Exception ex)
        {
            string fileName = Path.GetFileName(path);
            string backupInfo = string.Empty;
            try
            {
                if (File.Exists(path))
                {
                    string backupPath = $"{path}.corrupt-{DateTime.Now:yyyyMMdd-HHmmss}.bak";
                    File.Copy(path, backupPath, overwrite: true);
                    backupInfo = $" Backup saved to {Path.GetFileName(backupPath)}.";
                }
            }
            catch
            {
                // Abaikan bila proses backup file rusak gagal
            }

            string warning = $"Failed to load '{fileName}' ({ex.Message}). Using default data.{backupInfo}";
            LastLoadWarning = warning;
            StorageWarning?.Invoke(warning);
            return fallbackFactory();
        }
    }

    private static void WriteJsonAtomic<T>(string path, T data)
    {
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        string tempPath = path + ".tmp";
        string json = JsonSerializer.Serialize(data, SerializerOptions);
        File.WriteAllText(tempPath, json);
        File.Move(tempPath, path, overwrite: true);
    }
}
