using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using SplitConnect.Core.Models;
using SplitConnect.Core.Storage;
using SplitConnect.Core.Vpn;

namespace SplitConnect.App.Views;

public sealed partial class SettingsDialog : Window
{
    private readonly AppSettings _original;
    private readonly PortablePaths _paths;
    private readonly Action? _onOpenVpnInstalled;
    private bool _isDownloadingOpenVpn;

    public SettingsDialog()
    {
        InitializeComponent();
        _original = new AppSettings();
        _paths = new PortablePaths();
    }

    public SettingsDialog(AppSettings current, PortablePaths paths, Action? onOpenVpnInstalled = null)
        : this()
    {
        _original = current;
        _paths = paths;
        _onOpenVpnInstalled = onOpenVpnInstalled;

        AutoStartRulesCheck.IsChecked = current.StartAutoStartRulesOnLaunch;
        AutoCheckUpdatesCheck.IsChecked = current.AutoCheckUpdatesOnStartup;
        EnableSystemTrayCheck.IsChecked = current.EnableSystemTray;
        MinimizeToTrayOnCloseCheck.IsChecked = current.MinimizeToTrayOnClose;
        StartMinimizedToTrayCheck.IsChecked = current.StartMinimizedToTray;
        FallbackDnsBox.Text = current.DefaultFallbackDns;
        TimeoutBox.Text = current.ConnectTimeoutMs.ToString();
        LogIndividualCheck.IsChecked = current.LogIndividualConnections;
        WriteFileLogsCheck.IsChecked = current.WriteFileLogs;
        ForceSmoothAnimationsCheck.IsChecked = current.ForceSmoothAnimations;
        CustomOpenVpnBox.Text = current.CustomOpenVpnExecutablePath;

        UpdateTraySubOptionsState();
        RefreshOpenVpnStatus();
    }

    private void RefreshOpenVpnStatus()
    {
        var vpn = new OpenVpnService(_paths);
        OpenVpnBinaryInfo info = vpn.DetectOpenVpnBinary(CustomOpenVpnBox.Text);
        if (info.IsFullyReady)
        {
            OpenVpnStatusText.Text = $"Ready ({info.SourceLabel} · {info.DriverSummary}): {info.ExecutablePath}";
            OpenVpnStatusText.Foreground = Brush.Parse("#3fb950");
            DownloadOpenVpnBtn.IsVisible = false;
        }
        else if (info.IsAvailable)
        {
            OpenVpnStatusText.Text = "Binary ready, but Windows virtual adapter driver (TAP-Windows6 / Wintun) is not installed yet.";
            OpenVpnStatusText.Foreground = Brush.Parse("#e3b341");
            DownloadOpenVpnBtnText.Text = "Install Driver";
            DownloadOpenVpnBtn.IsVisible = true;
        }
        else
        {
            OpenVpnStatusText.Text = "Not found. Click 'Download Portable + Driver' for official OpenVPN 2.6.22 + Wintun/TAP drivers.";
            OpenVpnStatusText.Foreground = Brush.Parse("#e3b341");
            DownloadOpenVpnBtnText.Text = "Download Portable + Driver";
            DownloadOpenVpnBtn.IsVisible = true;
        }
    }

    private async void OnDownloadOpenVpnClick(object? sender, RoutedEventArgs e)
    {
        if (_isDownloadingOpenVpn)
        {
            return;
        }

        _isDownloadingOpenVpn = true;
        DownloadOpenVpnBtn.IsEnabled = false;
        OpenVpnDownloadBar.Value = 0;
        OpenVpnDownloadBar.IsVisible = true;
        OpenVpnStatusText.Foreground = Brush.Parse("#58a6ff");

        var progress = new Progress<OpenVpnDownloadProgress>(p =>
        {
            Dispatcher.UIThread.Post(() =>
            {
                OpenVpnDownloadBar.Value = p.Percent;
                OpenVpnStatusText.Text = p.StageMessage;
            });
        });

        try
        {
            var vpn = new OpenVpnService(_paths);
            OpenVpnBinaryInfo info = vpn.DetectOpenVpnBinary(CustomOpenVpnBox.Text);
            var downloader = new OpenVpnPortableDownloader(_paths);
            var (success, message) = !info.IsAvailable
                ? await downloader.DownloadAndSetupFullPortableAsync(installDriverIfMissing: true, progress)
                : await downloader.InstallVirtualDriversAsync(progress);

            if (success)
            {
                RefreshOpenVpnStatus();
                _onOpenVpnInstalled?.Invoke();
            }
            else
            {
                OpenVpnStatusText.Text = message;
                OpenVpnStatusText.Foreground = Brush.Parse("#f85149");
            }
        }
        finally
        {
            _isDownloadingOpenVpn = false;
            OpenVpnDownloadBar.IsVisible = false;
            DownloadOpenVpnBtn.IsEnabled = true;
        }
    }

