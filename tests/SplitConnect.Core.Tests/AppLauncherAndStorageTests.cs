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
}
