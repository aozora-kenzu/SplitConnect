using System.Collections.ObjectModel;
using System.Reflection;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SplitConnect.Core.Launching;
using SplitConnect.Core.Models;
using SplitConnect.Core.Networking;
using SplitConnect.Core.Storage;
using SplitConnect.Core.Updates;

namespace SplitConnect.App.ViewModels;

/// <summary>
/// ViewModel utama SplitConnect — mengorkestrasi adapter jaringan, proxy per-aplikasi,
/// peluncur browser/CLI, live traffic logs, toast in-app, serta pemeriksaan update GitHub.
/// </summary>
public sealed partial class MainWindowViewModel : ObservableObject
{
    public PortablePaths Paths { get; }
    public JsonStorageService Storage { get; }
    public NetworkAdapterService AdapterService { get; }
    public ProxyManagerService ProxyManager { get; }
    public AppLauncherService Launcher { get; }
    public GitHubUpdateService UpdateService { get; }
    private readonly FileLogSink _fileLogSink;
    private readonly DispatcherTimer _telemetryTimer;

    private List<NetworkAdapterInfo> _allAdapters = [];
    private readonly List<RuleItemViewModel> _allRules = [];

    public string AppVersion { get; }
    public AppSettings Settings { get; private set; }

    public ObservableCollection<AdapterItemViewModel> Adapters { get; } = [];
    public ObservableCollection<RuleItemViewModel> FilteredRules { get; } = [];
    public ObservableCollection<LogLineViewModel> LiveLogs { get; } = [];
    public ObservableCollection<ToastMessage> Toasts { get; } = [];

    [ObservableProperty] private string _searchQuery = string.Empty;
    [ObservableProperty] private string _selectedAdapterFilterId = string.Empty;
    [ObservableProperty] private bool _showInactiveAdapters;
    [ObservableProperty] private bool _isSidebarVisible = true;
    [ObservableProperty] private bool _isLogPanelExpanded = true;
    [ObservableProperty] private string _activeSummaryText = "0 active routes";
    [ObservableProperty] private string _totalTrafficText = "TX 0 B  |  RX 0 B";
    [ObservableProperty] private bool _hasUpdateBadge;
    [ObservableProperty] private UpdateCheckResult? _latestUpdate;

    public bool HasNoFilteredRules => FilteredRules.Count == 0;
    public bool HasAdapterFilter => !string.IsNullOrWhiteSpace(SelectedAdapterFilterId);
    public string LogToggleIcon => IsLogPanelExpanded ? "arrow-down-01" : "arrow-up-01";

    public MainWindowViewModel(PortablePaths paths)
    {
        Paths = paths;
        Paths.EnsureDirectoriesExist();

        AppVersion = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.0.0";
        Storage = new JsonStorageService(Paths);
        Settings = Storage.LoadSettings();
        IsSidebarVisible = !Settings.SidebarCollapsed;
        IsLogPanelExpanded = Settings.LogPanelExpanded;

        _fileLogSink = new FileLogSink(Paths);
        AdapterService = new NetworkAdapterService();
        ProxyManager = new ProxyManagerService(AdapterService);
        Launcher = new AppLauncherService(Paths);
        UpdateService = new GitHubUpdateService(Paths);

        ProxyManager.LogEmitted += OnCoreLogEmitted;
        ProxyManager.RuleRunningStateChanged += OnRuleRunningStateChanged;

        RefreshAdaptersInternal(showToast: false);
        LoadRulesFromStorage();

        _telemetryTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _telemetryTimer.Tick += (_, _) => RefreshTelemetry();
        _telemetryTimer.Start();

        AppendLocalLog(LogLevelKind.Info, "SYS", "SYSTEM", $"SplitConnect v{AppVersion} ready. Portable data: {Paths.DataDirectory}");
    }

    public async Task InitializeAsync()
    {
        if (Settings.StartAutoStartRulesOnLaunch)
        {
            foreach (RuleItemViewModel ruleVm in _allRules.Where(r => r.AutoStartProxy))
            {
                await StartRuleAsync(ruleVm);
            }
        }

        if (Settings.AutoCheckUpdatesOnStartup)
        {
            _ = CheckUpdatesSilentlyAsync();
        }
    }

    public async Task ShutdownAsync()
    {
        _telemetryTimer.Stop();
        Settings.SidebarCollapsed = !IsSidebarVisible;
        Settings.LogPanelExpanded = IsLogPanelExpanded;
        Storage.SaveSettings(Settings);
        await ProxyManager.StopAllAsync();
    }

