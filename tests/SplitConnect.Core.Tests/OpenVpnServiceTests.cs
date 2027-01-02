using System.IO.Compression;
using SplitConnect.Core.Models;
using SplitConnect.Core.Security;
using SplitConnect.Core.Storage;
using SplitConnect.Core.Vpn;
using Xunit;

namespace SplitConnect.Core.Tests;

public sealed class OpenVpnServiceTests
{
    [Fact]
    public void DpapiSecretProtector_RoundTripsSecretAndRedactsInLogs()
    {
        if (OperatingSystem.IsWindows())
        {
            const string secret = "S3cr3t!P@ssword-123";
            string encrypted = DpapiSecretProtector.ProtectToBase64(secret);
            Assert.StartsWith("dpapi:", encrypted);
            Assert.DoesNotContain(secret, encrypted);

            string decrypted = DpapiSecretProtector.UnprotectFromBase64(encrypted);
            Assert.Equal(secret, decrypted);
        }

        string redacted = DpapiSecretProtector.RedactSecrets(
            "AUTH failed for user=alice pass=MySecretPass!",
            ["MySecretPass!"]);
        Assert.DoesNotContain("MySecretPass!", redacted);
        Assert.Contains("[REDACTED]", redacted);
    }

    [Fact]
    public void OpenVpnService_ParsesOvpnMetadataCorrectly()
    {
        const string sampleOvpn = """
            # Sample OpenVPN config
            client
            dev tun
            proto tcp-client
            remote sg1.example-vpn.net 443 tcp
            auth-user-pass
            <ca>
            remote ignored.example.com 9999
            </ca>
            """;

        OvpnMetadata meta = OpenVpnService.ParseOvpnMetadata(sampleOvpn);
        Assert.Equal("sg1.example-vpn.net", meta.RemoteHost);
        Assert.Equal(443, meta.RemotePort);
        Assert.Equal("tcp", meta.Protocol);
        Assert.True(meta.RequiresAuthUserPass);
        Assert.Equal("tun", meta.DeviceType);
    }

    [Fact]
    public void OpenVpnService_BuildRuntimeOvpn_SplitOnlyMode_StripsRedirectAndBlockDnsAndAddsMetric500()
    {
        const string original = """
            client
            dev tun
            remote sg.example.net 1194 udp
            redirect-gateway def1
            block-outside-dns
            auth-user-pass
            log old.log
            <ca>
            -----BEGIN CERTIFICATE-----
            redirect-gateway inside-cert-should-stay
            -----END CERTIFICATE-----
            </ca>
            """;

        var profile = new OpenVpnProfile
        {
            Id = "vpn-sg",
            Name = "SG VPN",
            SplitOnlyMode = true,
            SplitRouteMetric = 500,
            UseWintun = true
        };

        string runtime = OpenVpnService.BuildRuntimeOvpnContent(
            original,
            profile,
            @"C:\Temp\data\vpn\.auth-vpn-sg.tmp",
            51234,
            @"C:\Temp\data\vpn\.log-vpn-sg.log",
            useWintun: true);

        Assert.Contains("# [SplitConnect] redirect-gateway def1", runtime);
        Assert.Contains("# [SplitConnect] block-outside-dns", runtime);
        Assert.Contains("# [SplitConnect] auth-user-pass", runtime);
        Assert.Contains("redirect-gateway inside-cert-should-stay", runtime);
        Assert.Contains("management 127.0.0.1 51234", runtime);
        Assert.Contains("windows-driver wintun", runtime);
        Assert.Contains("auth-user-pass \"C:/Temp/data/vpn/.auth-vpn-sg.tmp\"", runtime);
        Assert.Contains("route-metric 500", runtime);
        Assert.Contains("pull-filter ignore \"redirect-gateway\"", runtime);
        Assert.Contains("pull-filter ignore \"block-outside-dns\"", runtime);
        Assert.Contains("route 0.0.0.0 0.0.0.0 vpn_gateway 500", runtime);
    }

