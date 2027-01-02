using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using SplitConnect.App.ViewModels;
using SplitConnect.Core.Models;
using SplitConnect.Core.Storage;
using SplitConnect.Core.Vpn;

namespace SplitConnect.App.Views;

public sealed partial class MainWindow : Window
{
    private readonly MainWindowViewModel _vm;
    private readonly PortablePaths _paths;
    private bool _allowRealClose;

    public MainWindow()
    {
        InitializeComponent();
        _paths = new PortablePaths();
        _vm = new MainWindowViewModel(_paths);
        DataContext = _vm;
    }

    public MainWindow(MainWindowViewModel vm, PortablePaths paths)
    {
        InitializeComponent();
        _vm = vm;
        _paths = paths;
        DataContext = _vm;

        RestoreWindowState();
        Classes.Set("smooth-animations", _vm.Settings.ForceSmoothAnimations);

        _vm.SettingsApplied += updated =>
        {
            Dispatcher.UIThread.Post(() =>
                Classes.Set("smooth-animations", updated.ForceSmoothAnimations));
        };

        Opened += async (_, _) => await _vm.InitializeAsync();
        Closing += OnWindowClosing;

        _vm.LiveLogs.CollectionChanged += OnLiveLogsChanged;
    }

    public void AllowRealClose() => _allowRealClose = true;

    public void ShowAndActivate()
    {
        if (!IsVisible)
        {
            Show();
        }

        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        Activate();
        Topmost = true;
        Topmost = false;
    }

    private void OnWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        SaveWindowState();

        bool shouldMinimizeToTray = !_allowRealClose &&
            _vm.Settings.EnableSystemTray &&
            _vm.Settings.MinimizeToTrayOnClose &&
            e.CloseReason is not WindowCloseReason.ApplicationShutdown and not WindowCloseReason.OSShutdown;

