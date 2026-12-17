using CommunityToolkit.Mvvm.ComponentModel;
using SplitConnect.Core.Models;

namespace SplitConnect.App.ViewModels;

/// <summary>
/// ViewModel satu antarmuka jaringan pada sidebar kiri SplitConnect.
/// </summary>
public sealed partial class AdapterItemViewModel : ObservableObject
{
    public NetworkAdapterInfo Model { get; }

    public AdapterItemViewModel(NetworkAdapterInfo model)
    {
        Model = model;
    }

    public string Id => Model.Id;
    public string Name => Model.Name;
    public string Description => Model.Description;
    public string KindLabel => Model.KindLabel;
    public bool IsUp => Model.IsUp;
    public string IPv4Address => Model.HasIPv4 ? Model.IPv4Address : "No IPv4";
    public string GatewayDisplay => Model.HasGateway ? $"GW {Model.GatewayAddress}" : "No Gateway";
    public string DnsDisplay => Model.DnsServers.Count > 0 ? $"DNS {string.Join(", ", Model.DnsServers.Take(2))}" : "DNS Auto";
    public string StatusColorHex => (Model.IsUp && Model.HasIPv4) ? "#3fb950" : "#7d8590";

    public string IconName => Model.Kind switch
    {
        AdapterKind.WiFi => Model.IsUp ? "wifi-01" : "wifi-off-01",
        AdapterKind.UsbTethering => "usb",
        AdapterKind.Vpn => "shield-check",
        _ => "network"
    };

    public string IconColorHex => Model.Kind switch
    {
        AdapterKind.WiFi => "#58a6ff",
        AdapterKind.UsbTethering => "#3fb950",
        AdapterKind.Vpn => "#bc8cff",
        _ => "#e3b341"
    };

    [ObservableProperty] private bool _isTesting;
    [ObservableProperty] private string _publicIpInfo = string.Empty;
    [ObservableProperty] private string _publicIpColorHex = "#8b949e";
    [ObservableProperty] private bool _isSelectedFilter;

    public bool HasPublicIpInfo => !string.IsNullOrWhiteSpace(PublicIpInfo);

    partial void OnPublicIpInfoChanged(string value)
    {
        OnPropertyChanged(nameof(HasPublicIpInfo));
    }
}
