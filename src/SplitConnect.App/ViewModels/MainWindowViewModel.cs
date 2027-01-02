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
using SplitConnect.Core.Vpn;

namespace SplitConnect.App.ViewModels;

/// <summary>
/// ViewModel utama SplitConnect — navigasi master-detail berbasis network adapter (default-aware),
/// proxy per-aplikasi, peluncur browser/CLI, live traffic logs, toast in-app, serta pemeriksaan update GitHub.
/// </summary>
public sealed partial class MainWindowViewModel : ObservableObject
{
    public PortablePaths Paths { get; }
    public JsonStorageService Storage { get; }
    public NetworkAdapterService AdapterService { get; }
    public ProxyManagerService ProxyManager { get; }
    public AppLauncherService Launcher { get; }
    public OpenVpnService VpnService { get; }
    public GitHubUpdateService UpdateService { get; }
    private readonly FileLogSink _fileLogSink;
    private readonly DispatcherTimer _telemetryTimer;

    private List<NetworkAdapterInfo> _allAdapters = [];
    private readonly List<RuleItemViewModel> _allRules = [];
    private int _syncQuickAdaptersDepth;
    private bool _isInitialized;
    private bool _isShutdownCompleted;

    public event Action<AppSettings>? SettingsApplied;

    public string AppVersion { get; }
    public AppSettings Settings { get; private set; }

    public ObservableCollection<AdapterItemViewModel> Adapters { get; } = [];
    public ObservableCollection<AdapterItemViewModel> SecondaryAdapters { get; } = [];
    public ObservableCollection<NetworkAdapterInfo> QuickAdapters { get; } = [];
    public ObservableCollection<RuleItemViewModel> FilteredRules { get; } = [];
    public ObservableCollection<VpnProfileItemViewModel> VpnProfiles { get; } = [];
    public ObservableCollection<LogLineViewModel> LiveLogs { get; } = [];
    public ObservableCollection<ToastMessage> Toasts { get; } = [];

    public bool IsSyncingQuickAdapters => _syncQuickAdaptersDepth > 0;

    [ObservableProperty] private AdapterItemViewModel? _selectedAdapter;
    [ObservableProperty] private string _searchQuery = string.Empty;
    [ObservableProperty] private bool _showInactiveAdapters;
    [ObservableProperty] private bool _isSidebarVisible = true;
    [ObservableProperty] private bool _isLogPanelExpanded = true;
    [ObservableProperty] private bool _isVpnPanelExpanded;
    [ObservableProperty] private string _activeSummaryText = "0 active routes";
    [ObservableProperty] private string _totalTrafficText = "TX 0 B  |  RX 0 B";
    [ObservableProperty] private string _splitOverviewText = "0 apps routed to additional adapters";
    [ObservableProperty] private int _offlineRulesCount;
    [ObservableProperty] private bool _hasUpdateBadge;
    [ObservableProperty] private bool _isUpdatingDefaultNetwork;
    [ObservableProperty] private string _openVpnBinaryStatusText = "Not found";
    [ObservableProperty] private string _openVpnBinaryColorHex = "#e3b341";
    [ObservableProperty] private bool _needsOpenVpnDriverOrBinary;
    [ObservableProperty] private string _openVpnSetupButtonText = "Setup OpenVPN";
    [ObservableProperty] private bool _isInstallingOpenVpn;
    [ObservableProperty] private double _openVpnInstallPercent;
    [ObservableProperty] private string _openVpnInstallStatusText = string.Empty;
    [ObservableProperty] private UpdateCheckResult? _latestUpdate;

    public bool HasVpnProfiles => VpnProfiles.Count > 0;
    public bool HasNoVpnProfiles => VpnProfiles.Count == 0;

    public bool HasSelectedAdapter => SelectedAdapter is not null;
    public bool HasNoAdapters => SelectedAdapter is null;
    public bool IsSelectedAdapterDefault => SelectedAdapter?.IsDefault == true;
    public bool IsSelectedAdapterSecondary => SelectedAdapter is not null && !SelectedAdapter.IsDefault;
    public bool HasSecondaryAdapters => SecondaryAdapters.Count > 0;
    public bool HasNoSecondaryAdapters => SecondaryAdapters.Count == 0;
    public bool HasFilteredRules => FilteredRules.Count > 0;
    public bool ShowSecondaryEmptyState => IsSelectedAdapterSecondary && FilteredRules.Count == 0;
    public bool ShowDefaultPinnedRules => IsSelectedAdapterDefault && FilteredRules.Count > 0;
    public bool HasOfflineRules => OfflineRulesCount > 0;
    public string OfflineRulesNoticeText => OfflineRulesCount == 1
        ? "1 saved rule belongs to an offline or disconnected adapter."
        : $"{OfflineRulesCount} saved rules belong to offline or disconnected adapters.";

    public string SelectedAdapterAddButtonText => SelectedAdapter is null
        ? "New Route Rule"
        : $"Add App to {SelectedAdapter.Name}";

    public string SelectedAdapterSearchPlaceholder => SelectedAdapter is null
        ? "Filter rules..."
        : $"Filter rules in {SelectedAdapter.Name}...";

    public string SelectedAdapterEmptyTitle
    {
        get
        {
            if (SelectedAdapter is null)
            {
                return "No active network adapter selected.";
            }

            if (!string.IsNullOrWhiteSpace(SearchQuery))
            {
                return $"No rules in {SelectedAdapter.Name} match \"{SearchQuery.Trim()}\".";
            }

            return $"No applications routed to {SelectedAdapter.Name} yet.";
        }
    }

    public string SelectedAdapterEmptySubtitle
    {
        get
        {
            if (SelectedAdapter is null)
            {
                return "Connect a network adapter or enable 'Show offline adapters' in the sidebar.";
            }

            if (!string.IsNullOrWhiteSpace(SearchQuery))
            {
                return "Try clearing the search box or add a new application rule to this adapter.";
            }

            return $"Add a browser or CLI tool here to route its traffic and DNS specifically through {SelectedAdapter.Name}.";
        }
    }

    public string LogToggleIcon => IsLogPanelExpanded ? "arrow-down-01" : "arrow-up-01";
    public string VpnToggleIcon => IsVpnPanelExpanded ? "arrow-down-01" : "arrow-up-01";

