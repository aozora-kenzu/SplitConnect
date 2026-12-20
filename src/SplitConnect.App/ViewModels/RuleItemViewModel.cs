using CommunityToolkit.Mvvm.ComponentModel;
using SplitConnect.Core.Models;

namespace SplitConnect.App.ViewModels;

/// <summary>
/// ViewModel kartu satu aturan routing aplikasi lengkap dengan telemetri runtime live.
/// </summary>
public sealed partial class RuleItemViewModel : ObservableObject
{
    public AppRouteRule Model { get; }

    public RuleItemViewModel(AppRouteRule model)
    {
        Model = model;
    }

    public string Id => Model.Id;
    public string Name => Model.Name;
    public AppLaunchMode LaunchMode => Model.LaunchMode;
    public string ExecutablePath => Model.ExecutablePath;
    public int LocalPort => Model.LocalPort;
    public string Socks5Endpoint => Model.Socks5Endpoint;
    public string HttpEndpoint => Model.HttpEndpoint;
    public string HostPort => Model.HostPort;
    public bool UseIsolatedProfile => Model.UseIsolatedProfile;
    public bool ShowProfileBadge => LaunchMode is AppLaunchMode.ChromiumBrowser or AppLaunchMode.FirefoxBrowser;
    public string ProfileModeLabel => UseIsolatedProfile ? "Isolated Profile" : "Main Profile";
    public string ProfileBadgeColorHex => UseIsolatedProfile ? "#58a6ff" : "#bc8cff";
    public bool UseBoundDns => Model.UseBoundDns;
    public bool AutoStartProxy => Model.AutoStartProxy;
    public string Notes => Model.Notes;
    public bool CanLaunchApp => Model.LaunchMode != AppLaunchMode.ManualProxy && !string.IsNullOrWhiteSpace(Model.ExecutablePath);

    public string LaunchModeLabel => Model.LaunchMode switch
    {
        AppLaunchMode.ChromiumBrowser => "Chromium",
        AppLaunchMode.FirefoxBrowser => "Firefox",
        AppLaunchMode.CliEnvironment => "CLI Env",
        _ => "Manual Proxy"
    };

    public string LaunchModeIcon => Model.LaunchMode switch
    {
        AppLaunchMode.ChromiumBrowser => "browser",
        AppLaunchMode.FirefoxBrowser => "globe-02",
        AppLaunchMode.CliEnvironment => "terminal",
        _ => "plug-01"
    };

    [ObservableProperty] private bool _isRunning;
    [ObservableProperty] private string _adapterDisplay = "No adapter selected";
    [ObservableProperty] private string _adapterIp = "-";
    [ObservableProperty] private bool _isAdapterOnline;
    [ObservableProperty] private long _activeConnections;
    [ObservableProperty] private long _totalConnections;
    [ObservableProperty] private string _trafficSummary = "TX 0 B  |  RX 0 B";
    [ObservableProperty] private string _lastTargetHost = string.Empty;
    [ObservableProperty] private string _publicIpBadge = string.Empty;
    [ObservableProperty] private string _publicIpAddress = string.Empty;
    [ObservableProperty] private string _publicIpLocation = string.Empty;
    [ObservableProperty] private string _publicIpIsp = string.Empty;
    [ObservableProperty] private string _publicIpDns = string.Empty;
    [ObservableProperty] private string _publicIpLatency = string.Empty;
    [ObservableProperty] private string _publicIpTypeTag = string.Empty;
    [ObservableProperty] private string _publicIpTypeColorHex = "#3fb950";
    [ObservableProperty] private string _publicIpErrorText = string.Empty;
    [ObservableProperty] private bool _isPublicIpError;
    [ObservableProperty] private bool _isTesting;
    [ObservableProperty] private bool _isSwitchingAdapter;
    [ObservableProperty] private NetworkAdapterInfo? _selectedQuickAdapter;

