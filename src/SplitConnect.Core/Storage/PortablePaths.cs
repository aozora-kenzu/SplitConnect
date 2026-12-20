namespace SplitConnect.Core.Storage;

/// <summary>
/// Pengelola jalur direktori 100% portable di bawah folder data/ tepat di sebelah file .exe.
/// Nol penulisan ke %AppData% dan nol penulisan ke Windows Registry.
/// </summary>
public sealed class PortablePaths
{
    public string AppDirectory { get; }
    public string DataDirectory { get; }
    public string RulesFilePath { get; }
    public string SettingsFilePath { get; }
    public string WindowStateFilePath { get; }
    public string ProfilesDirectory { get; }
    public string VpnDirectory { get; }
    public string VpnProfilesFilePath { get; }
    public string OpenVpnToolsDirectory { get; }
    public string LogsDirectory { get; }
    public string UpdatesDirectory { get; }

    public PortablePaths(string? baseDirectory = null)
    {
        AppDirectory = Path.GetFullPath(
            string.IsNullOrWhiteSpace(baseDirectory) ? AppContext.BaseDirectory : baseDirectory);
        DataDirectory = Path.Combine(AppDirectory, "data");
        RulesFilePath = Path.Combine(DataDirectory, "rules.json");
        SettingsFilePath = Path.Combine(DataDirectory, "settings.json");
        WindowStateFilePath = Path.Combine(DataDirectory, "window-state.json");
        ProfilesDirectory = Path.Combine(DataDirectory, "profiles");
        VpnDirectory = Path.Combine(DataDirectory, "vpn");
        VpnProfilesFilePath = Path.Combine(DataDirectory, "vpn-profiles.json");
        OpenVpnToolsDirectory = Path.Combine(DataDirectory, "tools", "openvpn");
        LogsDirectory = Path.Combine(DataDirectory, "logs");
        UpdatesDirectory = Path.Combine(DataDirectory, "updates");
    }

    public void EnsureDirectoriesExist()
    {
        Directory.CreateDirectory(DataDirectory);
        Directory.CreateDirectory(ProfilesDirectory);
        Directory.CreateDirectory(VpnDirectory);
        Directory.CreateDirectory(OpenVpnToolsDirectory);
        Directory.CreateDirectory(LogsDirectory);
        Directory.CreateDirectory(UpdatesDirectory);
    }

    public string GetTodayLogFilePath() =>
        Path.Combine(LogsDirectory, $"splitconnect-{DateTime.Now:yyyy-MM-dd}.log");
}
