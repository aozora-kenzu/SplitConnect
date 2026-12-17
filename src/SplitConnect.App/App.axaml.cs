using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;
using Avalonia.Threading;
using SplitConnect.App.ViewModels;
using SplitConnect.App.Views;
using SplitConnect.Core.Models;
using SplitConnect.Core.Storage;

namespace SplitConnect.App;

public sealed partial class App : Application
{
    private TrayIcon? _trayIcon;
    private NativeMenuItem? _trayStatusItem;
    private bool _isExiting;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var paths = new PortablePaths();
            var vm = new MainWindowViewModel(paths);
            var window = new MainWindow(vm, paths);

            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;

            void ShowMainWindow(bool showAlreadyRunningToast = false)
            {
                if (desktop.MainWindow is null)
                {
                    desktop.MainWindow = window;
                }

                window.ShowAndActivate();
                if (showAlreadyRunningToast)
                {
                    vm.ShowToast("SplitConnect is already running in this portable folder.", LogLevelKind.Info);
                }
            }

            async void ExitApplication()
            {
                if (_isExiting)
                {
                    return;
                }
                _isExiting = true;

                HideTrayIcon();
                window.AllowRealClose();
                await vm.ShutdownAsync();
                desktop.Shutdown();
            }

            InitializeSystemTray(vm, ShowMainWindow, ExitApplication);

            vm.SettingsApplied += updated =>
            {
                Dispatcher.UIThread.Post(() =>
                {
                    if (_trayIcon is not null)
                    {
                        _trayIcon.IsVisible = updated.EnableSystemTray;
                    }
                });
            };

            vm.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(MainWindowViewModel.ActiveSummaryText))
                {
                    Dispatcher.UIThread.Post(() => UpdateTrayStatus(vm));
                }
            };

            window.Closed += (_, _) =>
            {
                if (!_isExiting)
                {
                    ExitApplication();
                }
            };

            desktop.ShutdownRequested += (_, _) =>
            {
                _isExiting = true;
                HideTrayIcon();
                try
                {
                    vm.ShutdownAsync().Wait(TimeSpan.FromSeconds(2));
                }
                catch
                {
                    // Abaikan timeout saat proses shutdown OS
                }
            };

            bool startInTray = vm.Settings.EnableSystemTray && vm.Settings.StartMinimizedToTray;
            if (startInTray)
            {
                // Mulai di System Tray tanpa menampilkan jendela; tetap jalankan auto-start rules & cek update
                _ = vm.InitializeAsync();
            }
            else
            {
                desktop.MainWindow = window;
            }

            // Dengarkan sinyal aktivasi dari instance kedua (single-instance portable)
            Program.RegisterActivationCallback(() =>
            {
                Dispatcher.UIThread.Post(() => ShowMainWindow(showAlreadyRunningToast: true));
            });
        }

        base.OnFrameworkInitializationCompleted();
    }

    private void InitializeSystemTray(
        MainWindowViewModel vm,
        Action<bool> showMainWindow,
        Action exitApplication)
    {
        WindowIcon? icon = null;
        try
        {
            using Stream iconStream = AssetLoader.Open(new Uri("avares://SplitConnect/Assets/favicon.ico"));
            icon = new WindowIcon(iconStream);
        }
        catch
        {
            // Fallback jika ikon resource tidak dapat dimuat
        }

        var openItem = new NativeMenuItem("Open SplitConnect");
        openItem.Click += (_, _) => showMainWindow(false);

        _trayStatusItem = new NativeMenuItem($"Status: {vm.ActiveSummaryText}")
        {
            IsEnabled = false
        };

        var startAllItem = new NativeMenuItem("Start All Routes");
        startAllItem.Click += (_, _) => _ = vm.StartAllRoutesGlobalAsync();

        var stopAllItem = new NativeMenuItem("Stop All Routes");
        stopAllItem.Click += (_, _) => _ = vm.StopAllRoutesGlobalAsync();

        var exitItem = new NativeMenuItem("Exit SplitConnect");
        exitItem.Click += (_, _) => exitApplication();

        var menu = new NativeMenu();
        menu.Items.Add(openItem);
        menu.Items.Add(new NativeMenuItemSeparator());
        menu.Items.Add(_trayStatusItem);
        menu.Items.Add(startAllItem);
        menu.Items.Add(stopAllItem);
        menu.Items.Add(new NativeMenuItemSeparator());
        menu.Items.Add(exitItem);

        _trayIcon = new TrayIcon
        {
            Icon = icon,
            ToolTipText = $"SplitConnect — {vm.ActiveSummaryText}",
            Menu = menu,
            IsVisible = vm.Settings.EnableSystemTray
        };
        _trayIcon.Clicked += (_, _) => showMainWindow(false);

        TrayIcon.SetIcons(this, new TrayIcons { _trayIcon });
    }

    private void UpdateTrayStatus(MainWindowViewModel vm)
    {
        if (_trayIcon is not null)
        {
            _trayIcon.ToolTipText = $"SplitConnect — {vm.ActiveSummaryText}";
        }

        if (_trayStatusItem is not null)
        {
            _trayStatusItem.Header = $"Status: {vm.ActiveSummaryText}";
        }
    }

    public void HideTrayIcon()
    {
        if (_trayIcon is not null)
        {
            _trayIcon.IsVisible = false;
            _trayIcon.Dispose();
            _trayIcon = null;
        }
    }

    public static void HideTrayIconForExit()
    {
        if (Current is App app)
        {
            app.HideTrayIcon();
        }
    }
}