    public string StatusBadgeText => IsRunning ? "ACTIVE" : "STOPPED";
    public string StatusColorHex => IsRunning ? "#3fb950" : "#7d8590";
    public string AdapterStatusColorHex => IsAdapterOnline ? "#3fb950" : "#f85149";
    public string StartStopLabel => IsRunning ? "Stop" : "Start";
    public string StartStopIcon => IsRunning ? "stop" : "play";
    public string StartStopIconHex => IsRunning ? "#f85149" : "#3fb950";
    public bool HasLastTarget => !string.IsNullOrWhiteSpace(LastTargetHost);
    public bool HasPublicIp => !string.IsNullOrWhiteSpace(PublicIpBadge);
    public bool HasPublicIpResult => !string.IsNullOrWhiteSpace(PublicIpAddress) || IsPublicIpError;
    public bool ShowPublicIpDetailPanel => IsTesting || HasPublicIpResult;
    public bool HasPublicIpSuccess => !IsTesting && !IsPublicIpError && !string.IsNullOrWhiteSpace(PublicIpAddress);
    public bool HasPublicIpLocation => !string.IsNullOrWhiteSpace(PublicIpLocation);
    public bool HasPublicIpIsp => !string.IsNullOrWhiteSpace(PublicIpIsp);
    public bool HasPublicIpDns => !string.IsNullOrWhiteSpace(PublicIpDns);
    public bool HasPublicIpTypeTag => !string.IsNullOrWhiteSpace(PublicIpTypeTag);
    public string PublicIpPanelBackgroundHex => IsTesting ? "#111b2a" : (IsPublicIpError ? "#2a1215" : "#111d16");
    public string PublicIpPanelBorderHex => IsTesting ? "#1f3a5f" : (IsPublicIpError ? "#6e2629" : "#238636");
    public bool HasNotes => !string.IsNullOrWhiteSpace(Notes);

    partial void OnIsRunningChanged(bool value)
    {
        OnPropertyChanged(nameof(StatusBadgeText));
        OnPropertyChanged(nameof(StatusColorHex));
        OnPropertyChanged(nameof(StartStopLabel));
        OnPropertyChanged(nameof(StartStopIcon));
        OnPropertyChanged(nameof(StartStopIconHex));
    }

    partial void OnIsAdapterOnlineChanged(bool value)
    {
        OnPropertyChanged(nameof(AdapterStatusColorHex));
    }

    partial void OnLastTargetHostChanged(string value)
    {
        OnPropertyChanged(nameof(HasLastTarget));
    }

    partial void OnPublicIpBadgeChanged(string value)
    {
        OnPropertyChanged(nameof(HasPublicIp));
    }

    partial void OnIsTestingChanged(bool value) => NotifyPublicIpPanelProperties();
    partial void OnPublicIpAddressChanged(string value) => NotifyPublicIpPanelProperties();
    partial void OnPublicIpLocationChanged(string value) => OnPropertyChanged(nameof(HasPublicIpLocation));
    partial void OnPublicIpIspChanged(string value) => OnPropertyChanged(nameof(HasPublicIpIsp));
    partial void OnPublicIpDnsChanged(string value) => OnPropertyChanged(nameof(HasPublicIpDns));
    partial void OnPublicIpTypeTagChanged(string value) => OnPropertyChanged(nameof(HasPublicIpTypeTag));
    partial void OnIsPublicIpErrorChanged(bool value) => NotifyPublicIpPanelProperties();

    public void ApplyConnectivityTestResult(ConnectivityTestResult res)
    {
        if (res.Success)
        {
            IsPublicIpError = false;
            PublicIpErrorText = string.Empty;
            PublicIpAddress = res.PublicIp;
            PublicIpLocation = res.LocationSummary;
            PublicIpIsp = res.Isp;
            PublicIpDns = string.IsNullOrWhiteSpace(res.DnsServerUsed) ? string.Empty : $"DNS {res.DnsServerUsed}";
            PublicIpLatency = $"{res.LatencyMs} ms";

            if (res.IsProxyOrHosting.HasValue)
            {
                PublicIpTypeTag = res.IsProxyOrHosting.Value ? "VPN/DC" : "Residential";
                PublicIpTypeColorHex = res.IsProxyOrHosting.Value ? "#e3b341" : "#3fb950";
            }
            else
            {
                PublicIpTypeTag = string.Empty;
                PublicIpTypeColorHex = "#3fb950";
            }

            PublicIpBadge = $"{res.PublicIp} ({res.LatencyMs} ms)";
        }
        else
        {
            IsPublicIpError = true;
            PublicIpAddress = string.Empty;
            PublicIpLocation = string.Empty;
            PublicIpIsp = string.Empty;
            PublicIpDns = string.Empty;
            PublicIpLatency = string.Empty;
            PublicIpTypeTag = string.Empty;
            PublicIpErrorText = string.IsNullOrWhiteSpace(res.ErrorMessage) ? "Connectivity test failed" : res.ErrorMessage;
            PublicIpBadge = "Test Failed";
        }

        NotifyPublicIpPanelProperties();
    }