    partial void OnSearchQueryChanged(string value) => ApplyRuleFilter();
    partial void OnSelectedAdapterFilterIdChanged(string value)
    {
        OnPropertyChanged(nameof(HasAdapterFilter));
        foreach (AdapterItemViewModel adapter in Adapters)
        {
            adapter.IsSelectedFilter = string.Equals(adapter.Id, value, StringComparison.OrdinalIgnoreCase);
        }
        ApplyRuleFilter();
    }

    partial void OnShowInactiveAdaptersChanged(bool value) => RefreshAdaptersInternal(showToast: false);
    partial void OnIsLogPanelExpandedChanged(bool value) => OnPropertyChanged(nameof(LogToggleIcon));

    public IReadOnlyList<NetworkAdapterInfo> GetCurrentAdapters() => _allAdapters;

    public int SuggestNextLocalPort()
    {
        var used = _allRules.Select(r => r.LocalPort).ToHashSet();
        for (int port = 10801; port < 10999; port++)
        {
            if (!used.Contains(port))
            {
                return port;
            }
        }
        return 10850;
    }

    [RelayCommand]
    public void ToggleSidebar() => IsSidebarVisible = !IsSidebarVisible;

    [RelayCommand]
    public void ToggleLogPanel() => IsLogPanelExpanded = !IsLogPanelExpanded;

    [RelayCommand]
    public void ClearLogs()
    {
        LiveLogs.Clear();
        ShowToast("Live logs cleared.", LogLevelKind.Info);
    }

    [RelayCommand]
    public void ClearAdapterFilter()
    {
        SelectedAdapterFilterId = string.Empty;
    }

    [RelayCommand]
    public void ToggleAdapterFilter(AdapterItemViewModel? adapter)
    {
        if (adapter is null)
        {
            return;
        }
        SelectedAdapterFilterId = string.Equals(SelectedAdapterFilterId, adapter.Id, StringComparison.OrdinalIgnoreCase)
            ? string.Empty
            : adapter.Id;
    }

    [RelayCommand]
    public void RefreshAdapters()
    {
        RefreshAdaptersInternal(showToast: true);
    }

    private void RefreshAdaptersInternal(bool showToast)
    {
        var prevTestInfo = Adapters.ToDictionary(a => a.Id, a => (a.PublicIpInfo, a.PublicIpColorHex), StringComparer.OrdinalIgnoreCase);

        _allAdapters = AdapterService.GetAdapters(includeInactive: ShowInactiveAdapters).ToList();
        Adapters.Clear();

        foreach (NetworkAdapterInfo info in _allAdapters)
        {
            var vm = new AdapterItemViewModel(info)
            {
                IsSelectedFilter = string.Equals(info.Id, SelectedAdapterFilterId, StringComparison.OrdinalIgnoreCase)
            };
            if (prevTestInfo.TryGetValue(info.Id, out var prev))
            {
                vm.PublicIpInfo = prev.PublicIpInfo;
                vm.PublicIpColorHex = prev.PublicIpColorHex;
            }
            Adapters.Add(vm);
        }

        // Perbarui status adapter pada setiap kartu rule
        foreach (RuleItemViewModel rule in _allRules)
        {
            NetworkAdapterInfo? resolved = AdapterService.ResolveAdapter(rule.Model.AdapterId, rule.Model.AdapterName, _allAdapters);
            rule.UpdateAdapterStatus(resolved);
        }

        if (showToast)
        {
            int onlineCount = _allAdapters.Count(a => a.IsUp && a.HasIPv4);
            ShowToast($"Detected {onlineCount} active network adapter(s).", LogLevelKind.Info);
        }
    }

    private void LoadRulesFromStorage()
    {
        _allRules.Clear();
        List<AppRouteRule> loaded = Storage.LoadRules(_allAdapters);
        foreach (AppRouteRule rule in loaded)
        {
            var vm = new RuleItemViewModel(rule);
            NetworkAdapterInfo? resolved = AdapterService.ResolveAdapter(rule.AdapterId, rule.AdapterName, _allAdapters);
            vm.UpdateAdapterStatus(resolved);
            _allRules.Add(vm);
        }
        ApplyRuleFilter();
    }

    public void SaveAllRules()
    {
        Storage.SaveRules(_allRules.Select(r => r.Model).ToList());
    }