    private async void OnBrowseOpenVpnClick(object? sender, RoutedEventArgs e)
    {
        IReadOnlyList<IStorageFile> files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Select openvpn.exe Executable",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("OpenVPN Executable") { Patterns = ["openvpn.exe", "*.exe"] },
                FilePickerFileTypes.All
            ]
        });

        if (files.Count > 0)
        {
            CustomOpenVpnBox.Text = files[0].Path.LocalPath;
            RefreshOpenVpnStatus();
        }
    }

    private void OnOpenToolsFolderClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            _paths.EnsureDirectoriesExist();
            Process.Start(new ProcessStartInfo
            {
                FileName = _paths.OpenVpnToolsDirectory,
                UseShellExecute = true
            });
        }
        catch
        {
            // Abaikan jika Explorer gagal dibuka
        }
    }

    private void OnEnableSystemTrayChanged(object? sender, RoutedEventArgs e)
    {
        UpdateTraySubOptionsState();
    }

    private void UpdateTraySubOptionsState()
    {
        bool trayEnabled = EnableSystemTrayCheck.IsChecked == true;
        MinimizeToTrayOnCloseCheck.IsEnabled = trayEnabled;
        StartMinimizedToTrayCheck.IsEnabled = trayEnabled;
    }

    private void OnOpenDataFolderClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            _paths.EnsureDirectoriesExist();
            Process.Start(new ProcessStartInfo
            {
                FileName = _paths.DataDirectory,
                UseShellExecute = true
            });
        }
        catch
        {
            // Abaikan jika Explorer gagal dibuka
        }
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(null);

    private void OnSaveClick(object? sender, RoutedEventArgs e)
    {
        string dns = (FallbackDnsBox.Text ?? "1.1.1.1").Trim();
        if (!IPAddress.TryParse(dns, out IPAddress? parsedDns) ||
            parsedDns.AddressFamily != AddressFamily.InterNetwork ||
            IPAddress.IsLoopback(parsedDns))
        {
            dns = "1.1.1.1";
        }

        if (!int.TryParse((TimeoutBox.Text ?? "10000").Trim(), out int timeoutMs))
        {
            timeoutMs = 10000;
        }
        timeoutMs = Math.Clamp(timeoutMs, 2000, 60000);

        bool enableTray = EnableSystemTrayCheck.IsChecked == true;

        var updated = new AppSettings
        {
            AutoCheckUpdatesOnStartup = AutoCheckUpdatesCheck.IsChecked == true,
            StartAutoStartRulesOnLaunch = AutoStartRulesCheck.IsChecked == true,
            EnableSystemTray = enableTray,
            MinimizeToTrayOnClose = enableTray && MinimizeToTrayOnCloseCheck.IsChecked == true,
            StartMinimizedToTray = enableTray && StartMinimizedToTrayCheck.IsChecked == true,
            DefaultFallbackDns = dns,
            CustomOpenVpnExecutablePath = (CustomOpenVpnBox.Text ?? string.Empty).Trim().Trim('"'),
            ConnectTimeoutMs = timeoutMs,
            LogIndividualConnections = LogIndividualCheck.IsChecked == true,
            WriteFileLogs = WriteFileLogsCheck.IsChecked == true,
            ForceSmoothAnimations = ForceSmoothAnimationsCheck.IsChecked == true,
            MaxLiveLogEntries = _original.MaxLiveLogEntries,
            SidebarCollapsed = _original.SidebarCollapsed,
            LogPanelExpanded = _original.LogPanelExpanded,
            VpnPanelExpanded = _original.VpnPanelExpanded,
            LogPanelHeight = _original.LogPanelHeight
        };

        Close(updated);
    }
}