    public void ClearConnectivityTestResult()
    {
        IsPublicIpError = false;
        PublicIpErrorText = string.Empty;
        PublicIpAddress = string.Empty;
        PublicIpLocation = string.Empty;
        PublicIpIsp = string.Empty;
        PublicIpDns = string.Empty;
        PublicIpLatency = string.Empty;
        PublicIpTypeTag = string.Empty;
        PublicIpBadge = string.Empty;
        NotifyPublicIpPanelProperties();
    }

    private void NotifyPublicIpPanelProperties()
    {
        OnPropertyChanged(nameof(HasPublicIpResult));
        OnPropertyChanged(nameof(ShowPublicIpDetailPanel));
        OnPropertyChanged(nameof(HasPublicIpSuccess));
        OnPropertyChanged(nameof(PublicIpPanelBackgroundHex));
        OnPropertyChanged(nameof(PublicIpPanelBorderHex));
    }

    public void UpdateAdapterStatus(NetworkAdapterInfo? adapter)
    {
        if (adapter is null)
        {
            AdapterDisplay = string.IsNullOrWhiteSpace(Model.AdapterName)
                ? "Unassigned Adapter"
                : $"{Model.AdapterName} (Not Found)";
            AdapterIp = "Offline";
            IsAdapterOnline = false;
            SelectedQuickAdapter = null;
            return;
        }

        AdapterDisplay = adapter.Name;
        AdapterIp = adapter.HasIPv4 ? adapter.IPv4Address : "No IPv4";
        IsAdapterOnline = adapter.IsUp && adapter.HasIPv4;
        SelectedQuickAdapter = adapter;
    }

    public void UpdateRuntimeSnapshot(RouteRuntimeSnapshot? snapshot)
    {
        if (snapshot is null || !snapshot.IsRunning)
        {
            IsRunning = false;
            ActiveConnections = 0;
            return;
        }

        IsRunning = true;
        ActiveConnections = snapshot.ActiveConnections;
        TotalConnections = snapshot.TotalConnections;
        TrafficSummary = $"TX {FormatBytes(snapshot.BytesSent)}  |  RX {FormatBytes(snapshot.BytesReceived)}";
        LastTargetHost = snapshot.LastTargetHost;
    }

    public void NotifyModelChanged()
    {
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(LaunchMode));
        OnPropertyChanged(nameof(LaunchModeLabel));
        OnPropertyChanged(nameof(LaunchModeIcon));
        OnPropertyChanged(nameof(ExecutablePath));
        OnPropertyChanged(nameof(LocalPort));
        OnPropertyChanged(nameof(Socks5Endpoint));
        OnPropertyChanged(nameof(HttpEndpoint));
        OnPropertyChanged(nameof(HostPort));
        OnPropertyChanged(nameof(UseIsolatedProfile));
        OnPropertyChanged(nameof(ShowProfileBadge));
        OnPropertyChanged(nameof(ProfileModeLabel));
        OnPropertyChanged(nameof(ProfileBadgeColorHex));
        OnPropertyChanged(nameof(UseBoundDns));
        OnPropertyChanged(nameof(AutoStartProxy));
        OnPropertyChanged(nameof(Notes));
        OnPropertyChanged(nameof(HasNotes));
        OnPropertyChanged(nameof(CanLaunchApp));
    }

    public static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:F1} KB";
        if (bytes < 1024L * 1024 * 1024) return $"{bytes / (1024.0 * 1024):F2} MB";
        return $"{bytes / (1024.0 * 1024 * 1024):F2} GB";
    }
}
