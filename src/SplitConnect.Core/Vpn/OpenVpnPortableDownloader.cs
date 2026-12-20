using System.ComponentModel;
using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using SplitConnect.Core.Storage;

namespace SplitConnect.Core.Vpn;

/// <summary>
/// Progres unduhan dan ekstraksi binary portable OpenVPN + Wintun.
/// </summary>
public sealed record OpenVpnDownloadProgress(double Percent, string StageMessage);

/// <summary>
/// Mengunduh dan mengekstrak OpenVPN Community (2.6.22-I001) + Wintun (0.14.1) secara 100% portable
/// ke dalam folder data/tools/openvpn/ menggunakan verifikasi SHA-256 dan ekstraksi msiexec /a tanpa UAC/Registry.
/// </summary>
public sealed class OpenVpnPortableDownloader
{
    public const string OpenVpnVersion = "2.6.22-I001";
    public const string OpenVpnMsiUrl = "https://swupdate.openvpn.org/community/releases/OpenVPN-2.6.22-I001-amd64.msi";
    public const string OpenVpnMsiExpectedSha256 = "1e1bb9a712990d1b2b961de7e8df3384964e4fb6f6776a100840f0d9a82ed507";

    public const string WintunVersion = "0.14.1";
    public const string WintunZipUrl = "https://www.wintun.net/builds/wintun-0.14.1.zip";
    public const string WintunZipExpectedSha256 = "07c256185d6ee3652e09fa55c0b673e2624b565e02c4b9091c79ca7d2f24ef51";

    private static readonly string[] RuntimeDllPrefixes =
    [
        "libcrypto",
        "libssl",
        "libpkcs11",
        "vcruntime",
        "msvcp",
        "liblzo"
    ];

    private static readonly HttpClient SharedHttpClient = CreateHttpClient();

    private readonly PortablePaths _paths;

    public OpenVpnPortableDownloader(PortablePaths paths)
    {
        _paths = paths;
    }

    public Task<(bool Success, string Message)> DownloadAndInstallPortableAsync(
        IProgress<OpenVpnDownloadProgress>? progress = null,
        CancellationToken ct = default) =>
        DownloadAndSetupFullPortableAsync(installDriverIfMissing: true, progress, ct);

