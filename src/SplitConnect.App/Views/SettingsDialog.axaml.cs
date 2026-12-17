using System.Diagnostics;
using System.Net;
using Avalonia.Controls;
using Avalonia.Interactivity;
using SplitConnect.Core.Models;
using SplitConnect.Core.Storage;

namespace SplitConnect.App.Views;

public sealed partial class SettingsDialog : Window
{
    private readonly AppSettings _original;
    private readonly PortablePaths _paths;

    public SettingsDialog()
    {
        InitializeComponent();
        _original = new AppSettings();
        _paths = new PortablePaths();
    }

    public SettingsDialog(AppSettings current, PortablePaths paths)
        : this()
    {
        _original = current;
        _paths = paths;

        AutoStartRulesCheck.IsChecked = current.StartAutoStartRulesOnLaunch;
        AutoCheckUpdatesCheck.IsChecked = current.AutoCheckUpdatesOnStartup;
        EnableSystemTrayCheck.IsChecked = current.EnableSystemTray;
        MinimizeToTrayOnCloseCheck.IsChecked = current.MinimizeToTrayOnClose;
        StartMinimizedToTrayCheck.IsChecked = current.StartMinimizedToTray;
        FallbackDnsBox.Text = current.DefaultFallbackDns;
        TimeoutBox.Text = current.ConnectTimeoutMs.ToString();
        LogIndividualCheck.IsChecked = current.LogIndividualConnections;
        WriteFileLogsCheck.IsChecked = current.WriteFileLogs;

        UpdateTraySubOptionsState();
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
        if (!IPAddress.TryParse(dns, out _))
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
            ConnectTimeoutMs = timeoutMs,
            LogIndividualConnections = LogIndividualCheck.IsChecked == true,
            WriteFileLogs = WriteFileLogsCheck.IsChecked == true,
            MaxLiveLogEntries = _original.MaxLiveLogEntries,
            SidebarCollapsed = _original.SidebarCollapsed,
            LogPanelExpanded = _original.LogPanelExpanded,
            LogPanelHeight = _original.LogPanelHeight
        };

        Close(updated);
    }
}
