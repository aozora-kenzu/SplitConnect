using SplitConnect.Core.Models;

namespace SplitConnect.App.ViewModels;

/// <summary>
/// Model notifikasi toast in-app GitHub Dark (menggantikan MessageBox OS).
/// </summary>
public sealed record ToastMessage(
    string Id,
    string Text,
    LogLevelKind Level)
{
    public string AccentHex => Level switch
    {
        LogLevelKind.Success => "#3fb950",
        LogLevelKind.Warning => "#e3b341",
        LogLevelKind.Error => "#f85149",
        _ => "#58a6ff"
    };

    public string IconName => Level switch
    {
        LogLevelKind.Success => "checkmark-circle-02",
        LogLevelKind.Warning => "alert-02",
        LogLevelKind.Error => "alert-02",
        _ => "information-circle"
    };
}

/// <summary>
/// Baris tampilan log pada panel Collapsible Live Logs.
/// </summary>
public sealed record LogLineViewModel(TrafficLogEntry Entry)
{
    public string TimestampText => Entry.TimestampUtc.ToLocalTime().ToString("HH:mm:ss");
    public string Protocol => Entry.Protocol;
    public string RuleName => string.IsNullOrWhiteSpace(Entry.RuleName) ? "SYSTEM" : Entry.RuleName;
    public string Message => Entry.Message;

    public string LevelColorHex => Entry.Level switch
    {
        LogLevelKind.Success => "#3fb950",
        LogLevelKind.Warning => "#e3b341",
        LogLevelKind.Error => "#f85149",
        LogLevelKind.Traffic => "#58a6ff",
        _ => "#8b949e"
    };
}