    public async Task<(bool Success, string Message)> DownloadAndSetupFullPortableAsync(
        bool installDriverIfMissing = true,
        IProgress<OpenVpnDownloadProgress>? progress = null,
        CancellationToken ct = default)
    {
        if (!OperatingSystem.IsWindows())
        {
            return (false, "Portable OpenVPN download is only supported on Windows.");
        }

        _paths.EnsureDirectoriesExist();
        string tempRoot = Path.Combine(_paths.UpdatesDirectory, $"ovpn-dl-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            string msiPath = Path.Combine(tempRoot, "openvpn.msi");
            string extractDir = Path.Combine(tempRoot, "extract");
            string wintunZipPath = Path.Combine(tempRoot, "wintun.zip");

            // 1. Unduh OpenVPN 2.6.22 MSI resmi (dipakai untuk extract portable & driver-only install)
            await DownloadFileWithProgressAsync(
                OpenVpnMsiUrl,
                msiPath,
                startPercent: 0,
                endPercent: 45,
                $"Downloading OpenVPN {OpenVpnVersion}...",
                progress,
                ct).ConfigureAwait(false);

            // 2. Verifikasi SHA-256 OpenVPN MSI
            progress?.Report(new OpenVpnDownloadProgress(48, "Verifying OpenVPN SHA-256 checksum..."));
            if (!VerifyFileSha256(msiPath, OpenVpnMsiExpectedSha256))
            {
                return (false, "OpenVPN MSI SHA-256 verification failed. Installation aborted.");
            }

            // 3. Ekstrak tanpa install & tanpa UAC menggunakan msiexec /a
            progress?.Report(new OpenVpnDownloadProgress(52, "Extracting OpenVPN portable binaries (no GUI bloat)..."));
            Directory.CreateDirectory(extractDir);
            int msiExit = await RunMsiExtractAsync(msiPath, extractDir, ct).ConfigureAwait(false);
            if (msiExit != 0)
            {
                return (false, $"msiexec administrative extract failed (exit code {msiExit}).");
            }

            // 4. Salin openvpn.exe + tapctl.exe + DLL runtime ke data/tools/openvpn/
            progress?.Report(new OpenVpnDownloadProgress(62, "Copying OpenVPN runtime files to data/tools/openvpn/..."));
            int copiedCount = CopyExtractedOpenVpnBinaries(extractDir, _paths.OpenVpnToolsDirectory);
            if (copiedCount == 0)
            {
                return (false, "Failed to locate OpenVPN runtime binaries inside extracted MSI.");
            }

            // 5. Unduh Wintun 0.14.1 resmi bila wintun.dll belum ada
            string targetWintunDll = Path.Combine(_paths.OpenVpnToolsDirectory, "wintun.dll");
            if (!File.Exists(targetWintunDll))
            {
                await DownloadFileWithProgressAsync(
                    WintunZipUrl,
                    wintunZipPath,
                    startPercent: 64,
                    endPercent: 74,
                    $"Downloading Wintun {WintunVersion}...",
                    progress,
                    ct).ConfigureAwait(false);

                progress?.Report(new OpenVpnDownloadProgress(76, "Verifying Wintun SHA-256 checksum..."));
                if (!VerifyFileSha256(wintunZipPath, WintunZipExpectedSha256))
                {
                    return (false, "Wintun ZIP SHA-256 verification failed. Installation aborted.");
                }

                progress?.Report(new OpenVpnDownloadProgress(79, "Extracting wintun.dll (amd64)..."));
                if (!ExtractWintunDllFromZip(wintunZipPath, targetWintunDll))
                {
                    return (false, "Could not find bin/amd64/wintun.dll inside the downloaded Wintun archive.");
                }
            }

            // 6. Instal driver virtual adapter saja (TAP-Windows6 + Wintun, tanpa GUI/service) bila belum terdaftar
            var (hasTap, hasWintunDrv, hasDco) = OpenVpnService.DetectVirtualDrivers();
            if (installDriverIfMissing && !(hasTap || hasWintunDrv || hasDco))
            {
                progress?.Report(new OpenVpnDownloadProgress(83, "Installing TAP-Windows6 + Wintun virtual drivers (approve UAC prompt)..."));
                var (drvOk, drvExit, drvErr) = await RunElevatedDriverInstallAsync(msiPath, ct).ConfigureAwait(false);
                if (!drvOk)
                {
                    return (false, $"Portable binaries ready, but driver install was not completed: {drvErr}");
                }
                if (drvExit is not 0 and not 3010)
                {
                    return (false, $"Virtual driver installer failed (exit code {drvExit}).");
                }

                await Task.Delay(500, ct).ConfigureAwait(false);
                var after = OpenVpnService.DetectVirtualDrivers();
                if (!(after.HasTap || after.HasWintun || after.HasDco))
                {
                    return (false, "Driver installer completed, but no TAP/Wintun adapter driver was detected yet. Try reconnecting or rebooting.");
                }
            }

            progress?.Report(new OpenVpnDownloadProgress(100, $"Portable OpenVPN {OpenVpnVersion} & virtual drivers ready."));
            return (true, $"Portable OpenVPN {OpenVpnVersion} + virtual drivers (TAP-Windows6 / Wintun) are ready.");
        }
        catch (OperationCanceledException)
        {
            return (false, "Download was cancelled.");
        }
        catch (Exception ex)
        {
            return (false, $"Download failed: {ex.Message}");
        }
        finally
        {
            try
            {
                if (Directory.Exists(tempRoot))
                {
                    Directory.Delete(tempRoot, recursive: true);
                }
            }
            catch
            {
                // Abaikan jika file sementara masih dilepas OS
            }
        }
    }

