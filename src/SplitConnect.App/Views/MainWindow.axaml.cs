using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using SplitConnect.App.ViewModels;
using SplitConnect.Core.Models;
using SplitConnect.Core.Storage;

namespace SplitConnect.App.Views;

public sealed partial class MainWindow : Window
{
    private readonly MainWindowViewModel _vm;
    private readonly PortablePaths _paths;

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

        Opened += async (_, _) => await _vm.InitializeAsync();
        Closing += (_, _) => SaveWindowState();

        _vm.LiveLogs.CollectionChanged += OnLiveLogsChanged;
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
    // Modal Actions (Add/Edit/Delete Rule, Copy Proxy, Settings, About)
    // =========================================================
    private async void OnAddRuleClick(object? sender, RoutedEventArgs e)
    {
        IReadOnlyList<NetworkAdapterInfo> adapters = _vm.GetCurrentAdapters();
        NetworkAdapterInfo? defaultAdapter = adapters.FirstOrDefault(a => a.IsUp && a.HasIPv4);

        var draft = new AppRouteRule
        {
            LocalPort = _vm.SuggestNextLocalPort(),
            AdapterId = defaultAdapter?.Id ?? string.Empty,
            AdapterName = defaultAdapter?.Name ?? string.Empty,
            UseIsolatedProfile = true,
            UseBoundDns = true
        };

        var dialog = new RuleEditorDialog(draft, adapters, isNew: true);
        AppRouteRule? result = await dialog.ShowDialog<AppRouteRule?>(this);
        if (result is not null)
        {
            _vm.AddOrUpdateRule(result, isNew: true);
        }
    }

    private async void OnEditRuleClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: RuleItemViewModel ruleVm })
        {
            return;
        }

        var dialog = new RuleEditorDialog(ruleVm.Model, _vm.GetCurrentAdapters(), isNew: false);
        AppRouteRule? result = await dialog.ShowDialog<AppRouteRule?>(this);
        if (result is not null)
        {
            _vm.AddOrUpdateRule(result, isNew: false);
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

    private async void OnOpenSettingsClick(object? sender, RoutedEventArgs e)
    {
        var dialog = new SettingsDialog(_vm.Settings, _paths);
        AppSettings? updated = await dialog.ShowDialog<AppSettings?>(this);
        if (updated is not null)
        {
            _vm.ApplySettings(updated);
        }
    }

    private async void OnOpenAboutClick(object? sender, RoutedEventArgs e)
    {
        var dialog = new AboutDialog(_vm);
        await dialog.ShowDialog(this);
    }
}