        if (shouldMinimizeToTray)
        {
            e.Cancel = true;
            Hide();
            _vm.LogMinimizedToTray();
        }
    }

    private void OnLiveLogsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Add && _vm.LiveLogs.Count > 0 && _vm.IsLogPanelExpanded)
        {
            LogsListBox.ScrollIntoView(_vm.LiveLogs[^1]);
        }
    }

    private void RestoreWindowState()
    {
        WindowStateModel? saved = _vm.Storage.LoadWindowState();
        if (saved is null)
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            return;
        }

        double w = Math.Clamp(saved.Width, MinWidth, 3840);
        double h = Math.Clamp(saved.Height, MinHeight, 2160);
        Width = w;
        Height = h;

        // Validasi posisi terhadap monitor aktif agar jendela tidak pernah muncul di luar layar
        bool visibleOnAnyScreen = Screens.All.Any(s =>
            saved.X >= s.WorkingArea.X - 60 &&
            saved.X <= s.WorkingArea.X + s.WorkingArea.Width - 100 &&
            saved.Y >= s.WorkingArea.Y - 20 &&
            saved.Y <= s.WorkingArea.Y + s.WorkingArea.Height - 80);

        if (visibleOnAnyScreen)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Position = new PixelPoint(saved.X, saved.Y);
        }
        else
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        if (saved.IsMaximized)
        {
            WindowState = WindowState.Maximized;
        }
    }

    private void SaveWindowState()
    {
        try
        {
            bool isMax = WindowState == WindowState.Maximized;
            var state = new WindowStateModel
            {
                X = Position.X,
                Y = Position.Y,
                Width = isMax ? Math.Max(Width, 1280) : Width,
                Height = isMax ? Math.Max(Height, 800) : Height,
                IsMaximized = isMax
            };
            _vm.Storage.SaveWindowState(state);
        }
        catch
        {
            // Abaikan error penyimpanan state saat shutdown
        }
    }

    // =========================================================
    // Custom Frameless Titlebar Interactions
    // =========================================================
    private void OnTitleBarPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            BeginMoveDrag(e);
        }
    }

    private void OnTitleBarDoubleTapped(object? sender, TappedEventArgs e) => ToggleMaximize();

    private void OnMinimizeClick(object? sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void OnMaximizeRestoreClick(object? sender, RoutedEventArgs e) => ToggleMaximize();
    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();

    private void ToggleMaximize()
    {
        WindowState = WindowState == WindowState.Maximized
            ? WindowState.Normal
            : WindowState.Maximized;
    }

    // =========================================================
    // Sidebar Adapter Selection & Modal Actions
    // =========================================================
    private void OnAdapterCardPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.Handled || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            return;
        }

        if (sender is Border { Tag: AdapterItemViewModel adapterVm })
        {
            _vm.SelectAdapter(adapterVm);
        }
    }

    private async void OnAddRuleClick(object? sender, RoutedEventArgs e)
    {
        IReadOnlyList<NetworkAdapterInfo> adapters = _vm.GetCurrentAdapters();
        NetworkAdapterInfo? preferredAdapter = _vm.GetPreferredAdapterForNewRule();

        var draft = new AppRouteRule
        {
            LocalPort = _vm.SuggestNextLocalPort(),
            AdapterId = preferredAdapter?.Id ?? string.Empty,
            AdapterName = preferredAdapter?.Name ?? string.Empty,
            UseIsolatedProfile = true,
            UseBoundDns = true
        };

        var dialog = new RuleEditorDialog(draft, adapters, isNew: true, _vm.GetCurrentRules());
        AppRouteRule? result = await dialog.ShowDialog<AppRouteRule?>(this);
        if (result is not null)
        {
            await _vm.AddOrUpdateRuleAsync(result, isNew: true);
        }
    }

    private async void OnEditRuleClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: RuleItemViewModel ruleVm })
        {
            return;
        }

        var dialog = new RuleEditorDialog(ruleVm.Model, _vm.GetCurrentAdapters(), isNew: false, _vm.GetCurrentRules());
        AppRouteRule? result = await dialog.ShowDialog<AppRouteRule?>(this);
        if (result is not null)
        {
            await _vm.AddOrUpdateRuleAsync(result, isNew: false);
        }
    }

    private async void OnDeleteRuleClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: RuleItemViewModel ruleVm })
        {
            return;
        }

        var confirm = new ConfirmDialog(
            "Delete Route Rule",
            $"Remove '{ruleVm.Name}' (port {ruleVm.LocalPort})? Any active proxy for this rule will be stopped. Your portable profile files in data/profiles/ will not be deleted.",
            confirmLabel: "Delete Rule",
            isDanger: true);

        bool approved = await confirm.ShowDialog<bool>(this);
        if (approved)
        {
            await _vm.DeleteRuleAsync(ruleVm);
        }
    }

    private async void OnCopyProxyClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: RuleItemViewModel ruleVm } || Clipboard is null)
        {
            return;
        }

        await Clipboard.SetTextAsync(ruleVm.Socks5Endpoint);
        _vm.ShowToast($"Copied '{ruleVm.Socks5Endpoint}' (also supports HTTP CONNECT on port {ruleVm.LocalPort}).", LogLevelKind.Success);
    }

    private async void OnQuickAdapterSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_vm.IsSyncingQuickAdapters)
        {
            return;
        }

        if (sender is not ComboBox { Tag: RuleItemViewModel ruleVm, SelectedItem: NetworkAdapterInfo chosen })
        {
            return;
        }

        if (string.Equals(chosen.Id, ruleVm.Model.AdapterId, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(chosen.Name, ruleVm.Model.AdapterName, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        await _vm.QuickSwitchRuleAdapterAsync(ruleVm, chosen);
    }

    private async void OnOpenSettingsClick(object? sender, RoutedEventArgs e)
    {
        var dialog = new SettingsDialog(_vm.Settings, _paths, onOpenVpnInstalled: () => _vm.RefreshOpenVpnBinaryStatus());
        AppSettings? updated = await dialog.ShowDialog<AppSettings?>(this);
        if (updated is not null)
        {
            _vm.ApplySettings(updated);
        }
        else
        {
            _vm.RefreshOpenVpnBinaryStatus();
        }
    }

    private async void OnOpenAboutClick(object? sender, RoutedEventArgs e)
    {
        var dialog = new AboutDialog(_vm);
        await dialog.ShowDialog(this);
    }

    private async void OnImportVpnClick(object? sender, RoutedEventArgs e)
    {
        var draft = new OpenVpnProfile
        {
            SplitOnlyMode = true,
            SplitRouteMetric = 500,
            UseWintun = false
        };

        var dialog = new OpenVpnProfileDialog(
            draft,
            _vm.VpnService,
            _paths,
            _vm.Settings,
            isNew: true,
            onBinaryInstalled: () => _vm.RefreshOpenVpnBinaryStatus());
        OpenVpnProfileDialogResult? result = await dialog.ShowDialog<OpenVpnProfileDialogResult?>(this);
        _vm.RefreshOpenVpnBinaryStatus();
        if (result is not null)
        {
            _vm.AddOrUpdateVpnProfile(result.Profile, result.ImportedSourceOvpnPath, isNew: true);
        }
    }

    private async void OnEditVpnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: VpnProfileItemViewModel vpnVm })
        {
            return;
        }

        var dialog = new OpenVpnProfileDialog(
            vpnVm.Model,
            _vm.VpnService,
            _paths,
            _vm.Settings,
            isNew: false,
            onBinaryInstalled: () => _vm.RefreshOpenVpnBinaryStatus());
        OpenVpnProfileDialogResult? result = await dialog.ShowDialog<OpenVpnProfileDialogResult?>(this);
        _vm.RefreshOpenVpnBinaryStatus();
        if (result is not null)
        {
            _vm.AddOrUpdateVpnProfile(result.Profile, result.ImportedSourceOvpnPath, isNew: false);
        }
    }

    private async void OnDeleteVpnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: VpnProfileItemViewModel vpnVm })
        {
            return;
        }

        var confirm = new ConfirmDialog(
            "Delete OpenVPN Profile",
            $"Remove '{vpnVm.Name}' and delete its imported .ovpn file from data/vpn/? Active connections for this profile will be disconnected.",
            confirmLabel: "Delete Profile",
            isDanger: true);

        bool approved = await confirm.ShowDialog<bool>(this);
        if (approved)
        {
            await _vm.DeleteVpnProfileAsync(vpnVm);
        }
    }

    private async void OnToggleVpnConnectionClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: VpnProfileItemViewModel vpnVm })
        {
            return;
        }

        if (_vm.VpnService.IsConnectedOrConnecting(vpnVm.Id))
        {
            await _vm.ToggleVpnConnectionAsync(vpnVm);
            return;
        }

        OpenVpnBinaryInfo info = _vm.VpnService.DetectOpenVpnBinary(_vm.Settings.CustomOpenVpnExecutablePath);
        if (!info.IsFullyReady)
        {
            string message = !info.IsAvailable
                ? "OpenVPN portable binary and Windows virtual adapter drivers (TAP-Windows6 + Wintun) are not set up yet. Download and install them automatically now? (One-time UAC prompt for the driver.)"
                : "Windows does not have an OpenVPN virtual adapter driver (TAP-Windows6 / Wintun) installed yet. Install the official drivers automatically now? (One-time UAC prompt, no OpenVPN GUI bloat.)";

            var confirm = new ConfirmDialog(
                "Install OpenVPN Virtual Driver",
                message,
                confirmLabel: "Install Now",
                isDanger: false);

            bool approved = await confirm.ShowDialog<bool>(this);
            if (!approved)
            {
                return;
            }

            await _vm.InstallOpenVpnPortableOrDriverAsync();
            if (!_vm.VpnService.DetectOpenVpnBinary(_vm.Settings.CustomOpenVpnExecutablePath).IsFullyReady)
            {
                return;
            }
        }

        await _vm.ToggleVpnConnectionAsync(vpnVm);
    }
}