    /// <summary>
    /// Mengunduh MSI resmi OpenVPN 2.6.22 (verifikasi SHA-256) lalu memasang HANYA driver virtual
    /// (TAP-Windows6 + Wintun) tanpa GUI/service/startup bloat.
    /// </summary>
    public async Task<(bool Success, string Message)> InstallVirtualDriversAsync(
        IProgress<OpenVpnDownloadProgress>? progress = null,
        CancellationToken ct = default)
    {
        if (!OperatingSystem.IsWindows())
        {
            return (false, "Virtual driver installation is only supported on Windows.");
        }

        _paths.EnsureDirectoriesExist();
        string tempRoot = Path.Combine(_paths.UpdatesDirectory, $"ovpn-drv-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            string msiPath = Path.Combine(tempRoot, "openvpn.msi");

            await DownloadFileWithProgressAsync(
                OpenVpnMsiUrl,
                msiPath,
                startPercent: 0,
                endPercent: 60,
                $"Downloading OpenVPN {OpenVpnVersion} driver package...",
                progress,
                ct).ConfigureAwait(false);

            progress?.Report(new OpenVpnDownloadProgress(65, "Verifying SHA-256 checksum..."));
            if (!VerifyFileSha256(msiPath, OpenVpnMsiExpectedSha256))
            {
                return (false, "OpenVPN MSI SHA-256 verification failed. Driver installation aborted.");
            }

            progress?.Report(new OpenVpnDownloadProgress(72, "Installing TAP-Windows6 + Wintun drivers (approve UAC prompt)..."));
            var (started, exitCode, errorMessage) = await RunElevatedDriverInstallAsync(msiPath, ct).ConfigureAwait(false);
            if (!started)
            {
                return (false, errorMessage);
            }

            if (exitCode is not 0 and not 3010)
            {
                return (false, $"Virtual driver installer failed (exit code {exitCode}).");
            }

            progress?.Report(new OpenVpnDownloadProgress(94, "Verifying installed virtual network drivers..."));
            await Task.Delay(500, ct).ConfigureAwait(false);

            var (hasTap, hasWintun, hasDco) = OpenVpnService.DetectVirtualDrivers();
            if (!(hasTap || hasWintun || hasDco))
            {
                return (false, "Driver installer finished, but Windows has not registered the virtual adapter driver yet.");
            }

            progress?.Report(new OpenVpnDownloadProgress(100, "Virtual VPN drivers (TAP-Windows6 + Wintun) installed."));
            return (true, "Installed Windows virtual VPN drivers (TAP-Windows6 + Wintun). Ready to connect!");
        }
        catch (OperationCanceledException)
        {
            return (false, "Driver installation was cancelled.");
        }
        catch (Exception ex)
        {
            return (false, $"Driver installation failed: {ex.Message}");
        }
        finally
        {
            try
            {
                if (Directory.Exists(tempRoot))
                {
                    Directory.Delete(tempRoot, recursive: true);
                }
            }
            catch
            {
                // Abaikan jika file sementara masih dilepas OS
            }
        }
    }

    public static string BuildDriverInstallMsiArguments(string msiPath) =>
        $"/i \"{msiPath}\" ADDLOCAL=Drivers,Drivers.TAPWindows6,Drivers.Wintun /qn /norestart";