    public string VpnCompactStatusText
    {
        get
        {
            int connectedCount = VpnProfiles.Count(p => p.State == OpenVpnConnectionState.Connected);
            if (connectedCount > 0)
            {
                return $"{connectedCount} on";
            }
            if (NeedsOpenVpnDriverOrBinary)
            {
                return "Setup";
            }
            if (VpnProfiles.Count > 0)
            {
                return $"{VpnProfiles.Count}";
            }
            return "Ready";
        }
    }

    public string VpnCompactStatusColorHex
    {
        get
        {
            if (VpnProfiles.Any(p => p.State == OpenVpnConnectionState.Connected))
            {
                return "#3fb950";
            }
            return NeedsOpenVpnDriverOrBinary ? "#e3b341" : "#8b949e";
        }
    }

    public MainWindowViewModel(PortablePaths paths)
    {
        Paths = paths;
        Paths.EnsureDirectoriesExist();

        AppVersion = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.0.0";
        _fileLogSink = new FileLogSink(Paths);
        Storage = new JsonStorageService(Paths);
        Storage.StorageWarning += OnStorageWarning;
        Settings = Storage.LoadSettings();
        IsSidebarVisible = !Settings.SidebarCollapsed;
        IsLogPanelExpanded = Settings.LogPanelExpanded;
        IsVpnPanelExpanded = Settings.VpnPanelExpanded;

        AdapterService = new NetworkAdapterService();
        ProxyManager = new ProxyManagerService(AdapterService);
        Launcher = new AppLauncherService(Paths);
        VpnService = new OpenVpnService(Paths);
        UpdateService = new GitHubUpdateService(Paths);

        ProxyManager.LogEmitted += OnCoreLogEmitted;
        ProxyManager.RuleRunningStateChanged += OnRuleRunningStateChanged;
        VpnService.LogEmitted += OnCoreLogEmitted;
        VpnService.StatusChanged += OnVpnStatusChanged;

        RefreshAdaptersInternal(showToast: false);
        LoadRulesFromStorage();
        LoadVpnProfilesFromStorage();
        RefreshOpenVpnBinaryStatus();

        _telemetryTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _telemetryTimer.Tick += (_, _) => RefreshTelemetry();
        _telemetryTimer.Start();

        AppendLocalLog(LogLevelKind.Info, "SYS", "SYSTEM", $"SplitConnect v{AppVersion} ready. Portable data: {Paths.DataDirectory}");
    }

    public async Task InitializeAsync()
    {
        if (_isInitialized)
        {
            return;
        }
        _isInitialized = true;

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
        if (_isShutdownCompleted)
        {
            return;
        }
        _isShutdownCompleted = true;

        _telemetryTimer.Stop();
        Settings.SidebarCollapsed = !IsSidebarVisible;
        Settings.LogPanelExpanded = IsLogPanelExpanded;
        Settings.VpnPanelExpanded = IsVpnPanelExpanded;
        Storage.SaveSettings(Settings);
        await VpnService.DisconnectAllAsync();
        foreach (RuleItemViewModel ruleVm in _allRules)
        {
            CleanupRuleIntegrationIfNeeded(ruleVm.Model);
        }
        await ProxyManager.StopAllAsync();
    }

    partial void OnSearchQueryChanged(string value)
    {
        ApplyRuleFilter();
        NotifySelectionComputedProperties();
    }

    partial void OnSelectedAdapterChanged(AdapterItemViewModel? value)
    {
        foreach (AdapterItemViewModel adapter in Adapters)
        {
            adapter.IsSelected = ReferenceEquals(adapter, value);
        }

        if (!string.IsNullOrEmpty(SearchQuery))
        {
            // Bersihkan pencarian saat berpindah halaman adapter agar hasil adapter baru langsung terlihat
            SearchQuery = string.Empty;
        }
        else
        {
            ApplyRuleFilter();
        }

        NotifySelectionComputedProperties();
    }

    partial void OnShowInactiveAdaptersChanged(bool value) => RefreshAdaptersInternal(showToast: false);
    partial void OnIsLogPanelExpandedChanged(bool value) => OnPropertyChanged(nameof(LogToggleIcon));
    partial void OnIsVpnPanelExpandedChanged(bool value) => OnPropertyChanged(nameof(VpnToggleIcon));
    partial void OnOfflineRulesCountChanged(int value)
    {
        OnPropertyChanged(nameof(HasOfflineRules));
        OnPropertyChanged(nameof(OfflineRulesNoticeText));
    }

    public IReadOnlyList<NetworkAdapterInfo> GetCurrentAdapters() => _allAdapters;
    public IReadOnlyList<AppRouteRule> GetCurrentRules() => _allRules.Select(r => r.Model).ToList();

    /// <summary>
    /// Menentukan adapter awal yang otomatis dipilih saat membuka dialog tambah rule.
    /// </summary>
    public NetworkAdapterInfo? GetPreferredAdapterForNewRule()
    {
        if (SelectedAdapter is not null)
        {
            return SelectedAdapter.Model;
        }

        return _allAdapters.FirstOrDefault(a => !a.IsDefault && a.IsUp && a.HasIPv4)
            ?? _allAdapters.FirstOrDefault(a => a.IsUp && a.HasIPv4)
            ?? _allAdapters.FirstOrDefault();
    }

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
    public void ToggleVpnPanel() => IsVpnPanelExpanded = !IsVpnPanelExpanded;

    [RelayCommand]
    public void ClearLogs()
    {
        LiveLogs.Clear();
        ShowToast("Live logs cleared.", LogLevelKind.Info);
    }

    [RelayCommand]
    public void SelectAdapter(AdapterItemViewModel? adapter)
    {
        if (adapter is null)
        {
            return;
        }

        SelectedAdapter = adapter;
    }

    [RelayCommand]
    public void EnableShowOfflineAdapters()
    {
        if (!ShowInactiveAdapters)
        {
            ShowInactiveAdapters = true;
        }
    }

    [RelayCommand]
    public void RefreshAdapters()
    {
        RefreshAdaptersInternal(showToast: true);
    }

