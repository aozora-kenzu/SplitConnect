using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using SplitConnect.Core.Models;
using SplitConnect.Core.Security;
using SplitConnect.Core.Storage;
using SplitConnect.Core.Vpn;

namespace SplitConnect.App.Views;

public sealed record OpenVpnProfileDialogResult(OpenVpnProfile Profile, string? ImportedSourceOvpnPath);

public sealed partial class OpenVpnProfileDialog : Window
{
    private readonly OpenVpnProfile _workingCopy;
    private readonly OpenVpnService _vpnService;
    private readonly PortablePaths _paths;
    private readonly AppSettings _settings;
    private readonly Action? _onBinaryInstalled;
    private readonly bool _isNew;
    private string? _selectedSourceOvpnPath;
    private bool _isDownloading;

    public OpenVpnProfileDialog()
    {
        InitializeComponent();
        _workingCopy = new OpenVpnProfile();
        _paths = new PortablePaths();
        _settings = new AppSettings();
        _vpnService = new OpenVpnService(_paths);
    }

    public OpenVpnProfileDialog(
        OpenVpnProfile profile,
        OpenVpnService vpnService,
        PortablePaths paths,
        AppSettings settings,
        bool isNew,
        Action? onBinaryInstalled = null)
        : this()
    {
        _workingCopy = profile.Clone();
        _vpnService = vpnService;
        _paths = paths;
        _settings = settings;
        _isNew = isNew;
        _onBinaryInstalled = onBinaryInstalled;

        DialogTitle.Text = isNew ? "Import OpenVPN Profile (.ovpn)" : $"Edit OpenVPN — {profile.Name}";
        SaveButton.Content = isNew ? "Import Profile" : "Save Changes";

        RefreshBinaryBanner();

        if (!isNew && !string.IsNullOrWhiteSpace(_workingCopy.OvpnFileName))
        {
            OvpnPathBox.Text = _workingCopy.OvpnFileName;
            ShowParsedMeta(_workingCopy.RemoteHost, _workingCopy.RemotePort, _workingCopy.Protocol, _workingCopy.RequiresAuthUserPass);
        }

        NameBox.Text = _workingCopy.Name;
        UsernameBox.Text = _workingCopy.Username;
        if (!string.IsNullOrEmpty(_workingCopy.ProtectedPassword))
        {
            PasswordBox.PlaceholderText = "Saved securely (DPAPI) — leave blank to keep";
        }

        SplitOnlyCheck.IsChecked = _workingCopy.SplitOnlyMode;
        UseWintunCheck.IsChecked = _workingCopy.UseWintun;
        ExtraArgsBox.Text = _workingCopy.ExtraOpenVpnArgs;
        NotesBox.Text = _workingCopy.Notes;
    }

    private void RefreshBinaryBanner()
    {
        OpenVpnBinaryInfo binary = _vpnService.DetectOpenVpnBinary(_settings.CustomOpenVpnExecutablePath);
        if (binary.IsFullyReady)
        {
            BinaryStatusText.Text = $"OpenVPN ready ({binary.SourceLabel} · {binary.DriverSummary}): {binary.ExecutablePath}";
            BinaryStatusText.Foreground = Brush.Parse("#3fb950");
            BinaryBanner.BorderBrush = Brush.Parse("#238636");
            DownloadPortableBtn.IsVisible = false;
            OpenToolsBtn.IsVisible = false;
        }
        else if (binary.IsAvailable)
        {
            BinaryStatusText.Text = "OpenVPN binary is ready, but Windows virtual adapter driver (TAP-Windows6 / Wintun) is not installed yet.";
            BinaryStatusText.Foreground = Brush.Parse("#e3b341");
            BinaryBanner.BorderBrush = Brush.Parse("#9e6a03");
            DownloadPortableBtnText.Text = "Install Driver";
            DownloadPortableBtn.IsVisible = true;
            OpenToolsBtn.IsVisible = true;
        }
        else
        {
            BinaryStatusText.Text = "OpenVPN binary & virtual driver not found. Click to download official OpenVPN 2.6.22 + Wintun/TAP drivers (SHA-256 verified, no GUI bloat).";
            BinaryStatusText.Foreground = Brush.Parse("#e3b341");
            BinaryBanner.BorderBrush = Brush.Parse("#9e6a03");
            DownloadPortableBtnText.Text = "Download Portable + Driver";
            DownloadPortableBtn.IsVisible = true;
            OpenToolsBtn.IsVisible = true;
        }
    }

    private async void OnDownloadPortableClick(object? sender, RoutedEventArgs e)
    {
        if (_isDownloading)
        {
            return;
        }

        _isDownloading = true;
        ErrorText.IsVisible = false;
        DownloadPortableBtn.IsEnabled = false;
        OpenToolsBtn.IsEnabled = false;
        SaveButton.IsEnabled = false;
        DownloadProgressBar.Value = 0;
        DownloadProgressBar.IsVisible = true;
        BinaryStatusText.Foreground = Brush.Parse("#58a6ff");
        BinaryBanner.BorderBrush = Brush.Parse("#1f3a5f");

        var progress = new Progress<OpenVpnDownloadProgress>(p =>
        {
            Dispatcher.UIThread.Post(() =>
            {
                DownloadProgressBar.Value = p.Percent;
                BinaryStatusText.Text = p.StageMessage;
            });
        });

        try
        {
            OpenVpnBinaryInfo binary = _vpnService.DetectOpenVpnBinary(_settings.CustomOpenVpnExecutablePath);
            var downloader = new OpenVpnPortableDownloader(_paths);
            var (success, message) = !binary.IsAvailable
                ? await downloader.DownloadAndSetupFullPortableAsync(installDriverIfMissing: true, progress)
                : await downloader.InstallVirtualDriversAsync(progress);

            if (success)
            {
                RefreshBinaryBanner();
                _onBinaryInstalled?.Invoke();
            }
            else
            {
                RefreshBinaryBanner();
                ShowError(message);
            }
        }
        finally
        {
            _isDownloading = false;
            DownloadProgressBar.IsVisible = false;
            DownloadPortableBtn.IsEnabled = true;
            OpenToolsBtn.IsEnabled = true;
            SaveButton.IsEnabled = true;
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
            // Abaikan bila Explorer gagal dibuka
        }
    }