    [Fact]
    public void OpenVpnService_BuildRuntimeOvpn_FullTunnelMode_PreservesRedirectGateway()
    {
        const string original = """
            client
            dev tun
            remote us.example.net 1194 udp
            redirect-gateway def1
            """;

        var profile = new OpenVpnProfile
        {
            Id = "vpn-us",
            Name = "US Full",
            SplitOnlyMode = false,
            UseWintun = false
        };

        string runtime = OpenVpnService.BuildRuntimeOvpnContent(
            original,
            profile,
            authFilePath: null,
            managementPort: 51235,
            logFilePath: @"C:\Temp\vpn.log",
            useWintun: false);

        Assert.Contains("\nredirect-gateway def1", runtime.Replace("\r\n", "\n"));
        Assert.DoesNotContain("pull-filter ignore \"redirect-gateway\"", runtime);
        Assert.DoesNotContain("windows-driver wintun", runtime);
    }

    [Fact]
    public void OpenVpnService_DetectsCustomAndPortableOpenVpnBinary()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "SplitConnectVpn_" + Guid.NewGuid().ToString("N"));
        try
        {
            var paths = new PortablePaths(tempDir);
            paths.EnsureDirectoriesExist();
            var service = new OpenVpnService(paths);

            // Portable binary
            string portableExe = Path.Combine(paths.OpenVpnToolsDirectory, "openvpn.exe");
            string portableWintun = Path.Combine(paths.OpenVpnToolsDirectory, "wintun.dll");
            File.WriteAllText(portableExe, "stub");
            File.WriteAllText(portableWintun, "stub");

            OpenVpnBinaryInfo portableInfo = service.DetectOpenVpnBinary();
            Assert.True(portableInfo.IsAvailable);
            Assert.Equal(OpenVpnBinarySource.PortableTools, portableInfo.Source);
            Assert.True(portableInfo.HasWintunDll);

            // Custom path overrides portable
            string customExe = Path.Combine(tempDir, "custom-openvpn.exe");
            File.WriteAllText(customExe, "stub");
            OpenVpnBinaryInfo customInfo = service.DetectOpenVpnBinary(customExe);
            Assert.True(customInfo.IsAvailable);
            Assert.Equal(OpenVpnBinarySource.CustomPath, customInfo.Source);
            Assert.Equal(Path.GetFullPath(customExe), customInfo.ExecutablePath);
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
    public void JsonStorageService_SavesAndReloadsVpnProfilesAtomically()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "SplitConnectVpnStore_" + Guid.NewGuid().ToString("N"));
        try
        {
            var storage = new JsonStorageService(new PortablePaths(tempDir));
            var profiles = new List<OpenVpnProfile>
            {
                new()
                {
                    Id = "vpn-01",
                    Name = "Singapore",
                    OvpnFileName = "vpn-01.ovpn",
                    RemoteHost = "sg.example.net",
                    RemotePort = 443,
                    Protocol = "tcp",
                    RequiresAuthUserPass = true,
                    Username = "alice",
                    ProtectedPassword = "dpapi:dummyciphertext",
                    SplitOnlyMode = true,
                    SplitRouteMetric = 500
                }
            };

            storage.SaveVpnProfiles(profiles);
            List<OpenVpnProfile> reloaded = storage.LoadVpnProfiles();

            Assert.Single(reloaded);
            Assert.Equal("Singapore", reloaded[0].Name);
            Assert.Equal("sg.example.net", reloaded[0].RemoteHost);
            Assert.Equal(443, reloaded[0].RemotePort);
            Assert.True(reloaded[0].SplitOnlyMode);
            Assert.Equal("alice", reloaded[0].Username);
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
    public void OpenVpnPortableDownloader_VerifiesSha256AndExtractsWintunDllFromZip()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "SplitConnectWintunTest_" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(tempDir);
            string zipPath = Path.Combine(tempDir, "wintun.zip");
            byte[] expectedAmd64Bytes = [0x4D, 0x5A, 0x01, 0x02, 0x03, 0x04];
            byte[] x86Bytes = [0x00, 0x00];

            using (ZipArchive zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            {
                ZipArchiveEntry x86Entry = zip.CreateEntry("wintun/bin/x86/wintun.dll");
                using (Stream s = x86Entry.Open())
                {
                    s.Write(x86Bytes);
                }

                ZipArchiveEntry amd64Entry = zip.CreateEntry("wintun/bin/amd64/wintun.dll");
                using (Stream s = amd64Entry.Open())
                {
                    s.Write(expectedAmd64Bytes);
                }
            }

            string computedHash = OpenVpnPortableDownloader.ComputeFileSha256(zipPath);
            Assert.True(OpenVpnPortableDownloader.VerifyFileSha256(zipPath, computedHash.ToUpperInvariant()));
            Assert.False(OpenVpnPortableDownloader.VerifyFileSha256(zipPath, "deadbeef"));

            string destDll = Path.Combine(tempDir, "out", "wintun.dll");
            Assert.True(OpenVpnPortableDownloader.ExtractWintunDllFromZip(zipPath, destDll));
            Assert.True(File.Exists(destDll));
            Assert.Equal(expectedAmd64Bytes, File.ReadAllBytes(destDll));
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
    public void OpenVpnPortableDownloader_CopiesExtractedOpenVpnBinariesAndLicense()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "SplitConnectMsiCopy_" + Guid.NewGuid().ToString("N"));
        try
        {
            string extractDir = Path.Combine(tempDir, "extract", "OpenVPN");
            string binDir = Path.Combine(extractDir, "bin");
            string legacyDir = Path.Combine(extractDir, "ssl", "modules");
            Directory.CreateDirectory(binDir);
            Directory.CreateDirectory(legacyDir);

            File.WriteAllText(Path.Combine(binDir, "openvpn.exe"), "exe");
            File.WriteAllText(Path.Combine(binDir, "tapctl.exe"), "tapctl");
            File.WriteAllText(Path.Combine(binDir, "libcrypto-3-x64.dll"), "crypto");
            File.WriteAllText(Path.Combine(binDir, "libssl-3-x64.dll"), "ssl");
            File.WriteAllText(Path.Combine(binDir, "libpkcs11-helper-1.dll"), "pkcs11");
            File.WriteAllText(Path.Combine(binDir, "vcruntime140.dll"), "vcrt");
            File.WriteAllText(Path.Combine(binDir, "openvpn-gui.exe"), "gui-should-skip");
            File.WriteAllText(Path.Combine(extractDir, "license.txt"), "gpl");
            File.WriteAllText(Path.Combine(legacyDir, "legacy.dll"), "legacy");

            var paths = new PortablePaths(Path.Combine(tempDir, "app"));
            paths.EnsureDirectoriesExist();

            int copied = OpenVpnPortableDownloader.CopyExtractedOpenVpnBinaries(
                Path.Combine(tempDir, "extract"),
                paths.OpenVpnToolsDirectory);

            Assert.Equal(8, copied);
            Assert.True(File.Exists(Path.Combine(paths.OpenVpnToolsDirectory, "openvpn.exe")));
            Assert.True(File.Exists(Path.Combine(paths.OpenVpnToolsDirectory, "tapctl.exe")));
            Assert.True(File.Exists(Path.Combine(paths.OpenVpnToolsDirectory, "libcrypto-3-x64.dll")));
            Assert.True(File.Exists(Path.Combine(paths.OpenVpnToolsDirectory, "libssl-3-x64.dll")));
            Assert.True(File.Exists(Path.Combine(paths.OpenVpnToolsDirectory, "libpkcs11-helper-1.dll")));
            Assert.True(File.Exists(Path.Combine(paths.OpenVpnToolsDirectory, "vcruntime140.dll")));
            Assert.True(File.Exists(Path.Combine(paths.OpenVpnToolsDirectory, "license.txt")));
            Assert.True(File.Exists(Path.Combine(paths.OpenVpnToolsDirectory, "ssl", "modules", "legacy.dll")));
            Assert.False(File.Exists(Path.Combine(paths.OpenVpnToolsDirectory, "openvpn-gui.exe")));

            var service = new OpenVpnService(paths);
            OpenVpnBinaryInfo info = service.DetectOpenVpnBinary();
            Assert.True(info.IsAvailable);
            Assert.Equal(OpenVpnBinarySource.PortableTools, info.Source);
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
    public void OpenVpnPortableDownloader_BuildsSilentDriverOnlyMsiArguments()
    {
        string args = OpenVpnPortableDownloader.BuildDriverInstallMsiArguments(@"C:\Temp\openvpn.msi");
        Assert.Equal(
            "/i \"C:\\Temp\\openvpn.msi\" ADDLOCAL=Drivers,Drivers.TAPWindows6,Drivers.Wintun /qn /norestart",
            args);
    }

    [Fact]
    public void OpenVpnService_ResolveEffectiveDriver_AlwaysPrefersTapWhenAvailable()
    {
        var bothDrivers = new OpenVpnBinaryInfo(
            @"C:\openvpn.exe",
            OpenVpnBinarySource.PortableTools,
            HasWintunDll: true,
            HasInteractiveService: false,
            HasTapWindowsDriver: true,
            HasWintunDriver: true);

        var wintunOnly = bothDrivers with { HasTapWindowsDriver = false };
        var preferWintun = new OpenVpnProfile { UseWintun = true };
        var disableWintun = new OpenVpnProfile { UseWintun = false };

        // TAP-Windows6 selalu dipilih saat tersedia agar kompatibel dengan UAC Admin & topology net30/subnet
        Assert.Equal("tap-windows6", OpenVpnService.ResolveEffectiveWindowsDriver(preferWintun, "client\ndev tun", bothDrivers));
        Assert.Equal("tap-windows6", OpenVpnService.ResolveEffectiveWindowsDriver(preferWintun, "client\ntopology net30", bothDrivers));
        Assert.Equal("tap-windows6", OpenVpnService.ResolveEffectiveWindowsDriver(preferWintun, "client\ndev tun", bothDrivers, forceTapFallback: true));

        // Jika hanya Wintun yang ada: dipakai hanya bila Prefer Wintun aktif & bukan topology net30
        Assert.Equal("wintun", OpenVpnService.ResolveEffectiveWindowsDriver(preferWintun, "client\ndev tun", wintunOnly));
        Assert.Null(OpenVpnService.ResolveEffectiveWindowsDriver(disableWintun, "client\ndev tun", wintunOnly));
        Assert.Null(OpenVpnService.ResolveEffectiveWindowsDriver(preferWintun, "client\ntopology net30", wintunOnly));
    }

    [Fact]
    public async Task OpenVpnService_ConnectAsync_EarlyFailure_SetsErrorStatusAndNotActive()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "SplitConnectVpnFail_" + Guid.NewGuid().ToString("N"));
        try
        {
            var paths = new PortablePaths(tempDir);
            paths.EnsureDirectoriesExist();

            // Sediakan binary stub agar masuk hingga validasi file .ovpn hilang (atau driver hilang)
            string stubExe = Path.Combine(tempDir, "stub-openvpn.exe");
            File.WriteAllText(stubExe, "stub");

            await using var service = new OpenVpnService(paths);
            OpenVpnRuntimeStatus? latestEmitted = null;
            service.StatusChanged += status => latestEmitted = status;

            var profile = new OpenVpnProfile
            {
                Id = "vpn-missing",
                Name = "Missing Config",
                OvpnFileName = "does-not-exist.ovpn"
            };
            var settings = new AppSettings { CustomOpenVpnExecutablePath = stubExe };

            var (success, message) = await service.ConnectAsync(profile, settings);

            Assert.False(success);
            Assert.False(string.IsNullOrWhiteSpace(message));
            Assert.False(service.IsConnectedOrConnecting(profile.Id));

            OpenVpnRuntimeStatus status = service.GetStatus(profile.Id);
            Assert.Equal(OpenVpnConnectionState.Error, status.State);
            Assert.Equal(message, status.LastError);
            Assert.NotNull(latestEmitted);
            Assert.Equal(OpenVpnConnectionState.Error, latestEmitted!.State);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }
}