    [RelayCommand]
    public async Task SetAdapterAsDefaultAsync(AdapterItemViewModel? adapterVm)
    {
        if (adapterVm is null || !adapterVm.CanSetAsDefault || IsUpdatingDefaultNetwork)
        {
            return;
        }

        IsUpdatingDefaultNetwork = true;
        adapterVm.IsSwitchingDefault = true;
        try
        {
            string targetId = adapterVm.Id;
            string targetName = adapterVm.Name;
            var (success, message) = await AdapterService.SetDefaultAdapterAsync(adapterVm.Model, _allAdapters);
            AppendLocalLog(success ? LogLevelKind.Success : LogLevelKind.Warning, "NET", targetName, message);

            if (success)
            {
                RefreshAdaptersInternal(showToast: false);
                SelectedAdapter = FindAdapterVm(targetId, targetName) ?? SelectedAdapter;
                ShowToast(message, LogLevelKind.Success);
            }
            else
            {
                ShowToast(message, LogLevelKind.Warning);
            }
        }
        finally
        {
            adapterVm.IsSwitchingDefault = false;
            IsUpdatingDefaultNetwork = false;
        }
    }

    [RelayCommand]
    public async Task ResetAutoMetricsAsync()
    {
        if (IsUpdatingDefaultNetwork)
        {
            return;
        }

        IsUpdatingDefaultNetwork = true;
        try
        {
            var (success, message) = await AdapterService.ResetAutomaticMetricsAsync(_allAdapters);
            AppendLocalLog(success ? LogLevelKind.Success : LogLevelKind.Warning, "NET", "SYSTEM", message);

            if (success)
            {
                RefreshAdaptersInternal(showToast: false);
                ShowToast(message, LogLevelKind.Success);
            }
            else
            {
                ShowToast(message, LogLevelKind.Warning);
            }
        }
        finally
        {
            IsUpdatingDefaultNetwork = false;
        }
    }

    private void RefreshAdaptersInternal(bool showToast)
    {
        string? prevSelectedId = SelectedAdapter?.Id;
        string? prevSelectedName = SelectedAdapter?.Name;
        var prevTestInfo = Adapters.ToDictionary(
            a => a.Id,
            a => (a.PublicIpInfo, a.PublicIpColorHex),
            StringComparer.OrdinalIgnoreCase);

        _syncQuickAdaptersDepth++;
        try
        {
            _allAdapters = AdapterService.GetAdapters(includeInactive: ShowInactiveAdapters).ToList();
            Adapters.Clear();
            SecondaryAdapters.Clear();
            QuickAdapters.Clear();

            foreach (NetworkAdapterInfo info in _allAdapters)
            {
                QuickAdapters.Add(info);
                var vm = new AdapterItemViewModel(info);
                if (prevTestInfo.TryGetValue(info.Id, out var prev))
                {
                    vm.PublicIpInfo = prev.PublicIpInfo;
                    vm.PublicIpColorHex = prev.PublicIpColorHex;
                }
                Adapters.Add(vm);
                if (!info.IsDefault)
                {
                    SecondaryAdapters.Add(vm);
                }
            }

            // Perbarui status adapter & pilihan dropdown cepat pada setiap kartu rule
            foreach (RuleItemViewModel rule in _allRules)
            {
                NetworkAdapterInfo? resolved = AdapterService.ResolveAdapter(rule.Model.AdapterId, rule.Model.AdapterName, _allAdapters);
                rule.UpdateAdapterStatus(resolved);
            }

            // Pertahankan pilihan adapter sebelumnya jika masih ada, jika tidak pilih adapter pertama (Default)
            AdapterItemViewModel? nextSelection = null;
            if (!string.IsNullOrWhiteSpace(prevSelectedId))
            {
                nextSelection = Adapters.FirstOrDefault(a => string.Equals(a.Id, prevSelectedId, StringComparison.OrdinalIgnoreCase));
            }
            if (nextSelection is null && !string.IsNullOrWhiteSpace(prevSelectedName))
            {
                nextSelection = Adapters.FirstOrDefault(a => string.Equals(a.Name, prevSelectedName, StringComparison.OrdinalIgnoreCase));
            }
            nextSelection ??= Adapters.FirstOrDefault();

            SelectedAdapter = nextSelection;
            UpdateAdapterRuleCounts();
            ApplyRuleFilter();
            NotifySelectionComputedProperties();
        }
        finally
        {
            _syncQuickAdaptersDepth--;
        }

        if (showToast)
        {
            int onlineCount = _allAdapters.Count(a => a.IsUp && a.HasIPv4);
            ShowToast($"Detected {onlineCount} active network adapter(s).", LogLevelKind.Info);
        }
    }