    public void AddOrUpdateRule(AppRouteRule edited, bool isNew)
    {
        if (isNew)
        {
            var vm = new RuleItemViewModel(edited);
            NetworkAdapterInfo? resolved = AdapterService.ResolveAdapter(edited.AdapterId, edited.AdapterName, _allAdapters);
            vm.UpdateAdapterStatus(resolved);
            _allRules.Add(vm);
            AppendLocalLog(LogLevelKind.Success, "RULE", edited.Name, $"Created route rule on 127.0.0.1:{edited.LocalPort} -> {edited.AdapterName}");
            ShowToast($"Rule '{edited.Name}' added.", LogLevelKind.Success);
        }
        else
        {
            RuleItemViewModel? existing = _allRules.FirstOrDefault(r => r.Id == edited.Id);
            if (existing is not null)
            {
                bool wasRunning = existing.IsRunning;
                CopyRuleProperties(edited, existing.Model);
                existing.NotifyModelChanged();
                NetworkAdapterInfo? resolved = AdapterService.ResolveAdapter(existing.Model.AdapterId, existing.Model.AdapterName, _allAdapters);
                existing.UpdateAdapterStatus(resolved);
                AppendLocalLog(LogLevelKind.Info, "RULE", edited.Name, $"Updated route rule (port {edited.LocalPort}, adapter {edited.AdapterName})");
                ShowToast(
                    wasRunning
                        ? $"Rule '{edited.Name}' updated. Restart proxy to apply port/adapter changes."
                        : $"Rule '{edited.Name}' updated.",
                    LogLevelKind.Success);
            }
        }

        SaveAllRules();
        ApplyRuleFilter();
    }

    public async Task DeleteRuleAsync(RuleItemViewModel ruleVm)
    {
        if (ruleVm.IsRunning)
        {
            await ProxyManager.StopRuleAsync(ruleVm.Id);
        }
        _allRules.Remove(ruleVm);
        SaveAllRules();
        ApplyRuleFilter();
        AppendLocalLog(LogLevelKind.Warning, "RULE", ruleVm.Name, "Deleted route rule.");
        ShowToast($"Rule '{ruleVm.Name}' deleted.", LogLevelKind.Warning);
    }

    [RelayCommand]
    public async Task ToggleRuleProxyAsync(RuleItemViewModel? ruleVm)
    {
        if (ruleVm is null)
        {
            return;
        }

        if (ruleVm.IsRunning)
        {
            await ProxyManager.StopRuleAsync(ruleVm.Id);
            ruleVm.UpdateRuntimeSnapshot(null);
            ShowToast($"Stopped proxy for '{ruleVm.Name}'.", LogLevelKind.Info);
        }
        else
        {
            await StartRuleAsync(ruleVm);
        }

        RefreshTelemetry();
    }

    public async Task<bool> StartRuleAsync(RuleItemViewModel ruleVm)
    {
        var (success, message) = await ProxyManager.StartRuleAsync(ruleVm.Model, Settings, _allAdapters);
        if (success)
        {
            ruleVm.UpdateRuntimeSnapshot(ProxyManager.GetSnapshot(ruleVm.Id));
            ShowToast(message, LogLevelKind.Success);
            return true;
        }

        ShowToast(message, LogLevelKind.Error);
        return false;
    }

    [RelayCommand]
    public async Task StartAllRulesAsync()
    {
        int started = 0;
        foreach (RuleItemViewModel rule in _allRules.Where(r => !r.IsRunning))
        {
            if (await StartRuleAsync(rule))
            {
                started++;
            }
        }
        RefreshTelemetry();
        if (started == 0)
        {
            ShowToast("All eligible routes are already running.", LogLevelKind.Info);
        }
    }

    [RelayCommand]
    public async Task StopAllRulesAsync()
    {
        await ProxyManager.StopAllAsync();
        foreach (RuleItemViewModel rule in _allRules)
        {
            rule.UpdateRuntimeSnapshot(null);
        }
        RefreshTelemetry();
        ShowToast("Stopped all active proxy routes.", LogLevelKind.Info);
    }

    [RelayCommand]
    public async Task LaunchRuleAppAsync(RuleItemViewModel? ruleVm)
    {
        if (ruleVm is null)
        {
            return;
        }

        if (ruleVm.LaunchMode == AppLaunchMode.ManualProxy)
        {
            ShowToast($"Manual mode: configure proxy {ruleVm.Socks5Endpoint} inside your app.", LogLevelKind.Info);
            return;
        }

        // Pastikan proxy lokal menyala sebelum aplikasi diluncurkan
        if (!ruleVm.IsRunning)
        {
            bool started = await StartRuleAsync(ruleVm);
            if (!started)
            {
                return;
            }
        }

        var (success, _, message) = Launcher.LaunchRule(ruleVm.Model);
        AppendLocalLog(success ? LogLevelKind.Success : LogLevelKind.Error, "LAUNCH", ruleVm.Name, message);
        ShowToast(message, success ? LogLevelKind.Success : LogLevelKind.Error);
    }

