using CommunityToolkit.Mvvm.ComponentModel;
using SplitConnect.Core.Models;

namespace SplitConnect.App.ViewModels;

/// <summary>
/// ViewModel kartu satu profil OpenVPN (.ovpn) pada sidebar SplitConnect.
/// </summary>
public sealed partial class VpnProfileItemViewModel : ObservableObject
{
    public OpenVpnProfile Model { get; }

    public VpnProfileItemViewModel(OpenVpnProfile model)
    {
        Model = model;
    }

    public string Id => Model.Id;
    public string Name => Model.Name;
    public string RemoteSummary => string.IsNullOrWhiteSpace(Model.RemoteHost)
        ? Model.OvpnFileName
        : $"{Model.RemoteHost}:{Model.RemotePort}/{Model.Protocol.ToUpperInvariant()}";

    public string ModeLabel => Model.SplitOnlyMode ? "Split-Only" : "Full VPN";
    public string ModeBadgeColorHex => Model.SplitOnlyMode ? "#bc8cff" : "#58a6ff";

    [ObservableProperty] private OpenVpnConnectionState _state = OpenVpnConnectionState.Disconnected;
    [ObservableProperty] private string _assignedIPv4 = string.Empty;
    [ObservableProperty] private string _lastError = string.Empty;

    public bool IsActive => State is OpenVpnConnectionState.Connected or OpenVpnConnectionState.Connecting;
    public bool IsBusy => State is OpenVpnConnectionState.Connecting or OpenVpnConnectionState.Disconnecting;
    public bool HasAssignedIp => !string.IsNullOrWhiteSpace(AssignedIPv4);
    public bool HasError => State == OpenVpnConnectionState.Error && !string.IsNullOrWhiteSpace(LastError);

    public string StatusText => State switch
    {
        OpenVpnConnectionState.Connected => "CONNECTED",
        OpenVpnConnectionState.Connecting => "CONNECTING...",
        OpenVpnConnectionState.Disconnecting => "STOPPING...",
        OpenVpnConnectionState.Error => "ERROR",
        _ => "OFF"
    };

    public string StatusColorHex => State switch
    {
        OpenVpnConnectionState.Connected => "#3fb950",
        OpenVpnConnectionState.Connecting or OpenVpnConnectionState.Disconnecting => "#e3b341",
        OpenVpnConnectionState.Error => "#f85149",
        _ => "#7d8590"
    };

    public string SubtitleText => HasAssignedIp
        ? $"VPN IP {AssignedIPv4}"
        : (HasError ? LastError : RemoteSummary);

    public string ActionLabel => IsActive ? "Disconnect" : "Connect";
    public string ActionIcon => IsActive ? "stop" : "play";
    public string ActionIconHex => IsActive ? "#f85149" : "#3fb950";

    partial void OnStateChanged(OpenVpnConnectionState value)
    {
        OnPropertyChanged(nameof(IsActive));
        OnPropertyChanged(nameof(IsBusy));
        OnPropertyChanged(nameof(HasError));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(StatusColorHex));
        OnPropertyChanged(nameof(SubtitleText));
        OnPropertyChanged(nameof(ActionLabel));
        OnPropertyChanged(nameof(ActionIcon));
        OnPropertyChanged(nameof(ActionIconHex));
    }

    partial void OnAssignedIPv4Changed(string value)
    {
        OnPropertyChanged(nameof(HasAssignedIp));
        OnPropertyChanged(nameof(SubtitleText));
    }

    partial void OnLastErrorChanged(string value)
    {
        OnPropertyChanged(nameof(HasError));
        OnPropertyChanged(nameof(SubtitleText));
    }

    public void UpdateRuntimeStatus(OpenVpnRuntimeStatus status)
    {
        State = status.State;
        AssignedIPv4 = status.AssignedIPv4;
        LastError = status.LastError;
    }

    public void NotifyModelChanged()
    {
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(RemoteSummary));
        OnPropertyChanged(nameof(ModeLabel));
        OnPropertyChanged(nameof(ModeBadgeColorHex));
        OnPropertyChanged(nameof(SubtitleText));
    }
}
