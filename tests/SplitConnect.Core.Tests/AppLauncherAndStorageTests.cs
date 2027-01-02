using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using SplitConnect.Core.Launching;
using SplitConnect.Core.Models;
using SplitConnect.Core.Networking;
using SplitConnect.Core.Storage;
using SplitConnect.Core.Updates;
using Xunit;

namespace SplitConnect.Core.Tests;

public sealed class AppLauncherAndStorageTests
{
    [Fact]
    public void PrepareLaunchSpec_Chromium_IncludesSocks5AndHostResolverRulesAndIsolatedProfile()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "SplitConnectTest_" + Guid.NewGuid().ToString("N"));
        try
        {
            var paths = new PortablePaths(tempDir);
            var launcher = new AppLauncherService(paths);
            var rule = new AppRouteRule
            {
                Id = "r-edge",
                Name = "Edge IndiHome",
                LaunchMode = AppLaunchMode.ChromiumBrowser,
                ExecutablePath = @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
                LocalPort = 10801,
                UseIsolatedProfile = true,
                UseBoundDns = true
            };

            AppLaunchSpec spec = launcher.PrepareLaunchSpec(rule, writeProfileFiles: false);

            Assert.Contains($"--proxy-server=\"{rule.Socks5Endpoint}\"", spec.Arguments);
            Assert.Contains("--host-resolver-rules=", spec.Arguments);
            Assert.Contains("--user-data-dir=", spec.Arguments);
            Assert.NotNull(spec.IsolatedProfileDirectory);
            Assert.EndsWith("edge-indihome", spec.IsolatedProfileDirectory);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void PrepareLaunchSpec_Firefox_WritesUserJsWithSocks5AndRemoteDns()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "SplitConnectTest_" + Guid.NewGuid().ToString("N"));
        try
        {
            var paths = new PortablePaths(tempDir);
            var launcher = new AppLauncherService(paths);
            var rule = new AppRouteRule
            {
                Id = "r-ff",
                Name = "Firefox Tethering",
                LaunchMode = AppLaunchMode.FirefoxBrowser,
                ExecutablePath = @"C:\Program Files\Mozilla Firefox\firefox.exe",
                LocalPort = 10802,
                UseIsolatedProfile = true,
                UseBoundDns = true
            };

            AppLaunchSpec spec = launcher.PrepareLaunchSpec(rule, writeProfileFiles: true);

            Assert.Contains("-no-remote", spec.Arguments);
            Assert.Contains("-profile", spec.Arguments);
            Assert.NotNull(spec.IsolatedProfileDirectory);

            string userJsPath = Path.Combine(spec.IsolatedProfileDirectory!, "user.js");
            Assert.True(File.Exists(userJsPath));

            string content = File.ReadAllText(userJsPath);
            Assert.Contains("user_pref(\"network.proxy.socks_port\", 10802);", content);
            Assert.Contains("user_pref(\"network.proxy.socks_remote_dns\", true);", content);
            Assert.Contains("user_pref(\"network.trr.mode\", 5);", content);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void PrepareLaunchSpec_CliEnvironment_PopulatesProxyEnvVars()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "SplitConnectTest_" + Guid.NewGuid().ToString("N"));
        try
        {
            var launcher = new AppLauncherService(new PortablePaths(tempDir));
            var rule = new AppRouteRule
            {
                Id = "r-cli",
                Name = "PowerShell",
                LaunchMode = AppLaunchMode.CliEnvironment,
                ExecutablePath = @"C:\Windows\System32\cmd.exe",
                LocalPort = 10805
            };

            AppLaunchSpec spec = launcher.PrepareLaunchSpec(rule, writeProfileFiles: false);

            Assert.Equal(rule.HttpEndpoint, spec.EnvironmentVariables["HTTP_PROXY"]);
            Assert.Equal(rule.HttpEndpoint, spec.EnvironmentVariables["HTTPS_PROXY"]);
            Assert.Equal(rule.Socks5Endpoint, spec.EnvironmentVariables["ALL_PROXY"]);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void JsonStorageService_SavesAndReloadsRulesAndSettingsAtomically()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "SplitConnectTest_" + Guid.NewGuid().ToString("N"));
        try
        {
            var storage = new JsonStorageService(new PortablePaths(tempDir));
            var rules = new List<AppRouteRule>
            {
                new()
                {
                    Id = "custom-1",
                    Name = "Brave VPN",
                    LaunchMode = AppLaunchMode.ChromiumBrowser,
                    AdapterName = "Wi-Fi",
                    LocalPort = 10901,
                    AutoStartProxy = true
                }
            };

            storage.SaveRules(rules);
            List<AppRouteRule> loaded = storage.LoadRules();

            Assert.Single(loaded);
            Assert.Equal("Brave VPN", loaded[0].Name);
            Assert.Equal(10901, loaded[0].LocalPort);
            Assert.True(loaded[0].AutoStartProxy);

            var settings = new AppSettings { DefaultFallbackDns = "8.8.8.8", ConnectTimeoutMs = 7500 };
            storage.SaveSettings(settings);
            AppSettings loadedSettings = storage.LoadSettings();

            Assert.Equal("8.8.8.8", loadedSettings.DefaultFallbackDns);
            Assert.Equal(7500, loadedSettings.ConnectTimeoutMs);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Theory]
    [InlineData(NetworkInterfaceType.Wireless80211, "Wi-Fi", "Intel Wi-Fi 6E AX211", AdapterKind.WiFi)]
    [InlineData(NetworkInterfaceType.Ethernet, "Ethernet 2", "Remote NDIS based Internet Sharing Device", AdapterKind.UsbTethering)]
    [InlineData(NetworkInterfaceType.Ethernet, "Ethernet", "Realtek PCIe GbE Family Controller", AdapterKind.Ethernet)]
    [InlineData(NetworkInterfaceType.Tunnel, "WireGuard", "WireGuard Tunnel", AdapterKind.Vpn)]
    public void ClassifyAdapter_IdentifiesAdapterKind(
        NetworkInterfaceType type, string name, string desc, AdapterKind expected)
    {
        Assert.Equal(expected, NetworkAdapterService.ClassifyAdapter(type, name, desc));
    }

    [Fact]
    public void GitHubUpdateService_ParsesReleaseAndComparesVersions()
    {
        const string baseUrl = "https://example.invalid/aozora-kenzu/SplitConnect/releases";
        string sampleJson = $$"""
        {
          "tag_name": "v1.2.0",
          "name": "SplitConnect - v1.2.0",
          "body": "Added new routing features.",
          "html_url": "{{baseUrl}}/tag/v1.2.0",
          "published_at": "2026-12-20T10:00:00Z",
          "assets": [
            {
              "name": "SplitConnect.exe",
              "browser_download_url": "{{baseUrl}}/download/v1.2.0/SplitConnect.exe"
            },
            {
              "name": "SplitConnect.exe.sha256",
              "browser_download_url": "{{baseUrl}}/download/v1.2.0/SplitConnect.exe.sha256"
            }
          ]
        }
        """;

        UpdateCheckResult result = GitHubUpdateService.ParseReleaseJson(sampleJson, "1.0.0");

        Assert.True(result.IsUpdateAvailable);
        Assert.Equal("1.2.0", result.LatestVersion);
        Assert.EndsWith("SplitConnect.exe", result.ExeDownloadUrl);
        Assert.EndsWith("SplitConnect.exe.sha256", result.Sha256DownloadUrl);

        Assert.False(GitHubUpdateService.IsNewerVersion("1.2.0", "v1.2.0"));
        Assert.True(GitHubUpdateService.IsNewerVersion("1.0.0", "v1.0.1"));

        string hash = GitHubUpdateService.ExtractSha256Token(
            "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855  SplitConnect.exe");
        Assert.Equal("e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855", hash);
    }

    [Fact]
    public void BoundSocketConnector_EncodesAndAppliesIpUnicastIfOnWindows()
    {
        int encoded = BoundSocketConnector.EncodeUnicastInterfaceIndex(18);
        byte[] bytes = BitConverter.GetBytes(encoded);
        // Network byte order (big-endian): 0x00, 0x00, 0x00, 0x12
        Assert.Equal(new byte[] { 0x00, 0x00, 0x00, 18 }, bytes);

        // Pada loopback, TryBindToInterface tetap bind tanpa memaksa IP_UNICAST_IF
        using (var loopbackSock = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
        {
            bool applied = BoundSocketConnector.TryBindToInterface(loopbackSock, IPAddress.Loopback, 18);
            Assert.False(applied);
            Assert.Equal(IPAddress.Loopback, ((IPEndPoint)loopbackSock.LocalEndPoint!).Address);
        }

        // Pada adapter aktif non-loopback di Windows, IP_UNICAST_IF harus berhasil diterapkan
        if (OperatingSystem.IsWindows())
        {
            var service = new NetworkAdapterService();
            NetworkAdapterInfo? active = service.GetAdapters().FirstOrDefault(a => a.IsUp && a.HasIPv4 && a.InterfaceIndex > 0);
            if (active is not null && IPAddress.TryParse(active.IPv4Address, out IPAddress? ip))
            {
                using var tcpSock = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                bool appliedTcp = BoundSocketConnector.TryBindToInterface(tcpSock, ip, active.InterfaceIndex);
                Assert.True(appliedTcp);

                using var udpSock = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                bool appliedUdp = BoundSocketConnector.TryBindToInterface(udpSock, ip, active.InterfaceIndex);
                Assert.True(appliedUdp);
            }
        }
    }

    [Fact]
    public async Task AppLauncherService_TracksDetectsAndStopsRunningRuleProcess()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        string? ownCmdLine = AppLauncherService.TryGetProcessCommandLine(Environment.ProcessId);
        Assert.False(string.IsNullOrWhiteSpace(ownCmdLine));

        string tempDir = Path.Combine(Path.GetTempPath(), "SplitConnectTest_" + Guid.NewGuid().ToString("N"));
        try
        {
            var launcher = new AppLauncherService(new PortablePaths(tempDir));
            var rule = new AppRouteRule
            {
                Id = "r-track-test",
                Name = "Ping Tracker Test",
                LaunchMode = AppLaunchMode.CliEnvironment,
                ExecutablePath = Path.Combine(Environment.SystemDirectory, "ping.exe"),
                ExtraArguments = "-n 15 127.0.0.1",
                LocalPort = 10899
            };

            Assert.False(launcher.IsRuleAppRunning(rule));

            var (success, pid, _) = launcher.LaunchRule(rule);
            Assert.True(success);
            Assert.NotNull(pid);
            Assert.True(launcher.IsRuleAppRunning(rule));

            int stopped = await launcher.StopRuleAppAsync(rule);
            Assert.True(stopped >= 1);
            Assert.False(launcher.IsRuleAppRunning(rule));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void JsonStorageService_PersistsTraySettingsAndStartsWithEmptyRules()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "SplitConnectTest_" + Guid.NewGuid().ToString("N"));
        try
        {
            var storage = new JsonStorageService(new PortablePaths(tempDir));

            // Instalasi baru mulai kosong tanpa rule preset pada jaringan default
            List<AppRouteRule> initialRules = storage.LoadRules();
            Assert.Empty(initialRules);

            AppSettings defaults = storage.LoadSettings();
            Assert.True(defaults.EnableSystemTray);
            Assert.True(defaults.MinimizeToTrayOnClose);
            Assert.False(defaults.StartMinimizedToTray);

            var custom = new AppSettings
            {
                EnableSystemTray = true,
                MinimizeToTrayOnClose = false,
                StartMinimizedToTray = true
            };
            storage.SaveSettings(custom);

            AppSettings reloaded = storage.LoadSettings();
            Assert.True(reloaded.EnableSystemTray);
            Assert.False(reloaded.MinimizeToTrayOnClose);
            Assert.True(reloaded.StartMinimizedToTray);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void NetworkAdapterService_MarksSingleDefaultAdapterFirstWhenOnline()
    {
        var service = new NetworkAdapterService();
        IReadOnlyList<NetworkAdapterInfo> adapters = service.GetAdapters();
        if (adapters.Any(a => a.IsUp && a.HasGateway && a.HasIPv4))
        {
            Assert.Equal(1, adapters.Count(a => a.IsDefault));
            Assert.True(adapters[0].IsDefault);
            Assert.EndsWith("(Default)", adapters[0].QuickLabel, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void FirefoxProfileManager_PrefersInstallDefaultOverLegacyProfileDefault()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "SplitConnectFF_" + Guid.NewGuid().ToString("N"));
        try
        {
            string legacyDir = Path.Combine(tempDir, "Profiles", "qmj6l3as.default");
            string releaseDir = Path.Combine(tempDir, "Profiles", "n58jqnwa.default-release");
            Directory.CreateDirectory(legacyDir);
            Directory.CreateDirectory(releaseDir);

            File.WriteAllText(Path.Combine(tempDir, "installs.ini"), """
                [308046B0AF4A39CB]
                Default=Profiles/n58jqnwa.default-release
                Locked=1
                """);

            File.WriteAllText(Path.Combine(tempDir, "profiles.ini"), """
                [Profile0]
                Name=default-release
                IsRelative=1
                Path=Profiles/n58jqnwa.default-release

                [Install308046B0AF4A39CB]
                Default=Profiles/n58jqnwa.default-release
                Locked=1

                [Profile1]
                Name=default
                IsRelative=1
                Path=Profiles/qmj6l3as.default
                Default=1
                """);

            string? resolved = FirefoxProfileManager.ResolveDefaultProfileFromDirectory(tempDir);
            Assert.Equal(Path.GetFullPath(releaseDir), resolved);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void FirefoxProfileManager_ApplyAndRemoveManagedUserJs_PreservesExistingUserPrefs()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "SplitConnectFF_" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(tempDir);
            string userJsPath = Path.Combine(tempDir, "user.js");
            string existingPref = "user_pref(\"browser.tabs.warnOnClose\", false);";
            File.WriteAllText(userJsPath, existingPref + Environment.NewLine);

            var rule = new AppRouteRule
            {
                Name = "Firefox Main",
                LaunchMode = AppLaunchMode.FirefoxBrowser,
                LocalPort = 10801,
                UseIsolatedProfile = false,
                UseBoundDns = true
            };

            string block = FirefoxProfileManager.BuildMainProfileManagedBlock(rule);
            FirefoxProfileManager.ApplyManagedUserJs(tempDir, block);

            string applied = File.ReadAllText(userJsPath);
            Assert.Contains(existingPref, applied);
            Assert.Contains(FirefoxProfileManager.ManagedStartMarker, applied);
            Assert.Contains("http://127.0.0.1:10801/splitconnect.pac", applied);

            // Re-apply dengan port baru tidak boleh menduplikasi marker
            rule.LocalPort = 10809;
            FirefoxProfileManager.ApplyManagedUserJs(tempDir, FirefoxProfileManager.BuildMainProfileManagedBlock(rule));
            string reapplied = File.ReadAllText(userJsPath);
            Assert.Equal(1, reapplied.Split(FirefoxProfileManager.ManagedStartMarker).Length - 1);
            Assert.Contains("http://127.0.0.1:10809/splitconnect.pac", reapplied);

            // Remove mempertahankan preferensi user
            Assert.True(FirefoxProfileManager.RemoveManagedUserJs(tempDir));
            string afterRemove = File.ReadAllText(userJsPath);
            Assert.Contains(existingPref, afterRemove);
            Assert.DoesNotContain(FirefoxProfileManager.ManagedStartMarker, afterRemove);

            // Jika user.js hanya berisi blok SplitConnect, file harus terhapus bersih
            File.Delete(userJsPath);
            FirefoxProfileManager.ApplyManagedUserJs(tempDir, block);
            Assert.True(File.Exists(userJsPath));
            Assert.True(FirefoxProfileManager.RemoveManagedUserJs(tempDir));
            Assert.False(File.Exists(userJsPath));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void FirefoxProfileManager_CleanupPrefsJsIfManaged_OnlyCleansSplitConnectPrefs()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "SplitConnectFF_" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(tempDir);
            string prefsPath = Path.Combine(tempDir, "prefs.js");

            // 1. prefs.js manual milik user tanpa splitconnect.pac tidak boleh diubah
            string manualContent =
                "user_pref(\"browser.startup.homepage\", \"https://example.org\");\n" +
                "user_pref(\"network.proxy.type\", 1);\n" +
                "user_pref(\"network.proxy.socks\", \"10.0.0.2\");\n";
            File.WriteAllText(prefsPath, manualContent);

            Assert.False(FirefoxProfileManager.CleanupPrefsJsIfManaged(tempDir, 10801));
            Assert.Equal(manualContent, File.ReadAllText(prefsPath));

            // 2. prefs.js yang memuat splitconnect.pac hanya menghapus 6 pref terkelola
            string managedContent =
                "user_pref(\"browser.startup.homepage\", \"https://example.org\");\n" +
                "user_pref(\"network.proxy.type\", 2);\n" +
                "user_pref(\"network.proxy.autoconfig_url\", \"http://127.0.0.1:10801/splitconnect.pac\");\n" +
                "user_pref(\"network.proxy.socks_remote_dns\", true);\n" +
                "user_pref(\"network.trr.mode\", 5);\n" +
                "user_pref(\"media.peerconnection.ice.proxy_only_if_behind_proxy\", true);\n" +
                "user_pref(\"network.http.http3.enabled\", false);\n" +
                "user_pref(\"privacy.donottrackheader.enabled\", true);\n";
            File.WriteAllText(prefsPath, managedContent);

            Assert.True(FirefoxProfileManager.CleanupPrefsJsIfManaged(tempDir, 10801));
            string cleaned = File.ReadAllText(prefsPath);
            Assert.Contains("browser.startup.homepage", cleaned);
            Assert.Contains("privacy.donottrackheader.enabled", cleaned);
            Assert.DoesNotContain("network.proxy.type", cleaned);
            Assert.DoesNotContain("splitconnect.pac", cleaned);
            Assert.DoesNotContain("network.trr.mode", cleaned);
            Assert.DoesNotContain("media.peerconnection.ice.proxy_only_if_behind_proxy", cleaned);
            Assert.DoesNotContain("network.http.http3.enabled", cleaned);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void PrepareLaunchSpec_FirefoxMainProfile_WritesManagedPacUserJsWithoutNoRemote()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "SplitConnectTest_" + Guid.NewGuid().ToString("N"));
        string mainProfileDir = Path.Combine(tempDir, "fake-main-profile");
        try
        {
            Directory.CreateDirectory(mainProfileDir);
            var paths = new PortablePaths(tempDir);
            var launcher = new AppLauncherService(paths);
            var rule = new AppRouteRule
            {
                Id = "r-ff-main",
                Name = "Firefox Main",
                LaunchMode = AppLaunchMode.FirefoxBrowser,
                ExecutablePath = @"C:\Program Files\Mozilla Firefox\firefox.exe",
                LocalPort = 10801,
                UseIsolatedProfile = false,
                ProfileFolderName = mainProfileDir,
                UseBoundDns = true
            };

            AppLaunchSpec spec = launcher.PrepareLaunchSpec(rule, writeProfileFiles: true);

            Assert.DoesNotContain("-no-remote", spec.Arguments);
            Assert.Null(spec.IsolatedProfileDirectory);
            Assert.Equal(Path.GetFullPath(mainProfileDir), spec.MainProfileDirectory);

            string userJsPath = Path.Combine(mainProfileDir, "user.js");
            Assert.True(File.Exists(userJsPath));

            string content = File.ReadAllText(userJsPath);
            Assert.Contains("user_pref(\"network.proxy.type\", 2);", content);
            Assert.Contains("user_pref(\"network.proxy.autoconfig_url\", \"http://127.0.0.1:10801/splitconnect.pac\");", content);
            Assert.Contains("user_pref(\"network.proxy.socks_remote_dns\", true);", content);
            Assert.Contains("user_pref(\"media.peerconnection.ice.proxy_only_if_behind_proxy\", true);", content);
            Assert.Contains("user_pref(\"network.http.http3.enabled\", false);", content);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void NetworkAdapterInfo_IncludesWifiSsidInDisplayAndQuickLabels()
    {
        var secondary = new NetworkAdapterInfo
        {
            Name = "Wi-Fi 2",
            IPv4Address = "192.168.18.122",
            WifiSsid = "Suci",
            WifiSignalPercent = 84,
            IsDefault = false
        };

        Assert.True(secondary.HasWifiSsid);
        Assert.Equal("Wi-Fi 2 · Suci (192.168.18.122)", secondary.DisplayLabel);
        Assert.Equal("Wi-Fi 2 (Suci)", secondary.QuickLabel);

        var primary = new NetworkAdapterInfo
        {
            Name = "Wi-Fi",
            IPv4Address = "172.20.10.2",
            WifiSsid = "Aozora’s iPhone",
            WifiSignalPercent = 93,
            IsDefault = true
        };

        Assert.Equal("Wi-Fi · Aozora’s iPhone (172.20.10.2)", primary.DisplayLabel);
        Assert.Equal("Wi-Fi (Aozora’s iPhone) (Default)", primary.QuickLabel);
        Assert.EndsWith("(Default)", primary.QuickLabel, StringComparison.Ordinal);
    }

    [Fact]
    public void NetworkAdapterService_BuildsValidMetricCommands()
    {
        string setDefaultCmd = NetworkAdapterService.BuildSetDefaultMetricCommand(2, [16, 2, 0, 16]);
        Assert.Equal(
            "netsh interface ipv4 set interface 2 metric=5 && netsh interface ipv4 set interface 16 metric=50",
            setDefaultCmd);

        string resetCmd = NetworkAdapterService.BuildResetAutoMetricCommand([2, 16, 2, -1]);
        Assert.Equal(
            "netsh interface ipv4 set interface 2 metric=automatic && netsh interface ipv4 set interface 16 metric=automatic",
            resetCmd);
    }

    [Fact]
    public void NetworkAdapterService_ReadsConnectedWifiSsidsWithoutThrowingOnWindows()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        IReadOnlyDictionary<Guid, (string Ssid, int SignalPercent)> ssids = NetworkAdapterService.GetConnectedWifiSsids();
        foreach (var kv in ssids)
        {
            Assert.False(string.IsNullOrWhiteSpace(kv.Value.Ssid));
            Assert.InRange(kv.Value.SignalPercent, 0, 100);
        }

        var service = new NetworkAdapterService();
        IReadOnlyList<NetworkAdapterInfo> adapters = service.GetAdapters();
        Assert.NotNull(adapters);
    }

    [Fact]
    public void AppLauncherService_MainFirefoxProcessFilter_IgnoresOtherProfileFlags()
    {
        const string isolatedRoot = @"D:\SplitConnect\data\profiles";
        const string mainProfile = @"C:\Users\Test\AppData\Roaming\Mozilla\Firefox\Profiles\abc.default-release";

        Assert.True(AppLauncherService.IsMainFirefoxProcessCommandLine(
            "\"C:\\Program Files\\Mozilla Firefox\\firefox.exe\"", isolatedRoot, mainProfile));
        Assert.True(AppLauncherService.IsMainFirefoxProcessCommandLine(
            $"\"C:\\Program Files\\Mozilla Firefox\\firefox.exe\" -profile \"{mainProfile}\"", isolatedRoot, mainProfile));
        Assert.True(AppLauncherService.IsMainFirefoxProcessCommandLine(
            "\"C:\\Program Files\\Mozilla Firefox\\firefox.exe\" -P default-release", isolatedRoot, mainProfile));

        Assert.False(AppLauncherService.IsMainFirefoxProcessCommandLine(
            "\"C:\\Program Files\\Mozilla Firefox\\firefox.exe\" -contentproc -parentPid 1234", isolatedRoot, mainProfile));
        Assert.False(AppLauncherService.IsMainFirefoxProcessCommandLine(
            $"\"C:\\Program Files\\Mozilla Firefox\\firefox.exe\" -no-remote -profile \"{isolatedRoot}\\ff\"", isolatedRoot, mainProfile));
        Assert.False(AppLauncherService.IsMainFirefoxProcessCommandLine(
            "\"C:\\Program Files\\Mozilla Firefox\\firefox.exe\" -profile \"C:\\OtherProfile\"", isolatedRoot, mainProfile));
        Assert.False(AppLauncherService.IsMainFirefoxProcessCommandLine(
            "\"C:\\Program Files\\Mozilla Firefox\\firefox.exe\" --profile \"C:\\OtherProfile\"", isolatedRoot, mainProfile));
        Assert.False(AppLauncherService.IsMainFirefoxProcessCommandLine(
            "\"C:\\Program Files\\Mozilla Firefox\\firefox.exe\" -P Work", isolatedRoot, mainProfile));
        Assert.False(AppLauncherService.IsMainFirefoxProcessCommandLine(
            "\"C:\\Program Files\\Mozilla Firefox\\firefox.exe\" -ProfileManager", isolatedRoot, mainProfile));
    }

    [Fact]
    public void JsonStorageService_CorruptJson_CreatesBackupAndRaisesWarning()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "SplitConnectCorrupt_" + Guid.NewGuid().ToString("N"));
        try
        {
            var paths = new PortablePaths(tempDir);
            paths.EnsureDirectoriesExist();
            File.WriteAllText(paths.RulesFilePath, "{ broken-json !!!");

            string? capturedWarning = null;
            var storage = new JsonStorageService(paths);
            storage.StorageWarning += msg => capturedWarning = msg;

            List<AppRouteRule> rules = storage.LoadRules();

            Assert.Empty(rules);
            Assert.NotNull(capturedWarning);
            Assert.Contains("rules.json", capturedWarning);
            Assert.Single(Directory.GetFiles(paths.DataDirectory, "rules.json.corrupt-*.bak"));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void JsonStorageService_PersistsForceSmoothAnimationsDefaultTrue()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "SplitConnectAnim_" + Guid.NewGuid().ToString("N"));
        try
        {
            var storage = new JsonStorageService(new PortablePaths(tempDir));
            AppSettings defaults = storage.LoadSettings();
            Assert.True(defaults.ForceSmoothAnimations);
            Assert.False(defaults.VpnPanelExpanded);

            defaults.ForceSmoothAnimations = false;
            storage.SaveSettings(defaults);

            AppSettings reloaded = storage.LoadSettings();
            Assert.False(reloaded.ForceSmoothAnimations);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void ProxyManagerService_ParsesDetailedIpApiJsonResponse()
    {
        const string validJson = """
            {"status":"success","country":"Indonesia","countryCode":"ID","city":"Makassar","isp":"PT. Wireless Indonesia","as":"AS18004 PT WIRELESS INDONESIA","proxy":false,"hosting":false,"query":"114.79.38.38"}
            """;

        bool ok = ProxyManagerService.TryParseIpApiJson(
            validJson,
            out string ip,
            out string country,
            out string countryCode,
            out string city,
            out string isp,
            out string asn,
            out bool? isProxyOrHosting);

        Assert.True(ok);
        Assert.Equal("114.79.38.38", ip);
        Assert.Equal("Indonesia", country);
        Assert.Equal("ID", countryCode);
        Assert.Equal("Makassar", city);
        Assert.Equal("PT. Wireless Indonesia", isp);
        Assert.Contains("AS18004", asn);
        Assert.False(isProxyOrHosting);

        Assert.False(ProxyManagerService.TryParseIpApiJson("{\"status\":\"fail\"}", out _, out _, out _, out _, out _, out _, out _));
        Assert.False(ProxyManagerService.TryParseIpApiJson("not-json", out _, out _, out _, out _, out _, out _, out _));
    }

    [Fact]
    public void AppRouteRule_EvaluateEditImpact_DetectsAppAndProxyRestartTriggers()
    {
        var baseRule = new AppRouteRule
        {
            Id = "rule-1",
            Name = "Firefox Main",
            LaunchMode = AppLaunchMode.FirefoxBrowser,
            ExecutablePath = @"C:\Program Files\Mozilla Firefox\firefox.exe",
            ExtraArguments = "--new-window",
            AdapterId = "adapter-1",
            AdapterName = "Wi-Fi 2",
            LocalPort = 10801,
            UseIsolatedProfile = false,
            ProfileFolderName = @"C:\Profiles\main",
            UseBoundDns = true,
            CustomDnsServer = "1.1.1.1",
            Notes = "Initial"
        };

        // Hanya edit Notes -> tidak perlu restart apapun
        AppRouteRule notesOnly = baseRule.Clone();
        notesOnly.Notes = "Updated note";
        RuleEditImpact notesImpact = AppRouteRule.EvaluateEditImpact(baseRule, notesOnly);
        Assert.False(notesImpact.ProxyRestartRequired);
        Assert.False(notesImpact.AppRestartRequired);
        Assert.False(notesImpact.AnyRuntimeChange);
        Assert.False(notesImpact.CleanupPreviousMainFirefoxRequired);

        // Edit ExtraArguments -> perlu restart app
        AppRouteRule extraArgsChanged = baseRule.Clone();
        extraArgsChanged.ExtraArguments = "--private-window";
        RuleEditImpact extraArgsImpact = AppRouteRule.EvaluateEditImpact(baseRule, extraArgsChanged);
        Assert.False(extraArgsImpact.ProxyRestartRequired);
        Assert.True(extraArgsImpact.AppRestartRequired);
        Assert.True(extraArgsImpact.AnyRuntimeChange);

        // Edit ExecutablePath -> perlu restart app + cleanup main Firefox lama
        AppRouteRule exeChanged = baseRule.Clone();
        exeChanged.ExecutablePath = @"C:\Program Files\LibreWolf\librewolf.exe";
        RuleEditImpact exeImpact = AppRouteRule.EvaluateEditImpact(baseRule, exeChanged);
        Assert.False(exeImpact.ProxyRestartRequired);
        Assert.True(exeImpact.AppRestartRequired);
        Assert.True(exeImpact.CleanupPreviousMainFirefoxRequired);

        // Edit ProfileFolderName -> perlu restart app + cleanup main Firefox lama
        AppRouteRule profileChanged = baseRule.Clone();
        profileChanged.ProfileFolderName = @"C:\Profiles\alt";
        RuleEditImpact profileImpact = AppRouteRule.EvaluateEditImpact(baseRule, profileChanged);
        Assert.False(profileImpact.ProxyRestartRequired);
        Assert.True(profileImpact.AppRestartRequired);
        Assert.True(profileImpact.CleanupPreviousMainFirefoxRequired);

        // Edit LocalPort -> perlu restart proxy dan app
        AppRouteRule portChanged = baseRule.Clone();
        portChanged.LocalPort = 10809;
        RuleEditImpact portImpact = AppRouteRule.EvaluateEditImpact(baseRule, portChanged);
        Assert.True(portImpact.ProxyRestartRequired);
        Assert.True(portImpact.AppRestartRequired);

        // Edit Adapter saja -> cukup restart proxy
        AppRouteRule adapterChanged = baseRule.Clone();
        adapterChanged.AdapterId = "adapter-2";
        adapterChanged.AdapterName = "Ethernet";
        RuleEditImpact adapterImpact = AppRouteRule.EvaluateEditImpact(baseRule, adapterChanged);
        Assert.True(adapterImpact.ProxyRestartRequired);
        Assert.False(adapterImpact.AppRestartRequired);

        // Edit UseBoundDns pada CLI -> cukup restart proxy, pada browser -> restart proxy & app
        AppRouteRule browserDnsChanged = baseRule.Clone();
        browserDnsChanged.UseBoundDns = false;
        RuleEditImpact browserDnsImpact = AppRouteRule.EvaluateEditImpact(baseRule, browserDnsChanged);
        Assert.True(browserDnsImpact.ProxyRestartRequired);
        Assert.True(browserDnsImpact.AppRestartRequired);

        AppRouteRule cliBase = baseRule.Clone();
        cliBase.LaunchMode = AppLaunchMode.CliEnvironment;
        AppRouteRule cliDnsChanged = cliBase.Clone();
        cliDnsChanged.UseBoundDns = false;
        RuleEditImpact cliDnsImpact = AppRouteRule.EvaluateEditImpact(cliBase, cliDnsChanged);
        Assert.True(cliDnsImpact.ProxyRestartRequired);
        Assert.False(cliDnsImpact.AppRestartRequired);
    }
}