    [RelayCommand]
    public async Task TestRuleConnectivityAsync(RuleItemViewModel? ruleVm)
    {
        if (ruleVm is null || ruleVm.IsTesting)
        {
            return;
        }

        NetworkAdapterInfo? adapter = AdapterService.ResolveAdapter(ruleVm.Model.AdapterId, ruleVm.Model.AdapterName, _allAdapters);
        if (adapter is null)
        {
            ShowToast($"Adapter '{ruleVm.Model.AdapterName}' is not available.", LogLevelKind.Error);
            return;
        }

        ruleVm.IsTesting = true;
        try
        {
            ConnectivityTestResult res = await ProxyManager.TestAdapterConnectivityAsync(
                adapter,
                ruleVm.Model.CustomDnsServer,
                Settings.DefaultFallbackDns,
                ruleVm.Model.UseBoundDns);

            if (res.Success)
            {
                ruleVm.PublicIpBadge = $"{res.PublicIp} ({res.LatencyMs} ms)";
                ShowToast($"'{ruleVm.Name}' verified via {adapter.Name} -> IP {res.PublicIp} ({res.LatencyMs} ms)", LogLevelKind.Success);
            }
            else
            {
                ruleVm.PublicIpBadge = "Test Failed";
                ShowToast($"Test failed for '{ruleVm.Name}': {res.ErrorMessage}", LogLevelKind.Error);
            }
        }
        finally
        {
            ruleVm.IsTesting = false;
        }
    }

    [RelayCommand]
    public async Task TestAdapterAsync(AdapterItemViewModel? adapterVm)
    {
        if (adapterVm is null || adapterVm.IsTesting)
        {
            return;
        }

        adapterVm.IsTesting = true;
        adapterVm.PublicIpInfo = "Testing...";
        adapterVm.PublicIpColorHex = "#58a6ff";

        try
        {
            ConnectivityTestResult res = await ProxyManager.TestAdapterConnectivityAsync(
                adapterVm.Model,
                customDns: null,
                fallbackDns: Settings.DefaultFallbackDns,
                useBoundDns: true);

            if (res.Success)
            {
                adapterVm.PublicIpInfo = $"Public IP: {res.PublicIp} ({res.LatencyMs} ms)";
                adapterVm.PublicIpColorHex = "#3fb950";
                ShowToast($"{adapterVm.Name} -> Public IP {res.PublicIp} ({res.LatencyMs} ms)", LogLevelKind.Success);
            }
            else
            {
                adapterVm.PublicIpInfo = $"Failed: {res.ErrorMessage}";
                adapterVm.PublicIpColorHex = "#f85149";
                ShowToast($"Adapter test failed ({adapterVm.Name}): {res.ErrorMessage}", LogLevelKind.Error);
            }
        }
        finally
        {
            adapterVm.IsTesting = false;
        }
    }

    public void ApplySettings(AppSettings updated)
    {
        Settings = updated;
        Storage.SaveSettings(Settings);
        ShowToast("Settings saved to portable data/settings.json.", LogLevelKind.Success);
    }

    public void ShowToast(string text, LogLevelKind level = LogLevelKind.Info)
    {
        Dispatcher.UIThread.Post(() =>
        {
            var toast = new ToastMessage(Guid.NewGuid().ToString("N")[..8], text, level);
            Toasts.Add(toast);
            while (Toasts.Count > 4)
            {
                Toasts.RemoveAt(0);
            }

            _ = RemoveToastAfterDelayAsync(toast.Id);
        });
    }

    private async Task RemoveToastAfterDelayAsync(string toastId)
    {
        await Task.Delay(3800);
        Dispatcher.UIThread.Post(() =>
        {
            ToastMessage? found = Toasts.FirstOrDefault(t => t.Id == toastId);
            if (found is not null)
            {
                Toasts.Remove(found);
            }
        });
    }

