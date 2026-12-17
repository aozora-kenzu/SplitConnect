using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using SplitConnect.App.ViewModels;
using SplitConnect.Core.Models;

namespace SplitConnect.App.Views;

public sealed partial class AboutDialog : Window
{
    private const string GitHubProfileUrl = "https://github.com/aozora-kenzu";
    private const string TelegramUrl = "https://t.me/AozoraKZ";

    private readonly MainWindowViewModel? _vm;
    private UpdateCheckResult? _currentUpdate;

    public AboutDialog()
    {
        InitializeComponent();
    }

    public AboutDialog(MainWindowViewModel vm)
        : this()
    {
        _vm = vm;
        VersionBadgeText.Text = $"v{vm.AppVersion}";
        MetaVersion.Text = vm.AppVersion;
        MetaGitHub.Text = $"https://github.com/{Core.Updates.GitHubUpdateService.RepoOwner}/{Core.Updates.GitHubUpdateService.RepoName}";
        MetaAppFolder.Text = vm.Paths.AppDirectory;
        MetaDataFolder.Text = vm.Paths.DataDirectory;

        if (vm.LatestUpdate is not null)
        {
            ApplyUpdateResult(vm.LatestUpdate);
        }
    }

    private async void OnCheckUpdatesClick(object? sender, RoutedEventArgs e)
    {
        if (_vm is null)
        {
            return;
        }

        CheckUpdateBtn.IsEnabled = false;
        UpdateStatusText.Text = "Checking GitHub Releases...";
        try
        {
            UpdateCheckResult result = await _vm.UpdateService.CheckForUpdatesAsync(_vm.AppVersion);
            _vm.LatestUpdate = result;
            _vm.HasUpdateBadge = result.IsUpdateAvailable;
            ApplyUpdateResult(result);
        }
        finally
        {
            CheckUpdateBtn.IsEnabled = true;
        }
    }

    private void ApplyUpdateResult(UpdateCheckResult result)
    {
        _currentUpdate = result;
        if (!string.IsNullOrWhiteSpace(result.ErrorMessage))
        {
            UpdateStatusText.Text = $"Check info: {result.ErrorMessage}";
            InstallUpdateBtn.IsVisible = false;
            return;
        }

        if (result.IsUpdateAvailable)
        {
            UpdateStatusText.Text = $"Update available: v{result.LatestVersion} (current v{result.CurrentVersion}). Portable data/ will be kept intact.";
            InstallUpdateBtn.IsVisible = !string.IsNullOrWhiteSpace(result.ExeDownloadUrl);
        }
        else
        {
            UpdateStatusText.Text = $"You are up to date (v{result.CurrentVersion}).";
            InstallUpdateBtn.IsVisible = false;
        }
    }

    private async void OnInstallUpdateClick(object? sender, RoutedEventArgs e)
    {
        if (_vm is null || _currentUpdate is null)
        {
            return;
        }

        string? currentExe = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(currentExe) || !currentExe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            UpdateStatusText.Text = "Self-update is only supported when running from the published portable SplitConnect.exe.";
            return;
        }

        CheckUpdateBtn.IsEnabled = false;
        InstallUpdateBtn.IsEnabled = false;
        UpdateProgressBar.IsVisible = true;
        UpdateProgressBar.Value = 0;
        UpdateStatusText.Text = $"Downloading SplitConnect v{_currentUpdate.LatestVersion}...";

        var progress = new Progress<double>(p =>
        {
            Dispatcher.UIThread.Post(() => UpdateProgressBar.Value = p * 100.0);
        });

        var (success, message) = await _vm.UpdateService.DownloadAndStageUpdateAsync(
            _currentUpdate,
            currentExe,
            progress);

        UpdateStatusText.Text = message;
        if (success)
        {
            App.HideTrayIconForExit();
            await _vm.ShutdownAsync();
            Program.ReleaseSingleInstance();
            Environment.Exit(0);
        }
        else
        {
            CheckUpdateBtn.IsEnabled = true;
            InstallUpdateBtn.IsEnabled = true;
            UpdateProgressBar.IsVisible = false;
        }
    }

    private void OnGitHubProfileClick(object? sender, RoutedEventArgs e) => OpenExternalUrl(GitHubProfileUrl);
    private void OnTelegramClick(object? sender, RoutedEventArgs e) => OpenExternalUrl(TelegramUrl);
    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();

    private static void OpenExternalUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
        }
        catch
        {
            // Abaikan jika browser default tidak merespons
        }
    }
}