    private void LoadRulesFromStorage()
    {
        _syncQuickAdaptersDepth++;
        try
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
            UpdateAdapterRuleCounts();
            ApplyRuleFilter();
            NotifySelectionComputedProperties();
        }
        finally
        {
            _syncQuickAdaptersDepth--;
        }
    }

    public void SaveAllRules()
    {
        Storage.SaveRules(_allRules.Select(r => r.Model).ToList());
    }

    public async Task AddOrUpdateRuleAsync(AppRouteRule edited, bool isNew)
    {
        AppRouteRule? duplicatePortRule = ProxyManagerService.FindDuplicatePortRule(
            _allRules.Select(r => r.Model),
            edited.LocalPort,
            excludeRuleId: isNew ? null : edited.Id);
        if (duplicatePortRule is not null)
        {
            string conflictMsg = $"Local port {edited.LocalPort} is already assigned to rule '{duplicatePortRule.Name}'. Choose a different port.";
            AppendLocalLog(LogLevelKind.Warning, "RULE", edited.Name, conflictMsg);
            ShowToast(conflictMsg, LogLevelKind.Error);
            return;
        }

        RuleItemViewModel? restartTarget = null;
        AppRouteRule? previousSnapshot = null;
        RuleEditImpact? editImpact = null;
        bool wasRunning = false;
        bool isMainFirefox = false;

        _syncQuickAdaptersDepth++;
        try
        {
            if (isNew)
            {
                var vm = new RuleItemViewModel(edited);
                NetworkAdapterInfo? resolved = AdapterService.ResolveAdapter(edited.AdapterId, edited.AdapterName, _allAdapters);
                vm.UpdateAdapterStatus(resolved);
                _allRules.Add(vm);
                AppendLocalLog(LogLevelKind.Success, "RULE", edited.Name, $"Created route rule on 127.0.0.1:{edited.LocalPort} -> {edited.AdapterName}");
                ShowToast($"Rule '{edited.Name}' added to {edited.AdapterName}.", LogLevelKind.Success);
            }
            else
            {
                RuleItemViewModel? existing = _allRules.FirstOrDefault(r => r.Id == edited.Id);
                if (existing is not null)
                {
                    wasRunning = existing.IsRunning;
                    previousSnapshot = existing.Model.Clone();
                    CopyRuleProperties(edited, existing.Model);
                    existing.NotifyModelChanged();

                    isMainFirefox = existing.Model.LaunchMode == AppLaunchMode.FirefoxBrowser && !existing.Model.UseIsolatedProfile;
                    editImpact = AppRouteRule.EvaluateEditImpact(previousSnapshot, existing.Model);

                    if (editImpact.CleanupPreviousMainFirefoxRequired)
                    {
                        CleanupRuleIntegrationIfNeeded(previousSnapshot);
                    }

                    restartTarget = existing;

                    NetworkAdapterInfo? resolved = AdapterService.ResolveAdapter(existing.Model.AdapterId, existing.Model.AdapterName, _allAdapters);
                    existing.UpdateAdapterStatus(resolved);
                    AppendLocalLog(LogLevelKind.Info, "RULE", edited.Name, $"Updated route rule (port {edited.LocalPort}, adapter {edited.AdapterName})");
                }
            }

            SaveAllRules();

            // Pindah ke halaman adapter tujuan jika rule baru dibuat/dipindah ke adapter tersebut
            AdapterItemViewModel? targetAdapterVm = FindAdapterVm(edited.AdapterId, edited.AdapterName);
            if (targetAdapterVm is not null && !ReferenceEquals(SelectedAdapter, targetAdapterVm))
            {
                SelectedAdapter = targetAdapterVm;
            }

            UpdateAdapterRuleCounts();
            ApplyRuleFilter();
            NotifySelectionComputedProperties();
        }
        finally
        {
            _syncQuickAdaptersDepth--;
        }

        if (isNew || restartTarget is null)
        {
            return;
        }

        if (wasRunning && editImpact is not null && editImpact.AnyRuntimeChange && previousSnapshot is not null)
        {
            bool wasAppRunning = editImpact.AppRestartRequired &&
                previousSnapshot.LaunchMode != AppLaunchMode.ManualProxy &&
                await Task.Run(() => Launcher.IsRuleAppRunning(previousSnapshot));

            if (wasAppRunning)
            {
                AppendLocalLog(
                    LogLevelKind.Info,
                    "RULE",
                    restartTarget.Name,
                    "Rule launch/profile settings changed: closing running app before applying changes...");
                await Launcher.StopRuleAppAsync(previousSnapshot);
            }

            if (editImpact.ProxyRestartRequired)
            {
                await ProxyManager.StopRuleAsync(restartTarget.Id);
                restartTarget.UpdateRuntimeSnapshot(null);

                var (started, startMsg) = await ProxyManager.StartRuleAsync(restartTarget.Model, Settings, _allAdapters);
                if (!started)
                {
                    AppendLocalLog(LogLevelKind.Error, "RULE", restartTarget.Name, $"Proxy restart failed: {startMsg}");
                    ShowToast($"Rule '{restartTarget.Name}' updated, but proxy restart failed: {startMsg}", LogLevelKind.Error);
                    RefreshTelemetry();
                    return;
                }

                restartTarget.UpdateRuntimeSnapshot(ProxyManager.GetSnapshot(restartTarget.Id));
            }

            if (isMainFirefox)
            {
                var (applied, _, applyMsg) = Launcher.ApplyMainProfileRouting(restartTarget.Model);
                AppendLocalLog(applied ? LogLevelKind.Success : LogLevelKind.Warning, "PROFILE", restartTarget.Name, applyMsg);
            }

            if (wasAppRunning && restartTarget.CanLaunchApp)
            {
                var (launched, _, launchMsg) = Launcher.LaunchRule(restartTarget.Model);
                AppendLocalLog(launched ? LogLevelKind.Success : LogLevelKind.Error, "RULE", restartTarget.Name, launchMsg);
                string restartedScope = editImpact.ProxyRestartRequired ? "proxy & app restarted" : "app restarted";
                string failedScope = editImpact.ProxyRestartRequired
                    ? $"Rule '{restartTarget.Name}' updated & proxy restarted, but app relaunch failed: {launchMsg}"
                    : $"Rule '{restartTarget.Name}' updated, but app relaunch failed: {launchMsg}";
                ShowToast(
                    launched ? $"Rule '{restartTarget.Name}' updated — {restartedScope}." : failedScope,
                    launched ? LogLevelKind.Success : LogLevelKind.Error);
            }
            else if (editImpact.ProxyRestartRequired)
            {
                ShowToast($"Rule '{restartTarget.Name}' updated — proxy restarted.", LogLevelKind.Success);
            }
            else
            {
                ShowToast($"Rule '{restartTarget.Name}' updated.", LogLevelKind.Success);
            }

            RefreshTelemetry();
        }
        else if (wasRunning && isMainFirefox)
        {
            var (applied, _, applyMsg) = Launcher.ApplyMainProfileRouting(restartTarget.Model);
            AppendLocalLog(applied ? LogLevelKind.Success : LogLevelKind.Warning, "PROFILE", restartTarget.Name, applyMsg);
            ShowToast($"Rule '{restartTarget.Name}' updated.", LogLevelKind.Success);
        }
        else
        {
            ShowToast($"Rule '{restartTarget.Name}' updated.", LogLevelKind.Success);
        }
    }

    /// <summary>
    /// Mengganti adapter target sebuah rule lewat dropdown cepat.
    /// Jika proxy dan/atau aplikasi target sedang aktif/berjalan, keduanya akan di-restart otomatis ke adapter baru.
    /// </summary>
    public async Task QuickSwitchRuleAdapterAsync(RuleItemViewModel ruleVm, NetworkAdapterInfo newAdapter)
    {
        if (ruleVm.IsSwitchingAdapter)
        {
            return;
        }

        if (string.Equals(ruleVm.Model.AdapterId, newAdapter.Id, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(ruleVm.Model.AdapterName, newAdapter.Name, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        ruleVm.IsSwitchingAdapter = true;
        try
        {
            string previousAdapterName = ruleVm.Model.AdapterName;
            ruleVm.Model.AdapterId = newAdapter.Id;
            ruleVm.Model.AdapterName = newAdapter.Name;

            _syncQuickAdaptersDepth++;
            try
            {
                ruleVm.UpdateAdapterStatus(newAdapter);
                ruleVm.ClearConnectivityTestResult();
            }
            finally
            {
                _syncQuickAdaptersDepth--;
            }

            SaveAllRules();

            bool wasProxyRunning = ruleVm.IsRunning;
            bool wasAppRunning = ruleVm.CanLaunchApp &&
                await Task.Run(() => Launcher.IsRuleAppRunning(ruleVm.Model));

            if (wasAppRunning)
            {
                AppendLocalLog(
                    LogLevelKind.Info,
                    "SWITCH",
                    ruleVm.Name,
                    $"Switching adapter {previousAdapterName} -> {newAdapter.Name}: closing running app before restart...");
                await Launcher.StopRuleAppAsync(ruleVm.Model);
            }

            if (wasProxyRunning || wasAppRunning)
            {
                if (wasProxyRunning)
                {
                    await ProxyManager.StopRuleAsync(ruleVm.Id);
                    ruleVm.UpdateRuntimeSnapshot(null);
                }

                var (started, startMsg) = await ProxyManager.StartRuleAsync(ruleVm.Model, Settings, _allAdapters);
                if (!started)
                {
                    AppendLocalLog(LogLevelKind.Error, "SWITCH", ruleVm.Name, $"Proxy restart failed on {newAdapter.Name}: {startMsg}");
                    ShowToast($"Switched '{ruleVm.Name}' to {newAdapter.Name}, but proxy failed: {startMsg}", LogLevelKind.Error);
                    RefreshTelemetry();
                    SyncAfterRuleMove(newAdapter);
                    return;
                }

                ruleVm.UpdateRuntimeSnapshot(ProxyManager.GetSnapshot(ruleVm.Id));
            }

            string ifInfo = newAdapter.InterfaceIndex > 0 ? $", ifIndex={newAdapter.InterfaceIndex}" : string.Empty;
            if (wasAppRunning)
            {
                var (launched, _, launchMsg) = Launcher.LaunchRule(ruleVm.Model);
                AppendLocalLog(
                    launched ? LogLevelKind.Success : LogLevelKind.Error,
                    "SWITCH",
                    ruleVm.Name,
                    $"Switched to {newAdapter.Name} ({newAdapter.IPv4Address}{ifInfo}). {launchMsg}");
                ShowToast(
                    launched
                        ? $"Switched '{ruleVm.Name}' to {newAdapter.Name} — proxy & app restarted."
                        : $"Switched to {newAdapter.Name}, but app restart failed: {launchMsg}",
                    launched ? LogLevelKind.Success : LogLevelKind.Error);
            }
            else if (wasProxyRunning)
            {
                AppendLocalLog(
                    LogLevelKind.Success,
                    "SWITCH",
                    ruleVm.Name,
                    $"Switched to {newAdapter.Name} ({newAdapter.IPv4Address}{ifInfo}). Proxy restarted.");
                ShowToast($"Switched '{ruleVm.Name}' to {newAdapter.Name} — proxy restarted.", LogLevelKind.Success);
            }
            else
            {
                AppendLocalLog(
                    LogLevelKind.Info,
                    "SWITCH",
                    ruleVm.Name,
                    $"Switched adapter to {newAdapter.Name} ({newAdapter.IPv4Address}{ifInfo}).");
                ShowToast($"Switched '{ruleVm.Name}' to {newAdapter.Name}.", LogLevelKind.Info);
            }

            RefreshTelemetry();
            SyncAfterRuleMove(newAdapter);
        }
        finally
        {
            ruleVm.IsSwitchingAdapter = false;
        }
    }

    private void SyncAfterRuleMove(NetworkAdapterInfo targetAdapter)
    {
        _syncQuickAdaptersDepth++;
        try
        {
            AdapterItemViewModel? targetVm = FindAdapterVm(targetAdapter.Id, targetAdapter.Name);
            if (targetVm is not null && !ReferenceEquals(SelectedAdapter, targetVm))
            {
                SelectedAdapter = targetVm;
            }
            UpdateAdapterRuleCounts();
            ApplyRuleFilter();
            NotifySelectionComputedProperties();
        }
        finally
        {
            _syncQuickAdaptersDepth--;
        }
    }

    public async Task DeleteRuleAsync(RuleItemViewModel ruleVm)
    {
        if (ruleVm.IsRunning)
        {
            await ProxyManager.StopRuleAsync(ruleVm.Id);
        }
        CleanupRuleIntegrationIfNeeded(ruleVm.Model);
        _allRules.Remove(ruleVm);
        SaveAllRules();
        UpdateAdapterRuleCounts();
        ApplyRuleFilter();
        NotifySelectionComputedProperties();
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
            CleanupRuleIntegrationIfNeeded(ruleVm.Model);
            ruleVm.UpdateRuntimeSnapshot(null);

            if (ruleVm.LaunchMode == AppLaunchMode.FirefoxBrowser &&
                !ruleVm.UseIsolatedProfile &&
                await Task.Run(() => Launcher.IsRuleAppRunning(ruleVm.Model)))
            {
                ShowToast($"Stopped proxy for '{ruleVm.Name}'. Restart Firefox if still open to restore direct connection.", LogLevelKind.Info);
            }
            else
            {
                ShowToast($"Stopped proxy for '{ruleVm.Name}'.", LogLevelKind.Info);
            }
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

            if (ruleVm.LaunchMode == AppLaunchMode.FirefoxBrowser && !ruleVm.UseIsolatedProfile)
            {
                var (applied, _, applyMsg) = Launcher.ApplyMainProfileRouting(ruleVm.Model);
                if (!applied)
                {
                    AppendLocalLog(LogLevelKind.Warning, "PROFILE", ruleVm.Name, applyMsg);
                    ShowToast(applyMsg, LogLevelKind.Warning);
                }
                else
                {
                    AppendLocalLog(LogLevelKind.Success, "PROFILE", ruleVm.Name, applyMsg);
                    bool isRunning = await Task.Run(() => Launcher.IsRuleAppRunning(ruleVm.Model));
                    ShowToast(
                        isRunning
                            ? "Proxy active & Firefox Main Profile configured. Click 'Launch App' to restart Firefox and apply routing."
                            : "Proxy started & Firefox Main Profile ready — open Firefox normally or click 'Launch App'.",
                        LogLevelKind.Success);
                }
                return true;
            }

            ShowToast(message, LogLevelKind.Success);
            return true;
        }

        ShowToast(message, LogLevelKind.Error);
        return false;
    }

    [RelayCommand]
    public async Task StartAllRulesAsync()
    {
        List<RuleItemViewModel> targets = GetRulesForSelectedAdapter().Where(r => !r.IsRunning).ToList();
        int started = 0;
        foreach (RuleItemViewModel rule in targets)
        {
            if (await StartRuleAsync(rule))
            {
                started++;
            }
        }
        RefreshTelemetry();
        if (started == 0)
        {
            string scope = SelectedAdapter is not null ? $" on {SelectedAdapter.Name}" : string.Empty;
            ShowToast($"No stopped routes to start{scope}.", LogLevelKind.Info);
        }
    }

    [RelayCommand]
    public async Task StopAllRulesAsync()
    {
        List<RuleItemViewModel> targets = GetRulesForSelectedAdapter().Where(r => r.IsRunning).ToList();
        foreach (RuleItemViewModel rule in targets)
        {
            await ProxyManager.StopRuleAsync(rule.Id);
            CleanupRuleIntegrationIfNeeded(rule.Model);
            rule.UpdateRuntimeSnapshot(null);
        }
        RefreshTelemetry();
        string scope = SelectedAdapter is not null ? $" on {SelectedAdapter.Name}" : string.Empty;
        ShowToast(
            targets.Count > 0
                ? $"Stopped {targets.Count} active proxy route(s){scope}."
                : $"No active proxy routes running{scope}.",
            LogLevelKind.Info);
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

        bool isAppRunning = await Task.Run(() => Launcher.IsRuleAppRunning(ruleVm.Model));
        if (isAppRunning && ruleVm.LaunchMode == AppLaunchMode.FirefoxBrowser && !ruleVm.UseIsolatedProfile)
        {
            AppendLocalLog(LogLevelKind.Info, "LAUNCH", ruleVm.Name, "Restarting open Firefox (Main Profile) to apply SplitConnect routing...");
            await Launcher.StopRuleAppAsync(ruleVm.Model);
        }
        else if (isAppRunning && ruleVm.LaunchMode == AppLaunchMode.FirefoxBrowser && ruleVm.UseIsolatedProfile)
        {
            ShowToast($"'{ruleVm.Name}' isolated Firefox window is already open.", LogLevelKind.Info);
            return;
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

            ruleVm.ApplyConnectivityTestResult(res);
            if (res.Success)
            {
                string loc = string.IsNullOrWhiteSpace(res.LocationSummary) ? string.Empty : $" · {res.LocationSummary}";
                ShowToast($"'{ruleVm.Name}' verified via {adapter.Name} -> {res.PublicIp}{loc} ({res.LatencyMs} ms)", LogLevelKind.Success);
            }
            else
            {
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
                string cc = string.IsNullOrWhiteSpace(res.CountryCode) ? string.Empty : $" · {res.CountryCode}";
                adapterVm.PublicIpInfo = $"Public IP: {res.PublicIp}{cc} ({res.LatencyMs} ms)";
                adapterVm.PublicIpColorHex = "#3fb950";
                ShowToast($"{adapterVm.Name} -> Public IP {res.PublicIp}{cc} ({res.LatencyMs} ms)", LogLevelKind.Success);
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

    public async Task StartAllRoutesGlobalAsync()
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
            ShowToast("All configured routes are already running.", LogLevelKind.Info);
        }
    }

    public async Task StopAllRoutesGlobalAsync()
    {
        await ProxyManager.StopAllAsync();
        foreach (RuleItemViewModel rule in _allRules)
        {
            CleanupRuleIntegrationIfNeeded(rule.Model);
            rule.UpdateRuntimeSnapshot(null);
        }
        RefreshTelemetry();
        ShowToast("Stopped all active proxy routes.", LogLevelKind.Info);
    }

    public void LogMinimizedToTray()
    {
        AppendLocalLog(
            LogLevelKind.Info,
            "TRAY",
            "SYSTEM",
            "Window hidden to System Tray. Active proxy routes continue running in the background.");
    }

    public void ApplySettings(AppSettings updated)
    {
        Settings = updated;
        Storage.SaveSettings(Settings);
        RefreshOpenVpnBinaryStatus();
        SettingsApplied?.Invoke(Settings);
        ShowToast("Settings saved to portable data/settings.json.", LogLevelKind.Success);
    }

    public void RefreshOpenVpnBinaryStatus()
    {
        OpenVpnBinaryInfo info = VpnService.DetectOpenVpnBinary(Settings.CustomOpenVpnExecutablePath);
        if (!info.IsAvailable)
        {
            OpenVpnBinaryStatusText = "Binary missing";
            OpenVpnBinaryColorHex = "#e3b341";
            NeedsOpenVpnDriverOrBinary = true;
            OpenVpnSetupButtonText = "Download Portable + Driver";
        }
        else if (!info.HasAnyVirtualDriver)
        {
            OpenVpnBinaryStatusText = "Driver missing";
            OpenVpnBinaryColorHex = "#e3b341";
            NeedsOpenVpnDriverOrBinary = true;
            OpenVpnSetupButtonText = "Install Virtual Driver";
        }
        else
        {
            OpenVpnBinaryStatusText = $"{info.SourceLabel} · {info.DriverSummary}";
            OpenVpnBinaryColorHex = "#3fb950";
            NeedsOpenVpnDriverOrBinary = false;
        }
        NotifyVpnCompactStatus();
    }

    private void NotifyVpnCompactStatus()
    {
        OnPropertyChanged(nameof(VpnCompactStatusText));
        OnPropertyChanged(nameof(VpnCompactStatusColorHex));
    }

    [RelayCommand]
    public async Task InstallOpenVpnPortableOrDriverAsync()
    {
        if (IsInstallingOpenVpn)
        {
            return;
        }

        OpenVpnBinaryInfo info = VpnService.DetectOpenVpnBinary(Settings.CustomOpenVpnExecutablePath);
        if (info.IsFullyReady)
        {
            RefreshOpenVpnBinaryStatus();
            return;
        }

        IsInstallingOpenVpn = true;
        IsVpnPanelExpanded = true;
        OpenVpnInstallPercent = 0;
        OpenVpnInstallStatusText = info.IsAvailable
            ? "Preparing virtual VPN driver installer..."
            : "Preparing portable OpenVPN + driver download...";

        var progress = new Progress<OpenVpnDownloadProgress>(p =>
        {
            Dispatcher.UIThread.Post(() =>
            {
                OpenVpnInstallPercent = p.Percent;
                OpenVpnInstallStatusText = p.StageMessage;
            });
        });

        try
        {
            var downloader = new OpenVpnPortableDownloader(Paths);
            var (success, message) = !info.IsAvailable
                ? await downloader.DownloadAndSetupFullPortableAsync(installDriverIfMissing: true, progress)
                : await downloader.InstallVirtualDriversAsync(progress);

            AppendLocalLog(success ? LogLevelKind.Success : LogLevelKind.Warning, "OVPN", "SETUP", message);
            ShowToast(message, success ? LogLevelKind.Success : LogLevelKind.Warning);
            RefreshOpenVpnBinaryStatus();
            if (success)
            {
                RefreshAdaptersInternal(showToast: false);
            }
        }
        finally
        {
            IsInstallingOpenVpn = false;
            OpenVpnInstallStatusText = string.Empty;
        }
    }

    private void LoadVpnProfilesFromStorage()
    {
        VpnProfiles.Clear();
        List<OpenVpnProfile> loaded = Storage.LoadVpnProfiles();
        foreach (OpenVpnProfile profile in loaded)
        {
            VpnProfiles.Add(new VpnProfileItemViewModel(profile));
        }
        OnPropertyChanged(nameof(HasVpnProfiles));
        OnPropertyChanged(nameof(HasNoVpnProfiles));
        NotifyVpnCompactStatus();
    }

    private void SaveAllVpnProfiles()
    {
        Storage.SaveVpnProfiles(VpnProfiles.Select(p => p.Model).ToList());
    }

    public void AddOrUpdateVpnProfile(OpenVpnProfile edited, string? importedSourceOvpnPath, bool isNew)
    {
        if (!string.IsNullOrWhiteSpace(importedSourceOvpnPath) && File.Exists(importedSourceOvpnPath))
        {
            edited.OvpnFileName = VpnService.ImportOvpnFile(importedSourceOvpnPath, edited.Id);
        }

        if (isNew)
        {
            VpnProfiles.Add(new VpnProfileItemViewModel(edited));
            IsVpnPanelExpanded = true;
            AppendLocalLog(LogLevelKind.Success, "OVPN", edited.Name, $"Imported OpenVPN profile ({edited.OvpnFileName}).");
            ShowToast($"OpenVPN profile '{edited.Name}' imported.", LogLevelKind.Success);
        }
        else
        {
            VpnProfileItemViewModel? existing = VpnProfiles.FirstOrDefault(p => p.Id == edited.Id);
            if (existing is not null)
            {
                existing.Model.Name = edited.Name;
                existing.Model.OvpnFileName = edited.OvpnFileName;
                existing.Model.RemoteHost = edited.RemoteHost;
                existing.Model.RemotePort = edited.RemotePort;
                existing.Model.Protocol = edited.Protocol;
                existing.Model.RequiresAuthUserPass = edited.RequiresAuthUserPass;
                existing.Model.Username = edited.Username;
                existing.Model.ProtectedPassword = edited.ProtectedPassword;
                existing.Model.SplitOnlyMode = edited.SplitOnlyMode;
                existing.Model.SplitRouteMetric = edited.SplitRouteMetric;
                existing.Model.UseWintun = edited.UseWintun;
                existing.Model.ExtraOpenVpnArgs = edited.ExtraOpenVpnArgs;
                existing.Model.Notes = edited.Notes;
                existing.NotifyModelChanged();
                AppendLocalLog(LogLevelKind.Info, "OVPN", edited.Name, "Updated OpenVPN profile.");
                ShowToast($"OpenVPN profile '{edited.Name}' updated.", LogLevelKind.Success);
            }
        }

        SaveAllVpnProfiles();
        OnPropertyChanged(nameof(HasVpnProfiles));
        OnPropertyChanged(nameof(HasNoVpnProfiles));
        NotifyVpnCompactStatus();
    }

    public async Task DeleteVpnProfileAsync(VpnProfileItemViewModel vm)
    {
        if (VpnService.IsConnectedOrConnecting(vm.Id))
        {
            await VpnService.DisconnectAsync(vm.Id);
        }

        VpnService.DeleteOvpnFiles(vm.Model);
        VpnProfiles.Remove(vm);
        SaveAllVpnProfiles();
        OnPropertyChanged(nameof(HasVpnProfiles));
        OnPropertyChanged(nameof(HasNoVpnProfiles));
        NotifyVpnCompactStatus();
        AppendLocalLog(LogLevelKind.Warning, "OVPN", vm.Name, "Deleted OpenVPN profile.");
        ShowToast($"OpenVPN profile '{vm.Name}' deleted.", LogLevelKind.Warning);
    }

    [RelayCommand]
    public async Task ToggleVpnConnectionAsync(VpnProfileItemViewModel? vm)
    {
        if (vm is null || vm.State == OpenVpnConnectionState.Disconnecting)
        {
            return;
        }

        if (VpnService.IsConnectedOrConnecting(vm.Id))
        {
            await VpnService.DisconnectAsync(vm.Id);
            vm.UpdateRuntimeStatus(VpnService.GetStatus(vm.Id));
            NotifyVpnCompactStatus();
            ShowToast($"Disconnected OpenVPN '{vm.Name}'.", LogLevelKind.Info);
            return;
        }

        var (success, message) = await VpnService.ConnectAsync(vm.Model, Settings);
        OpenVpnRuntimeStatus status = VpnService.GetStatus(vm.Id);
        vm.UpdateRuntimeStatus(status);
        NotifyVpnCompactStatus();

        if (success)
        {
            ShowToast(message, LogLevelKind.Info);
        }
        else if (status.State != OpenVpnConnectionState.Error || string.IsNullOrWhiteSpace(status.LastError))
        {
            ShowToast(message, LogLevelKind.Warning);
        }
    }

    private void OnVpnStatusChanged(OpenVpnRuntimeStatus status)
    {
        Dispatcher.UIThread.Post(() =>
        {
            VpnProfileItemViewModel? vm = VpnProfiles.FirstOrDefault(p => p.Id == status.ProfileId);
            if (vm is not null)
            {
                vm.UpdateRuntimeStatus(status);
            }
            NotifyVpnCompactStatus();

            if (status.State == OpenVpnConnectionState.Error && !string.IsNullOrWhiteSpace(status.LastError))
            {
                ShowToast($"OpenVPN error: {status.LastError}", LogLevelKind.Error);
            }

            if (status.State is OpenVpnConnectionState.Connected or OpenVpnConnectionState.Disconnected)
            {
                _ = RefreshAdaptersAfterDelayAsync();
            }
        });
    }

    private async Task RefreshAdaptersAfterDelayAsync()
    {
        await Task.Delay(700);
        Dispatcher.UIThread.Post(() => RefreshAdaptersInternal(showToast: false));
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

    private List<RuleItemViewModel> GetRulesForSelectedAdapter()
    {
        if (SelectedAdapter is null)
        {
            return _allRules.ToList();
        }

        return _allRules.Where(r => RuleMatchesAdapter(r.Model, SelectedAdapter.Model)).ToList();
    }

    private static bool RuleMatchesAdapter(AppRouteRule rule, NetworkAdapterInfo adapter)
    {
        if (!string.IsNullOrWhiteSpace(rule.AdapterId) &&
            string.Equals(rule.AdapterId, adapter.Id, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return !string.IsNullOrWhiteSpace(rule.AdapterName) &&
            string.Equals(rule.AdapterName, adapter.Name, StringComparison.OrdinalIgnoreCase);
    }

    private AdapterItemViewModel? FindAdapterVm(string adapterId, string adapterName)
    {
        if (!string.IsNullOrWhiteSpace(adapterId))
        {
            AdapterItemViewModel? byId = Adapters.FirstOrDefault(
                a => string.Equals(a.Id, adapterId, StringComparison.OrdinalIgnoreCase));
            if (byId is not null)
            {
                return byId;
            }
        }

        if (!string.IsNullOrWhiteSpace(adapterName))
        {
            return Adapters.FirstOrDefault(
                a => string.Equals(a.Name, adapterName, StringComparison.OrdinalIgnoreCase));
        }

        return null;
    }

    private void UpdateAdapterRuleCounts()
    {
        int splitTotal = 0;
        int splitActive = 0;
        var matchedRuleIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (AdapterItemViewModel adapter in Adapters)
        {
            int count = 0;
            int active = 0;
            foreach (RuleItemViewModel rule in _allRules)
            {
                if (RuleMatchesAdapter(rule.Model, adapter.Model))
                {
                    count++;
                    matchedRuleIds.Add(rule.Id);
                    if (rule.IsRunning)
                    {
                        active++;
                    }
                }
            }

            adapter.RuleCount = count;
            adapter.ActiveRuleCount = active;

            if (!adapter.IsDefault)
            {
                splitTotal += count;
                splitActive += active;
            }
        }

        OfflineRulesCount = _allRules.Count(r => !matchedRuleIds.Contains(r.Id));

        string appWord = splitTotal == 1 ? "app" : "apps";
        SplitOverviewText = splitActive > 0
            ? $"{splitTotal} {appWord} routed to additional adapters ({splitActive} active)"
            : $"{splitTotal} {appWord} routed to additional adapters";
    }

    private void ApplyRuleFilter()
    {
        _syncQuickAdaptersDepth++;
        try
        {
            FilteredRules.Clear();
            if (SelectedAdapter is null)
            {
                return;
            }

            string q = SearchQuery.Trim();
            foreach (RuleItemViewModel rule in _allRules)
            {
                if (!RuleMatchesAdapter(rule.Model, SelectedAdapter.Model))
                {
                    continue;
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
        }
        finally
        {
            _syncQuickAdaptersDepth--;
        }

        OnPropertyChanged(nameof(HasFilteredRules));
        OnPropertyChanged(nameof(ShowSecondaryEmptyState));
        OnPropertyChanged(nameof(ShowDefaultPinnedRules));
    }

    private void NotifySelectionComputedProperties()
    {
        OnPropertyChanged(nameof(HasSelectedAdapter));
        OnPropertyChanged(nameof(HasNoAdapters));
        OnPropertyChanged(nameof(IsSelectedAdapterDefault));
        OnPropertyChanged(nameof(IsSelectedAdapterSecondary));
        OnPropertyChanged(nameof(HasSecondaryAdapters));
        OnPropertyChanged(nameof(HasNoSecondaryAdapters));
        OnPropertyChanged(nameof(HasFilteredRules));
        OnPropertyChanged(nameof(ShowSecondaryEmptyState));
        OnPropertyChanged(nameof(ShowDefaultPinnedRules));
        OnPropertyChanged(nameof(SelectedAdapterAddButtonText));
        OnPropertyChanged(nameof(SelectedAdapterSearchPlaceholder));
        OnPropertyChanged(nameof(SelectedAdapterEmptyTitle));
        OnPropertyChanged(nameof(SelectedAdapterEmptySubtitle));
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

        UpdateAdapterRuleCounts();
        ActiveSummaryText = activeRoutes == 1 ? "1 active route" : $"{activeRoutes} active routes";
        TotalTrafficText = $"TX {RuleItemViewModel.FormatBytes(totalSent)}  |  RX {RuleItemViewModel.FormatBytes(totalRecv)}";
    }

    private void OnStorageWarning(string message)
    {
        AppendLocalLog(LogLevelKind.Warning, "STORAGE", "SYSTEM", message);
        ShowToast(message, LogLevelKind.Warning);
    }

    private void OnCoreLogEmitted(TrafficLogEntry entry)
    {
        if (Settings is null || Settings.WriteFileLogs)
        {
            _fileLogSink.Write(entry);
        }

        Dispatcher.UIThread.Post(() =>
        {
            LiveLogs.Add(new LogLineViewModel(entry));
            int limit = Math.Clamp(Settings?.MaxLiveLogEntries ?? 500, 100, 2000);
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

    private void CleanupRuleIntegrationIfNeeded(AppRouteRule rule)
    {
        if (rule.LaunchMode != AppLaunchMode.FirefoxBrowser || rule.UseIsolatedProfile)
        {
            return;
        }

        var (cleaned, profileDir) = Launcher.CleanupMainProfileRouting(rule);
        if (cleaned && !string.IsNullOrWhiteSpace(profileDir))
        {
            AppendLocalLog(LogLevelKind.Info, "PROFILE", rule.Name, $"Cleaned SplitConnect PAC routing from Firefox Main Profile ({profileDir}).");
        }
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