    private void ApplyRuleFilter()
    {
        FilteredRules.Clear();
        string q = SearchQuery.Trim();

        foreach (RuleItemViewModel rule in _allRules)
        {
            if (!string.IsNullOrWhiteSpace(SelectedAdapterFilterId))
            {
                NetworkAdapterInfo? filterAdapter = _allAdapters.FirstOrDefault(
                    a => string.Equals(a.Id, SelectedAdapterFilterId, StringComparison.OrdinalIgnoreCase));
                bool matchesId = string.Equals(rule.Model.AdapterId, SelectedAdapterFilterId, StringComparison.OrdinalIgnoreCase);
                bool matchesName = filterAdapter is not null &&
                    string.Equals(rule.Model.AdapterName, filterAdapter.Name, StringComparison.OrdinalIgnoreCase);
                if (!matchesId && !matchesName)
                {
                    continue;
                }
            }

            if (!string.IsNullOrWhiteSpace(q))
            {
                bool hit = rule.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                           rule.AdapterDisplay.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                           rule.LocalPort.ToString().Contains(q, StringComparison.OrdinalIgnoreCase) ||
                           rule.Notes.Contains(q, StringComparison.OrdinalIgnoreCase);
                if (!hit)
                {
                    continue;
                }
            }

            FilteredRules.Add(rule);
        }

        OnPropertyChanged(nameof(HasNoFilteredRules));
    }

    private void RefreshTelemetry()
    {
        IReadOnlyDictionary<string, RouteRuntimeSnapshot> snapshots = ProxyManager.GetAllSnapshots();
        long totalSent = 0;
        long totalRecv = 0;
        int activeRoutes = 0;

        foreach (RuleItemViewModel rule in _allRules)
        {
            if (snapshots.TryGetValue(rule.Id, out RouteRuntimeSnapshot? snap) && snap.IsRunning)
            {
                rule.UpdateRuntimeSnapshot(snap);
                totalSent += snap.BytesSent;
                totalRecv += snap.BytesReceived;
                activeRoutes++;
            }
            else if (rule.IsRunning)
            {
                rule.UpdateRuntimeSnapshot(null);
            }
        }

        ActiveSummaryText = activeRoutes == 1 ? "1 active route" : $"{activeRoutes} active routes";
        TotalTrafficText = $"TX {RuleItemViewModel.FormatBytes(totalSent)}  |  RX {RuleItemViewModel.FormatBytes(totalRecv)}";
    }

    private void OnCoreLogEmitted(TrafficLogEntry entry)
    {
        if (Settings.WriteFileLogs)
        {
            _fileLogSink.Write(entry);
        }

        Dispatcher.UIThread.Post(() =>
        {
            LiveLogs.Add(new LogLineViewModel(entry));
            int limit = Math.Clamp(Settings.MaxLiveLogEntries, 100, 2000);
            while (LiveLogs.Count > limit)
            {
                LiveLogs.RemoveAt(0);
            }
        });
    }

    private void OnRuleRunningStateChanged(string ruleId, bool running)
    {
        Dispatcher.UIThread.Post(RefreshTelemetry);
    }

    private void AppendLocalLog(LogLevelKind level, string protocol, string ruleName, string message)
    {
        OnCoreLogEmitted(new TrafficLogEntry
        {
            TimestampUtc = DateTimeOffset.UtcNow,
            Level = level,
            Protocol = protocol,
            RuleName = ruleName,
            Message = message
        });
    }

    private async Task CheckUpdatesSilentlyAsync()
    {
        UpdateCheckResult result = await UpdateService.CheckForUpdatesAsync(AppVersion);
        Dispatcher.UIThread.Post(() =>
        {
            LatestUpdate = result;
            HasUpdateBadge = result.IsUpdateAvailable;
            if (result.IsUpdateAvailable)
            {
                ShowToast($"New release v{result.LatestVersion} available. Open About to update.", LogLevelKind.Info);
            }
        });
    }

    private static void CopyRuleProperties(AppRouteRule src, AppRouteRule dst)
    {
        dst.Name = src.Name;
        dst.LaunchMode = src.LaunchMode;
        dst.ExecutablePath = src.ExecutablePath;
        dst.ExtraArguments = src.ExtraArguments;
        dst.AdapterId = src.AdapterId;
        dst.AdapterName = src.AdapterName;
        dst.LocalPort = src.LocalPort;
        dst.UseIsolatedProfile = src.UseIsolatedProfile;
        dst.ProfileFolderName = src.ProfileFolderName;
        dst.UseBoundDns = src.UseBoundDns;
        dst.CustomDnsServer = src.CustomDnsServer;
        dst.AutoStartProxy = src.AutoStartProxy;
        dst.Notes = src.Notes;
    }
}