    private async void OnBrowseOvpnClick(object? sender, RoutedEventArgs e)
    {
        IReadOnlyList<IStorageFile> files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Select OpenVPN Configuration File (.ovpn)",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("OpenVPN Profiles") { Patterns = ["*.ovpn", "*.conf"] },
                FilePickerFileTypes.All
            ]
        });

        if (files.Count == 0)
        {
            return;
        }

        string localPath = files[0].Path.LocalPath;
        _selectedSourceOvpnPath = localPath;
        OvpnPathBox.Text = localPath;

        if (string.IsNullOrWhiteSpace(NameBox.Text))
        {
            NameBox.Text = Path.GetFileNameWithoutExtension(localPath);
        }

        try
        {
            string content = File.ReadAllText(localPath);
            OvpnMetadata meta = OpenVpnService.ParseOvpnMetadata(content);
            _workingCopy.RemoteHost = meta.RemoteHost;
            _workingCopy.RemotePort = meta.RemotePort;
            _workingCopy.Protocol = meta.Protocol;
            _workingCopy.RequiresAuthUserPass = meta.RequiresAuthUserPass;
            ShowParsedMeta(meta.RemoteHost, meta.RemotePort, meta.Protocol, meta.RequiresAuthUserPass);
        }
        catch (Exception ex)
        {
            ShowError($"Could not read .ovpn file: {ex.Message}");
        }
    }

    private void ShowParsedMeta(string host, int port, string proto, bool requiresAuth)
    {
        string remote = string.IsNullOrWhiteSpace(host) ? "Remote: (unspecified)" : $"Remote: {host}:{port}/{proto.ToUpperInvariant()}";
        ParsedMetaText.Text = requiresAuth ? $"{remote}  |  Requires Username/Password" : remote;
        ParsedMetaText.IsVisible = true;

        AuthHintText.IsVisible = requiresAuth;
        if (requiresAuth)
        {
            AuthHintText.Text = "This .ovpn uses auth-user-pass. Enter credentials below (stored encrypted via Windows DPAPI CurrentUser).";
        }
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(null);

    private void OnSaveClick(object? sender, RoutedEventArgs e)
    {
        string name = (NameBox.Text ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            ShowError("Profile name is required.");
            return;
        }

        string ovpnInput = (OvpnPathBox.Text ?? string.Empty).Trim().Trim('"');
        if (_isNew && string.IsNullOrWhiteSpace(_selectedSourceOvpnPath))
        {
            if (File.Exists(ovpnInput))
            {
                _selectedSourceOvpnPath = ovpnInput;
                try
                {
                    OvpnMetadata meta = OpenVpnService.ParseOvpnMetadata(File.ReadAllText(ovpnInput));
                    _workingCopy.RemoteHost = meta.RemoteHost;
                    _workingCopy.RemotePort = meta.RemotePort;
                    _workingCopy.Protocol = meta.Protocol;
                    _workingCopy.RequiresAuthUserPass = meta.RequiresAuthUserPass;
                }
                catch (Exception ex)
                {
                    ShowError($"Could not parse .ovpn file: {ex.Message}");
                    return;
                }
            }
            else
            {
                ShowError("Please select a valid .ovpn configuration file.");
                return;
            }
        }

        string username = (UsernameBox.Text ?? string.Empty).Trim();
        string enteredPassword = PasswordBox.Text ?? string.Empty;

        string protectedPassword = _workingCopy.ProtectedPassword;
        if (!string.IsNullOrEmpty(enteredPassword))
        {
            string encrypted = DpapiSecretProtector.ProtectToBase64(enteredPassword);
            if (string.IsNullOrEmpty(encrypted))
            {
                ShowError("Failed to encrypt password with Windows DPAPI.");
                return;
            }
            protectedPassword = encrypted;
        }

        if (_workingCopy.RequiresAuthUserPass &&
            (string.IsNullOrWhiteSpace(username) || string.IsNullOrEmpty(protectedPassword)))
        {
            ShowError("This .ovpn profile requires Username and Password.");
            return;
        }

        _workingCopy.Name = name;
        _workingCopy.Username = username;
        _workingCopy.ProtectedPassword = protectedPassword;
        _workingCopy.SplitOnlyMode = SplitOnlyCheck.IsChecked == true;
        _workingCopy.UseWintun = UseWintunCheck.IsChecked == true;
        _workingCopy.ExtraOpenVpnArgs = (ExtraArgsBox.Text ?? string.Empty).Trim();
        _workingCopy.Notes = (NotesBox.Text ?? string.Empty).Trim();

        Close(new OpenVpnProfileDialogResult(_workingCopy, _selectedSourceOvpnPath));
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.IsVisible = true;
    }
}