    public static string ComputeFileSha256(string filePath)
    {
        using FileStream stream = File.OpenRead(filePath);
        byte[] hash = SHA256.HashData(stream);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public static bool VerifyFileSha256(string filePath, string expectedSha256)
    {
        if (string.IsNullOrWhiteSpace(expectedSha256) || !File.Exists(filePath))
        {
            return false;
        }

        string actual = ComputeFileSha256(filePath);
        return string.Equals(actual, expectedSha256.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    public static bool ExtractWintunDllFromZip(string zipPath, string destinationDllPath)
    {
        using ZipArchive archive = ZipFile.OpenRead(zipPath);
        ZipArchiveEntry? amd64Entry = archive.Entries.FirstOrDefault(e =>
            e.FullName.Replace('\\', '/').EndsWith("bin/amd64/wintun.dll", StringComparison.OrdinalIgnoreCase));

        if (amd64Entry is null)
        {
            return false;
        }

        string? destDir = Path.GetDirectoryName(destinationDllPath);
        if (!string.IsNullOrWhiteSpace(destDir))
        {
            Directory.CreateDirectory(destDir);
        }

        string tempPath = destinationDllPath + ".tmp";
        amd64Entry.ExtractToFile(tempPath, overwrite: true);
        File.Move(tempPath, destinationDllPath, overwrite: true);
        return true;
    }

    public static int CopyExtractedOpenVpnBinaries(string extractedRootDir, string targetToolsDir)
    {
        string? openVpnExe = Directory.EnumerateFiles(extractedRootDir, "openvpn.exe", SearchOption.AllDirectories)
            .FirstOrDefault();

        if (string.IsNullOrWhiteSpace(openVpnExe))
        {
            throw new FileNotFoundException("openvpn.exe was not found inside the extracted MSI directory.");
        }

        string binDir = Path.GetDirectoryName(openVpnExe)!;
        string? ovpnRootDir = Directory.GetParent(binDir)?.FullName;
        Directory.CreateDirectory(targetToolsDir);

        int copied = 0;

        // Salin openvpn.exe
        CopyFileAtomic(openVpnExe, Path.Combine(targetToolsDir, "openvpn.exe"));
        copied++;

        // Salin tapctl.exe jika tersedia
        string tapCtlPath = Path.Combine(binDir, "tapctl.exe");
        if (File.Exists(tapCtlPath))
        {
            CopyFileAtomic(tapCtlPath, Path.Combine(targetToolsDir, "tapctl.exe"));
            copied++;
        }

        // Salin hanya DLL runtime yang dibutuhkan CLI openvpn.exe
        foreach (string dllPath in Directory.EnumerateFiles(binDir, "*.dll", SearchOption.TopDirectoryOnly))
        {
            string fileName = Path.GetFileName(dllPath);
            if (!IsRequiredRuntimeDll(fileName))
            {
                continue;
            }

            CopyFileAtomic(dllPath, Path.Combine(targetToolsDir, fileName));
            copied++;
        }

        // Salin license.txt dan ssl/modules/legacy.dll jika tersedia
        if (!string.IsNullOrWhiteSpace(ovpnRootDir))
        {
            string licensePath = Path.Combine(ovpnRootDir, "license.txt");
            if (File.Exists(licensePath))
            {
                CopyFileAtomic(licensePath, Path.Combine(targetToolsDir, "license.txt"));
                copied++;
            }

            string legacyDllPath = Path.Combine(ovpnRootDir, "ssl", "modules", "legacy.dll");
            if (File.Exists(legacyDllPath))
            {
                string destLegacyDir = Path.Combine(targetToolsDir, "ssl", "modules");
                Directory.CreateDirectory(destLegacyDir);
                CopyFileAtomic(legacyDllPath, Path.Combine(destLegacyDir, "legacy.dll"));
                copied++;
            }
        }

        return copied;
    }

    private static bool IsRequiredRuntimeDll(string fileName)
    {
        foreach (string prefix in RuntimeDllPrefixes)
        {
            if (fileName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    private static void CopyFileAtomic(string sourcePath, string targetPath)
    {
        string tempPath = targetPath + ".tmp";
        File.Copy(sourcePath, tempPath, overwrite: true);
        File.Move(tempPath, targetPath, overwrite: true);
    }

    private static async Task DownloadFileWithProgressAsync(
        string url,
        string destinationPath,
        double startPercent,
        double endPercent,
        string label,
        IProgress<OpenVpnDownloadProgress>? progress,
        CancellationToken ct)
    {
        progress?.Report(new OpenVpnDownloadProgress(startPercent, label));

        using HttpResponseMessage response = await SharedHttpClient
            .GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        long? totalBytes = response.Content.Headers.ContentLength;
        await using Stream contentStream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using FileStream fileStream = new(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);

        byte[] buffer = new byte[81920];
        long downloaded = 0;
        int read;
        int lastReportedPct = -1;

        while ((read = await contentStream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            await fileStream.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            downloaded += read;

            if (totalBytes.HasValue && totalBytes.Value > 0)
            {
                double ratio = Math.Clamp((double)downloaded / totalBytes.Value, 0, 1);
                double pct = startPercent + ((endPercent - startPercent) * ratio);
                int rounded = (int)Math.Round(pct);
                if (rounded != lastReportedPct)
                {
                    lastReportedPct = rounded;
                    double mbDone = downloaded / (1024.0 * 1024.0);
                    double mbTotal = totalBytes.Value / (1024.0 * 1024.0);
                    progress?.Report(new OpenVpnDownloadProgress(pct, $"{label} ({mbDone:F1} / {mbTotal:F1} MB)"));
                }
            }
        }
    }

    private static async Task<int> RunMsiExtractAsync(string msiPath, string extractDir, CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "msiexec.exe",
            Arguments = $"/a \"{msiPath}\" /qn TARGETDIR=\"{extractDir}\"",
            UseShellExecute = false,
            CreateNoWindow = true
        };

        using Process? proc = Process.Start(psi);
        if (proc is null)
        {
            return -1;
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(90));
        await proc.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
        return proc.ExitCode;
    }

    private static async Task<(bool Started, int ExitCode, string ErrorMessage)> RunElevatedDriverInstallAsync(
        string msiPath,
        CancellationToken ct)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "msiexec.exe",
                Arguments = BuildDriverInstallMsiArguments(msiPath),
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden
            };

            using Process? proc = Process.Start(psi);
            if (proc is null)
            {
                return (false, -1, "Failed to launch elevated driver installer.");
            }

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromMinutes(3));
            await proc.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            return (true, proc.ExitCode, string.Empty);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return (false, 1223, "Administrator permission (UAC) was cancelled.");
        }
        catch (Exception ex)
        {
            return (false, -1, $"Driver installer error: {ex.Message}");
        }
    }

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient
        {
            Timeout = TimeSpan.FromMinutes(3)
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("SplitConnect/1.1");
        return client;
    }
}
