using System.Net;
using System.Net.Sockets;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using SplitConnect.Core.Launching;
using SplitConnect.Core.Models;
using SplitConnect.Core.Networking;

namespace SplitConnect.App.Views;

public sealed partial class RuleEditorDialog : Window
{
    private sealed record ModeOption(AppLaunchMode Mode, string Label)
    {
        public override string ToString() => Label;
    }

    private sealed record AdapterOption(NetworkAdapterInfo Adapter)
    {
        public override string ToString() => Adapter.IsDefault
            ? $"{Adapter.DisplayLabel} [{Adapter.KindLabel} - Default]"
            : $"{Adapter.DisplayLabel} [{Adapter.KindLabel}]";
    }

    private sealed record BrowserPresetOption(DetectedApplication App)
    {
        public override string ToString() => $"{App.DisplayName}  —  {App.ExecutablePath}";
    }

    private readonly AppRouteRule _workingCopy;
    private readonly IReadOnlyList<AppRouteRule> _existingRules;
    private readonly bool _isNew;
    private readonly List<ModeOption> _modeOptions =
    [
        new(AppLaunchMode.ChromiumBrowser, "Chromium Browser (Edge/Chrome/Brave)"),
        new(AppLaunchMode.FirefoxBrowser, "Firefox Browser (Auto user.js)"),
        new(AppLaunchMode.CliEnvironment, "CLI / Dev Tool (Env Proxy)"),
        new(AppLaunchMode.ManualProxy, "Manual Proxy (Copy Endpoint)")
    ];

    public RuleEditorDialog()
    {
        InitializeComponent();
        _workingCopy = new AppRouteRule();
        _existingRules = [];
    }

    public RuleEditorDialog(
        AppRouteRule rule,
        IReadOnlyList<NetworkAdapterInfo> adapters,
        bool isNew,
        IReadOnlyList<AppRouteRule>? existingRules = null)
        : this()
    {
        _workingCopy = rule.Clone();
        _existingRules = existingRules ?? [];
        _isNew = isNew;
        DialogTitle.Text = isNew ? "Add App Route Rule" : $"Edit Rule — {rule.Name}";
        SaveButton.Content = isNew ? "Create Rule" : "Save Changes";

        ModeCombo.ItemsSource = _modeOptions;
        ModeCombo.SelectedItem = _modeOptions.FirstOrDefault(m => m.Mode == _workingCopy.LaunchMode) ?? _modeOptions[0];

        var adapterOptions = adapters.Select(a => new AdapterOption(a)).ToList();
        AdapterCombo.ItemsSource = adapterOptions;

        AdapterOption? matchedAdapter = adapterOptions.FirstOrDefault(
            a => string.Equals(a.Adapter.Id, _workingCopy.AdapterId, StringComparison.OrdinalIgnoreCase))
            ?? adapterOptions.FirstOrDefault(
                a => string.Equals(a.Adapter.Name, _workingCopy.AdapterName, StringComparison.OrdinalIgnoreCase))
            ?? adapterOptions.FirstOrDefault();
        AdapterCombo.SelectedItem = matchedAdapter;

        IReadOnlyList<DetectedApplication> browsers = BrowserDetector.DetectInstalledBrowsers();
        if (browsers.Count > 0 && isNew)
        {
            PresetBrowserCombo.ItemsSource = browsers.Select(b => new BrowserPresetOption(b)).ToList();
            DetectedBrowserSection.IsVisible = true;
        }
        else
        {
            DetectedBrowserSection.IsVisible = false;
        }

        NameBox.Text = _workingCopy.Name;
        ExePathBox.Text = _workingCopy.ExecutablePath;
        PortBox.Text = _workingCopy.LocalPort.ToString();
        IsolatedProfileCheck.IsChecked = _workingCopy.UseIsolatedProfile;
        ProfileFolderBox.Text = _workingCopy.ProfileFolderName;
        BoundDnsCheck.IsChecked = _workingCopy.UseBoundDns;
        CustomDnsBox.Text = _workingCopy.CustomDnsServer;
        AutoStartCheck.IsChecked = _workingCopy.AutoStartProxy;
        ExtraArgsBox.Text = _workingCopy.ExtraArguments;
        NotesBox.Text = _workingCopy.Notes;

        UpdateModeVisibility();
    }

