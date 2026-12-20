using CommunityToolkit.Mvvm.ComponentModel;
using SplitConnect.Core.Models;

namespace SplitConnect.App.ViewModels;

/// <summary>
/// ViewModel satu antarmuka jaringan pada sidebar kiri SplitConnect (navigasi master-detail).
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
    public bool IsDefault => Model.IsDefault;
    public bool IsOnline => Model.IsUp && Model.HasIPv4;
    public string WifiSsid => Model.WifiSsid;
    public bool HasWifiSsid => Model.HasWifiSsid;
    public string WifiSsidDisplay => Model.WifiSignalPercent >= 0
        ? $"{Model.WifiSsid} ({Model.WifiSignalPercent}%)"
        : Model.WifiSsid;
    public bool CanSetAsDefault => IsOnline && !IsDefault && Model.HasGateway && Model.InterfaceIndex > 0;
    public string StatusText => IsOnline ? "Online" : "Offline";
    public int InterfaceIndex => Model.InterfaceIndex;
    public bool HasInterfaceIndex => Model.InterfaceIndex > 0;
    public string InterfaceIndexDisplay => Model.InterfaceIndex > 0 ? $"IF #{Model.InterfaceIndex}" : string.Empty;
    public string IPv4Address => Model.HasIPv4 ? Model.IPv4Address : "No IPv4";
    public string GatewayDisplay => Model.HasGateway ? $"GW {Model.GatewayAddress}" : "No Gateway";
    public string DnsDisplay => Model.DnsServers.Count > 0 ? $"DNS {string.Join(", ", Model.DnsServers.Take(2))}" : "DNS Auto";
    public string StatusColorHex => IsOnline ? "#3fb950" : "#7d8590";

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
    [ObservableProperty] private bool _isSwitchingDefault;
    [ObservableProperty] private string _publicIpInfo = string.Empty;
    [ObservableProperty] private string _publicIpColorHex = "#8b949e";
    [ObservableProperty] private bool _isSelected;
    [ObservableProperty] private int _ruleCount;
    [ObservableProperty] private int _activeRuleCount;

    public bool HasPublicIpInfo => !string.IsNullOrWhiteSpace(PublicIpInfo);
    public string CardBorderHex => IsSelected ? "#58a6ff" : (IsDefault ? "#238636" : "#30363d");
    public string CardBackgroundHex => IsSelected ? "#132238" : "#0d1117";
    public string CompactSubtitleText => HasWifiSsid ? WifiSsidDisplay : Description;

    public string CompactRuleBadgeText
    {
        get
        {
            if (IsDefault)
            {
                return RuleCount == 0 ? "Auto" : $"Auto +{RuleCount}";
            }

            if (RuleCount == 0)
            {
                return "0 apps";
            }

            if (ActiveRuleCount > 0)
            {
                return $"{ActiveRuleCount}/{RuleCount} active";
            }

            return RuleCount == 1 ? "1 app" : $"{RuleCount} apps";
        }
    }

    public string RuleBadgeText
    {
        get
        {
            if (IsDefault)
            {
                return RuleCount == 0
                    ? "Auto (All OS apps)"
                    : $"Auto + {RuleCount} pinned";
            }

            if (RuleCount == 0)
            {
                return "0 apps";
            }

            string noun = RuleCount == 1 ? "app" : "apps";
            return ActiveRuleCount > 0
                ? $"{RuleCount} {noun} ({ActiveRuleCount} active)"
                : $"{RuleCount} {noun}";
        }
    }

    public string RuleBadgeColorHex
    {
        get
        {
            if (IsDefault)
            {
                return "#3fb950";
            }

            if (ActiveRuleCount > 0)
            {
                return "#58a6ff";
            }

            return RuleCount > 0 ? "#e6edf3" : "#7d8590";
        }
    }

    partial void OnPublicIpInfoChanged(string value)
    {
        OnPropertyChanged(nameof(HasPublicIpInfo));
    }

    partial void OnIsSelectedChanged(bool value)
    {
        OnPropertyChanged(nameof(CardBorderHex));
        OnPropertyChanged(nameof(CardBackgroundHex));
    }

    partial void OnRuleCountChanged(int value)
    {
        OnPropertyChanged(nameof(RuleBadgeText));
        OnPropertyChanged(nameof(CompactRuleBadgeText));
        OnPropertyChanged(nameof(RuleBadgeColorHex));
    }

    partial void OnActiveRuleCountChanged(int value)
    {
        OnPropertyChanged(nameof(RuleBadgeText));
        OnPropertyChanged(nameof(CompactRuleBadgeText));
        OnPropertyChanged(nameof(RuleBadgeColorHex));
    }
}