    private void OnPresetBrowserChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (PresetBrowserCombo.SelectedItem is BrowserPresetOption preset)
        {
            if (string.IsNullOrWhiteSpace(NameBox.Text))
            {
                NameBox.Text = preset.App.DisplayName;
            }
            ExePathBox.Text = preset.App.ExecutablePath;
            ModeCombo.SelectedItem = _modeOptions.FirstOrDefault(m => m.Mode == preset.App.LaunchMode) ?? _modeOptions[0];
            if (_isNew)
            {
                IsolatedProfileCheck.IsChecked = preset.App.LaunchMode != AppLaunchMode.FirefoxBrowser;
            }
            UpdateModeVisibility();
        }
    }

    private void OnModeChanged(object? sender, SelectionChangedEventArgs e) => UpdateModeVisibility();
    private void OnProfileOptionChanged(object? sender, RoutedEventArgs e) => UpdateModeVisibility();
    private void OnProfileOptionTextChanged(object? sender, TextChangedEventArgs e) => UpdateModeVisibility();

    private void UpdateModeVisibility()
    {
        if (ModeCombo is null || ExecutableSection is null || IsolatedProfileCheck is null || ProfileFolderBox is null || ProfileHintText is null)
        {
            return;
        }

        AppLaunchMode mode = (ModeCombo.SelectedItem as ModeOption)?.Mode ?? AppLaunchMode.ChromiumBrowser;
        bool isManual = mode == AppLaunchMode.ManualProxy;
        bool isBrowser = mode is AppLaunchMode.ChromiumBrowser or AppLaunchMode.FirefoxBrowser;
        bool useIsolated = IsolatedProfileCheck.IsChecked == true;

        ExecutableSection.IsVisible = !isManual;
        IsolatedProfileCheck.IsEnabled = isBrowser;
        ProfileFolderBox.IsEnabled = isBrowser;

        if (!isBrowser)
        {
            ProfileHintText.IsVisible = false;
            return;
        }

        if (mode == AppLaunchMode.FirefoxBrowser && !useIsolated)
        {
            ProfileFolderBox.PlaceholderText = "Auto-detect main Firefox profile (or paste full path)";
            string? detected = FirefoxProfileManager.ResolveMainProfileDirectory(
                ExePathBox.Text ?? string.Empty,
                ProfileFolderBox.Text);

            if (!string.IsNullOrWhiteSpace(detected))
            {
                ProfileHintText.Text = $"Main Profile detected: {detected} (startup-safe local PAC — strict routing while active; recovers to DIRECT on next Firefox start if SplitConnect is closed).";
                ProfileHintText.Foreground = Brush.Parse("#3fb950");
            }
            else
            {
                ProfileHintText.Text = "Main Firefox profile not found yet. Open Firefox once, paste the full profile path above, or enable Isolated Profile.";
                ProfileHintText.Foreground = Brush.Parse("#e3b341");
            }
            ProfileHintText.IsVisible = true;
        }
        else if (useIsolated)
        {
            ProfileFolderBox.PlaceholderText = "auto from rule name";
            ProfileHintText.Text = "Creates a separate clean portable profile inside data/profiles/.";
            ProfileHintText.Foreground = Brush.Parse("#8b949e");
            ProfileHintText.IsVisible = true;
        }
        else
        {
            ProfileFolderBox.PlaceholderText = "auto from rule name";
            ProfileHintText.IsVisible = false;
        }
    }

    private async void OnBrowseExeClick(object? sender, RoutedEventArgs e)
    {
        IReadOnlyList<IStorageFile> files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Select Target Application Executable",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("Windows Executables") { Patterns = ["*.exe", "*.cmd", "*.bat"] },
                FilePickerFileTypes.All
            ]
        });

        if (files.Count > 0)
        {
            string localPath = files[0].Path.LocalPath;
            ExePathBox.Text = localPath;
            if (string.IsNullOrWhiteSpace(NameBox.Text))
            {
                NameBox.Text = Path.GetFileNameWithoutExtension(localPath);
            }

            AppLaunchMode inferred = BrowserDetector.InferLaunchMode(localPath);
            ModeCombo.SelectedItem = _modeOptions.FirstOrDefault(m => m.Mode == inferred) ?? _modeOptions[0];
            if (_isNew && inferred is AppLaunchMode.FirefoxBrowser or AppLaunchMode.ChromiumBrowser)
            {
                IsolatedProfileCheck.IsChecked = inferred != AppLaunchMode.FirefoxBrowser;
            }
            UpdateModeVisibility();
        }
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(null);

    private void OnSaveClick(object? sender, RoutedEventArgs e)
    {
        string name = (NameBox.Text ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            ShowError("Rule name is required.");
            return;
        }

        if (!int.TryParse((PortBox.Text ?? string.Empty).Trim(), out int port) || port is < 1024 or > 65535)
        {
            ShowError("Local port must be a valid number between 1024 and 65535.");
            return;
        }

        AppRouteRule? duplicatePortRule = ProxyManagerService.FindDuplicatePortRule(
            _existingRules,
            port,
            excludeRuleId: _isNew ? null : _workingCopy.Id);
        if (duplicatePortRule is not null)
        {
            ShowError($"Local port {port} is already assigned to rule '{duplicatePortRule.Name}'. Choose a different port.");
            return;
        }

        string customDns = (CustomDnsBox.Text ?? string.Empty).Trim();
        if (!string.IsNullOrWhiteSpace(customDns) &&
            (!IPAddress.TryParse(customDns, out IPAddress? dnsIp) ||
             dnsIp.AddressFamily != AddressFamily.InterNetwork ||
             IPAddress.IsLoopback(dnsIp)))
        {
            ShowError("Custom DNS Server must be a valid non-loopback IPv4 address (e.g. 1.1.1.1) or left blank.");
            return;
        }

        AppLaunchMode mode = (ModeCombo.SelectedItem as ModeOption)?.Mode ?? AppLaunchMode.ChromiumBrowser;
        string exePath = (ExePathBox.Text ?? string.Empty).Trim().Trim('"');
        if (mode != AppLaunchMode.ManualProxy && string.IsNullOrWhiteSpace(exePath))
        {
            ShowError("Executable path is required for this integration mode (or switch to Manual Proxy).");
            return;
        }

        _workingCopy.Name = name;
        _workingCopy.LaunchMode = mode;
        _workingCopy.ExecutablePath = exePath;
        _workingCopy.LocalPort = port;
        _workingCopy.UseIsolatedProfile = IsolatedProfileCheck.IsChecked == true;
        _workingCopy.ProfileFolderName = (ProfileFolderBox.Text ?? string.Empty).Trim();
        _workingCopy.UseBoundDns = BoundDnsCheck.IsChecked == true;
        _workingCopy.CustomDnsServer = customDns;
        _workingCopy.AutoStartProxy = AutoStartCheck.IsChecked == true;
        _workingCopy.ExtraArguments = (ExtraArgsBox.Text ?? string.Empty).Trim();
        _workingCopy.Notes = (NotesBox.Text ?? string.Empty).Trim();

        if (AdapterCombo.SelectedItem is AdapterOption selectedAdapter)
        {
            _workingCopy.AdapterId = selectedAdapter.Adapter.Id;
            _workingCopy.AdapterName = selectedAdapter.Adapter.Name;
        }

        Close(_workingCopy);
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.IsVisible = true;
    }
}
