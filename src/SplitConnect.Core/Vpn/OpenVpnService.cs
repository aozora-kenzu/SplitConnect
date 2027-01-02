using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using SplitConnect.Core.Models;
using SplitConnect.Core.Security;
using SplitConnect.Core.Storage;

namespace SplitConnect.Core.Vpn;

/// <summary>
/// Orkestrator koneksi OpenVPN (.ovpn) dengan dukungan binary portable (data/tools/openvpn/)
/// maupun instalasi sistem, mode Split-Only (route-metric tinggi), enkripsi kredensial DPAPI,
/// dan pemantauan / disconnect bersih melalui socket management loopback.
/// </summary>
public sealed class OpenVpnService : IAsyncDisposable
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static readonly HashSet<string> InlineBlockTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "ca", "cert", "key", "tls-auth", "tls-crypt", "tls-crypt-v2", "extra-certs", "dh", "secret", "pkcs12"
    };

    private sealed class ActiveSession
    {
        public required OpenVpnProfile Profile { get; init; }
        public required AppSettings SettingsSnapshot { get; init; }
        public required Process Process { get; init; }
        public required int ManagementPort { get; init; }
        public required string RuntimeOvpnPath { get; init; }
        public required string LogFilePath { get; init; }
        public string? AuthFilePath { get; init; }
        public string? UsedDriver { get; init; }
        public bool AllowTapFallback { get; init; }
        public string[] Secrets { get; init; } = [];
        public CancellationTokenSource Cts { get; } = new();
        public StreamWriter? MgmtWriter { get; set; }
        public readonly object WriterLock = new();
        public volatile bool IntentionalDisconnect;
        public Task? MonitorTask { get; set; }
    }

    private readonly PortablePaths _paths;
    private readonly ConcurrentDictionary<string, ActiveSession> _sessions = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, OpenVpnRuntimeStatus> _statuses = new(StringComparer.OrdinalIgnoreCase);

    public event Action<TrafficLogEntry>? LogEmitted;
    public event Action<OpenVpnRuntimeStatus>? StatusChanged;

    public OpenVpnService(PortablePaths paths)
    {
        _paths = paths;
        _paths.EnsureDirectoriesExist();
        CleanupOrphanedRuntimeFiles();
    }

    public OpenVpnRuntimeStatus GetStatus(string profileId) =>
        _statuses.TryGetValue(profileId, out OpenVpnRuntimeStatus? status)
            ? status
            : new OpenVpnRuntimeStatus { ProfileId = profileId, State = OpenVpnConnectionState.Disconnected };

    public bool IsConnectedOrConnecting(string profileId)
    {
        OpenVpnConnectionState state = GetStatus(profileId).State;
        return state is OpenVpnConnectionState.Connected or OpenVpnConnectionState.Connecting or OpenVpnConnectionState.Disconnecting;
    }

    /// <summary>
    /// Mendeteksi binary openvpn.exe dengan prioritas: Custom Path -> Portable (data/tools/openvpn/) -> System Install.
    /// </summary>
    public OpenVpnBinaryInfo DetectOpenVpnBinary(string? customExecutablePath = null)
    {
        // 1. Custom path dari Settings
        if (!string.IsNullOrWhiteSpace(customExecutablePath))
        {
            string trimmed = customExecutablePath.Trim().Trim('"');
            if (File.Exists(trimmed))
            {
                return BuildBinaryInfo(Path.GetFullPath(trimmed), OpenVpnBinarySource.CustomPath);
            }
        }

        // 2. Binary portable di dalam data/tools/openvpn/
        string portableExe = Path.Combine(_paths.OpenVpnToolsDirectory, "openvpn.exe");
        if (File.Exists(portableExe))
        {
            return BuildBinaryInfo(Path.GetFullPath(portableExe), OpenVpnBinarySource.PortableTools);
        }

        // 3. Instalasi standar OpenVPN di Windows
        string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        string[] candidates =
        [
            Path.Combine(programFiles, "OpenVPN", "bin", "openvpn.exe"),
            Path.Combine(programFilesX86, "OpenVPN", "bin", "openvpn.exe"),
            Path.Combine(localAppData, "Programs", "OpenVPN", "bin", "openvpn.exe")
        ];

        foreach (string candidate in candidates)
        {
            if (!string.IsNullOrWhiteSpace(candidate) && File.Exists(candidate))
            {
                return BuildBinaryInfo(Path.GetFullPath(candidate), OpenVpnBinarySource.SystemInstalled);
            }
        }

        return new OpenVpnBinaryInfo(string.Empty, OpenVpnBinarySource.NotFound, false, false);
    }

    private static OpenVpnBinaryInfo BuildBinaryInfo(string exePath, OpenVpnBinarySource source)
    {
        string exeDir = Path.GetDirectoryName(exePath) ?? string.Empty;
        bool hasWintunDll = File.Exists(Path.Combine(exeDir, "wintun.dll")) ||
                            File.Exists(Path.Combine(Environment.SystemDirectory, "wintun.dll"));
        bool hasService = File.Exists(Path.Combine(exeDir, "openvpnserv.exe"));
        var (hasTap, hasWintunDriver, hasDco) = DetectVirtualDrivers();
        return new OpenVpnBinaryInfo(
            exePath,
            source,
            hasWintunDll,
            hasService,
            HasTapWindowsDriver: hasTap,
            HasWintunDriver: hasWintunDriver,
            HasDcoDriver: hasDco);
    }

    /// <summary>
    /// Mendeteksi driver virtual adapter VPN yang terdaftar di Windows (TAP-Windows6, Wintun, ovpn-dco).
    /// </summary>
    public static (bool HasTap, bool HasWintun, bool HasDco) DetectVirtualDrivers()
    {
        if (!OperatingSystem.IsWindows())
        {
            return (false, false, false);
        }

        bool hasTap = false;
        bool hasWintun = false;
        bool hasDco = false;

        try
        {
            foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                string desc = nic.Description ?? string.Empty;
                if (desc.Contains("tap-windows", StringComparison.OrdinalIgnoreCase) ||
                    desc.Contains("tap0901", StringComparison.OrdinalIgnoreCase))
                {
                    hasTap = true;
                }
                else if (desc.Contains("wintun", StringComparison.OrdinalIgnoreCase))
                {
                    hasWintun = true;
                }
                else if (desc.Contains("openvpn data channel offload", StringComparison.OrdinalIgnoreCase) ||
                         desc.Contains("ovpn-dco", StringComparison.OrdinalIgnoreCase))
                {
                    hasDco = true;
                }
            }
        }
        catch
        {
            // Abaikan error enumerasi adapter
        }

        try
        {
            string driversDir = Path.Combine(Environment.SystemDirectory, "drivers");
            if (File.Exists(Path.Combine(driversDir, "tap0901.sys")))
            {
                hasTap = true;
            }
            if (File.Exists(Path.Combine(driversDir, "wintun.sys")))
            {
                hasWintun = true;
            }
            if (File.Exists(Path.Combine(driversDir, "ovpn-dco.sys")))
            {
                hasDco = true;
            }
        }
        catch
        {
            // Abaikan error cek folder system32\drivers
        }

        return (hasTap, hasWintun, hasDco);
    }

    /// <summary>
    /// Menentukan driver Windows efektif untuk OpenVPN standalone UAC Admin.
    /// Karena Wintun pada OpenVPN 2.6 membutuhkan privilege SYSTEM (Interactive Service),
    /// TAP-Windows6 selalu diprioritaskan saat tersedia agar kompatibel dengan UAC Admin maupun topology net30/subnet.
    /// Saat TAP-Windows6 tidak tersedia, Wintun hanya dipilih jika opsi Prefer Wintun (UseWintun) diaktifkan.
    /// </summary>
    public static string? ResolveEffectiveWindowsDriver(
        OpenVpnProfile profile,
        string originalOvpn,
        OpenVpnBinaryInfo binary,
        bool forceTapFallback = false)
    {
        if (forceTapFallback)
        {
            return binary.HasTapWindowsDriver ? "tap-windows6" : null;
        }

        if (binary.HasTapWindowsDriver)
        {
            return "tap-windows6";
        }

        if (profile.UseWintun && binary.HasWintunDriver && !ContainsTopologyNet30(originalOvpn))
        {
            return "wintun";
        }

        return null;
    }

    private static bool ContainsTopologyNet30(string ovpnContent)
    {
        string? currentInlineTag = null;
        foreach (string rawLine in (ovpnContent ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            string line = rawLine.Trim();
            if (currentInlineTag is not null)
            {
                if (string.Equals(line, $"</{currentInlineTag}>", StringComparison.OrdinalIgnoreCase))
                {
                    currentInlineTag = null;
                }
                continue;
            }

            if (TryGetInlineOpeningTag(line, out string? openTag))
            {
                currentInlineTag = openTag;
                continue;
            }

            if (string.IsNullOrEmpty(line) || line.StartsWith('#') || line.StartsWith(';'))
            {
                continue;
            }

            string[] parts = line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2 &&
                string.Equals(parts[0], "topology", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(parts[1], "net30", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Menyalin file .ovpn pilihan user ke folder portable data/vpn/<profileId>.ovpn.
    /// </summary>
    public string ImportOvpnFile(string sourceFilePath, string profileId)
    {
        _paths.EnsureDirectoriesExist();
        string fileName = $"{profileId}.ovpn";
        string targetPath = Path.Combine(_paths.VpnDirectory, fileName);
        string content = File.ReadAllText(sourceFilePath);
        File.WriteAllText(targetPath, content, Utf8NoBom);
        return fileName;
    }

    public string GetOvpnFullPath(OpenVpnProfile profile) =>
        Path.Combine(_paths.VpnDirectory, profile.OvpnFileName);

    public void DeleteOvpnFiles(OpenVpnProfile profile)
    {
        TryDeleteFile(Path.Combine(_paths.VpnDirectory, profile.OvpnFileName));
        TryDeleteFile(Path.Combine(_paths.VpnDirectory, $".runtime-{profile.Id}.ovpn"));
        TryDeleteFile(Path.Combine(_paths.VpnDirectory, $".auth-{profile.Id}.tmp"));
        TryDeleteFile(Path.Combine(_paths.VpnDirectory, $".log-{profile.Id}.log"));
    }

    /// <summary>
    /// Mengekstrak informasi remote host, port, protokol, tipe device, dan kebutuhan auth-user-pass dari isi .ovpn.
    /// </summary>
    public static OvpnMetadata ParseOvpnMetadata(string ovpnContent)
    {
        string remoteHost = string.Empty;
        int remotePort = 1194;
        string proto = "udp";
        bool requiresAuth = false;
        string devType = "tun";

        string? currentInlineTag = null;
        foreach (string rawLine in (ovpnContent ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            string line = rawLine.Trim();
            if (currentInlineTag is not null)
            {
                if (string.Equals(line, $"</{currentInlineTag}>", StringComparison.OrdinalIgnoreCase))
                {
                    currentInlineTag = null;
                }
                continue;
            }

            if (TryGetInlineOpeningTag(line, out string? openTag))
            {
                currentInlineTag = openTag;
                continue;
            }

            if (string.IsNullOrEmpty(line) || line.StartsWith('#') || line.StartsWith(';'))
            {
                continue;
            }

            string[] parts = line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0)
            {
                continue;
            }

            string directive = parts[0].ToLowerInvariant();
            switch (directive)
            {
                case "remote" when parts.Length >= 2 && string.IsNullOrEmpty(remoteHost):
                    remoteHost = parts[1].Trim('"');
                    if (parts.Length >= 3 && int.TryParse(parts[2], out int parsedPort) && parsedPort is >= 1 and <= 65535)
                    {
                        remotePort = parsedPort;
                    }
                    if (parts.Length >= 4)
                    {
                        proto = NormalizeProto(parts[3]);
                    }
                    break;

                case "proto" when parts.Length >= 2:
                    proto = NormalizeProto(parts[1]);
                    break;

                case "auth-user-pass":
                    requiresAuth = true;
                    break;

                case "dev" when parts.Length >= 2:
                    devType = parts[1].Trim().ToLowerInvariant();
                    break;
            }
        }

        return new OvpnMetadata(remoteHost, remotePort, proto, requiresAuth, devType);
    }

    /// <summary>
    /// Menyusun konfigurasi runtime .ovpn yang mempertahankan blok sertifikat inline dan
    /// menyuntikkan mode Split-Only (route-metric tinggi + abaikan redirect-gateway/block-outside-dns).
    /// </summary>
    public static string BuildRuntimeOvpnContent(
        string originalOvpn,
        OpenVpnProfile profile,
        string? authFilePath,
        int managementPort,
        string logFilePath,
        bool useWintun) =>
        BuildRuntimeOvpnContent(
            originalOvpn,
            profile,
            authFilePath,
            managementPort,
            logFilePath,
            windowsDriver: useWintun ? "wintun" : null);

    public static string BuildRuntimeOvpnContent(
        string originalOvpn,
        OpenVpnProfile profile,
        string? authFilePath,
        int managementPort,
        string logFilePath,
        string? windowsDriver)
    {
        var sb = new StringBuilder();
        string? currentInlineTag = null;
        string[] lines = (originalOvpn ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');

        foreach (string rawLine in lines)
        {
            string trimmed = rawLine.Trim();
            if (currentInlineTag is not null)
            {
                sb.AppendLine(rawLine);
                if (string.Equals(trimmed, $"</{currentInlineTag}>", StringComparison.OrdinalIgnoreCase))
                {
                    currentInlineTag = null;
                }
                continue;
            }

            if (TryGetInlineOpeningTag(trimmed, out string? openTag))
            {
                currentInlineTag = openTag;
                sb.AppendLine(rawLine);
                continue;
            }

            if (!string.IsNullOrEmpty(trimmed) && !trimmed.StartsWith('#') && !trimmed.StartsWith(';'))
            {
                string directive = trimmed.Split([' ', '\t'], 2, StringSplitOptions.RemoveEmptyEntries)[0].ToLowerInvariant();
                bool commentOut = directive is "management" or "log" or "log-append" or "windows-driver";

                if (!string.IsNullOrWhiteSpace(authFilePath) && directive == "auth-user-pass")
                {
                    commentOut = true;
                }

                if (profile.SplitOnlyMode &&
                    directive is "redirect-gateway" or "redirect-private" or "block-outside-dns")
                {
                    commentOut = true;
                }

                if (commentOut)
                {
                    sb.AppendLine($"# [SplitConnect] {rawLine}");
                    continue;
                }
            }

            sb.AppendLine(rawLine);
        }

        sb.AppendLine();
        sb.AppendLine("# === SplitConnect Managed Runtime Directives ===");
        sb.AppendLine($"management 127.0.0.1 {managementPort}");
        sb.AppendLine($"log \"{EscapeOvpnPath(logFilePath)}\"");
        sb.AppendLine("verb 3");

        if (!string.IsNullOrWhiteSpace(windowsDriver))
        {
            sb.AppendLine($"windows-driver {windowsDriver.Trim()}");
        }

        if (!string.IsNullOrWhiteSpace(authFilePath))
        {
            sb.AppendLine($"auth-user-pass \"{EscapeOvpnPath(authFilePath)}\"");
            sb.AppendLine("auth-nocache");
        }

        if (profile.SplitOnlyMode)
        {
            int metric = Math.Clamp(profile.SplitRouteMetric, 100, 9000);
            sb.AppendLine($"route-metric {metric}");
            sb.AppendLine("pull-filter ignore \"redirect-gateway\"");
            sb.AppendLine("pull-filter ignore \"redirect-private\"");
            sb.AppendLine("pull-filter ignore \"block-outside-dns\"");
            sb.AppendLine($"route 0.0.0.0 0.0.0.0 vpn_gateway {metric}");
        }

        return sb.ToString();
    }

    public Task<(bool Success, string Message)> ConnectAsync(
        OpenVpnProfile profile,
        AppSettings settings,
        CancellationToken ct = default) =>
        ConnectInternalAsync(profile, settings, forceTapFallback: false, ct);

    private async Task<(bool Success, string Message)> ConnectInternalAsync(
        OpenVpnProfile profile,
        AppSettings settings,
        bool forceTapFallback,
        CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows())
        {
            const string msg = "OpenVPN connection management is only supported on Windows.";
            SetErrorStatus(profile.Id, msg);
            return (false, msg);
        }

        if (_sessions.ContainsKey(profile.Id))
        {
            return (false, $"OpenVPN profile '{profile.Name}' is already active or connecting.");
        }

        OpenVpnBinaryInfo binary = DetectOpenVpnBinary(settings.CustomOpenVpnExecutablePath);
        if (!binary.IsAvailable)
        {
            const string msg = "OpenVPN binary (openvpn.exe) not found. Click 'Download Portable + Driver' to set it up automatically.";
            SetErrorStatus(profile.Id, msg);
            return (false, msg);
        }

        if (!binary.HasAnyVirtualDriver)
        {
            const string msg = "No OpenVPN virtual network driver (TAP-Windows6/Wintun/DCO) is installed on Windows. Click 'Install Driver' to set it up automatically.";
            SetErrorStatus(profile.Id, msg);
            return (false, msg);
        }

        string ovpnSourcePath = GetOvpnFullPath(profile);
        if (string.IsNullOrWhiteSpace(profile.OvpnFileName) || !File.Exists(ovpnSourcePath))
        {
            string msg = $"Config file '{profile.OvpnFileName}' was not found in data/vpn/. Re-import the .ovpn file.";
            SetErrorStatus(profile.Id, msg);
            return (false, msg);
        }

        string? authFilePath = null;
        var secretsToRedact = new List<string?>();
        if (profile.RequiresAuthUserPass)
        {
            string password = DpapiSecretProtector.UnprotectFromBase64(profile.ProtectedPassword);
            if (string.IsNullOrWhiteSpace(profile.Username) || string.IsNullOrEmpty(password))
            {
                const string msg = "This .ovpn profile requires Username & Password. Edit the profile to enter credentials.";
                SetErrorStatus(profile.Id, msg);
                return (false, msg);
            }

            secretsToRedact.Add(password);
            authFilePath = Path.Combine(_paths.VpnDirectory, $".auth-{profile.Id}.tmp");
            File.WriteAllText(authFilePath, $"{profile.Username}\n{password}\n", Utf8NoBom);
        }

        int managementPort = AllocateFreeLoopbackPort();
        string runtimeOvpnPath = Path.Combine(_paths.VpnDirectory, $".runtime-{profile.Id}.ovpn");
        string logFilePath = Path.Combine(_paths.VpnDirectory, $".log-{profile.Id}.log");
        TryDeleteFile(logFilePath);

        string originalOvpn = File.ReadAllText(ovpnSourcePath);
        string? effectiveDriver = ResolveEffectiveWindowsDriver(profile, originalOvpn, binary, forceTapFallback);
        string runtimeOvpn = BuildRuntimeOvpnContent(
            originalOvpn,
            profile,
            authFilePath,
            managementPort,
            logFilePath,
            windowsDriver: effectiveDriver);
        File.WriteAllText(runtimeOvpnPath, runtimeOvpn, Utf8NoBom);

        string args = $"--config \"{runtimeOvpnPath}\"";
        if (!string.IsNullOrWhiteSpace(profile.ExtraOpenVpnArgs))
        {
            args += " " + profile.ExtraOpenVpnArgs.Trim();
        }

        Process? proc;
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = binary.ExecutablePath,
                Arguments = args,
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
                WorkingDirectory = Path.GetDirectoryName(binary.ExecutablePath) ?? _paths.VpnDirectory
            };

            proc = Process.Start(psi);
            if (proc is null)
            {
                CleanupSessionFiles(runtimeOvpnPath, authFilePath);
                const string msg = "Failed to start OpenVPN process.";
                SetErrorStatus(profile.Id, msg);
                return (false, msg);
            }
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            CleanupSessionFiles(runtimeOvpnPath, authFilePath);
            SetStatus(new OpenVpnRuntimeStatus { ProfileId = profile.Id, State = OpenVpnConnectionState.Disconnected });
            return (false, "Administrator permission (UAC) was cancelled.");
        }
        catch (Exception ex)
        {
            CleanupSessionFiles(runtimeOvpnPath, authFilePath);
            SetErrorStatus(profile.Id, ex.Message);
            return (false, $"OpenVPN start error: {ex.Message}");
        }

        bool allowTapFallback = string.Equals(effectiveDriver, "wintun", StringComparison.OrdinalIgnoreCase) &&
                                binary.HasTapWindowsDriver &&
                                !forceTapFallback;

        var session = new ActiveSession
        {
            Profile = profile.Clone(),
            SettingsSnapshot = settings,
            Process = proc,
            ManagementPort = managementPort,
            RuntimeOvpnPath = runtimeOvpnPath,
            LogFilePath = logFilePath,
            AuthFilePath = authFilePath,
            UsedDriver = effectiveDriver,
            AllowTapFallback = allowTapFallback,
            Secrets = secretsToRedact.Where(s => !string.IsNullOrEmpty(s)).Cast<string>().ToArray()
        };

        _sessions[profile.Id] = session;
        string modeLabel = profile.SplitOnlyMode ? $"Split-Only (metric {profile.SplitRouteMetric})" : "Full Tunnel";
        string driverTag = string.IsNullOrWhiteSpace(effectiveDriver) ? "auto" : effectiveDriver;
        EmitLog(LogLevelKind.Info, profile.Name, $"Starting OpenVPN ({binary.SourceLabel}, {modeLabel}, driver={driverTag})...");
        SetStatus(new OpenVpnRuntimeStatus
        {
            ProfileId = profile.Id,
            State = OpenVpnConnectionState.Connecting,
            ProcessId = proc.Id
        });

        session.MonitorTask = Task.Run(() => MonitorConnectionAsync(session, ct));
        return (true, $"Connecting OpenVPN '{profile.Name}' ({modeLabel})...");
    }

    public async Task DisconnectAsync(string profileId)
    {
        if (!_sessions.TryGetValue(profileId, out ActiveSession? session))
        {
            if (IsConnectedOrConnecting(profileId))
            {
                SetStatus(new OpenVpnRuntimeStatus
                {
                    ProfileId = profileId,
                    State = OpenVpnConnectionState.Disconnected
                });
            }
            return;
        }

        session.IntentionalDisconnect = true;
        SetStatus(GetStatus(profileId) with { State = OpenVpnConnectionState.Disconnecting });
        EmitLog(LogLevelKind.Info, session.Profile.Name, "Disconnecting OpenVPN tunnel...");

        try
        {
            lock (session.WriterLock)
            {
                session.MgmtWriter?.Write("signal SIGTERM\r\n");
                session.MgmtWriter?.Flush();
            }
        }
        catch
        {
            // Jika socket management sudah tertutup, lanjut tunggu proses keluar
        }

        try
        {
            using var waitCts = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            await session.Process.WaitForExitAsync(waitCts.Token).ConfigureAwait(false);
        }
        catch
        {
            try
            {
                if (!session.Process.HasExited)
                {
                    session.Process.Kill(entireProcessTree: true);
                }
            }
            catch
            {
                // Abaikan jika tidak memiliki izin kill proses elevated yang sudah selesai
            }
        }

        try
        {
            session.Cts.Cancel();
        }
        catch
        {
            // Abaikan error pembatalan
        }

        if (session.MonitorTask is not null)
        {
            try
            {
                await session.MonitorTask.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            }
            catch
            {
                // Abaikan timeout shutdown monitor
            }
        }

        _sessions.TryRemove(profileId, out _);
        CleanupSessionFiles(session.RuntimeOvpnPath, session.AuthFilePath);
        session.Process.Dispose();
        session.Cts.Dispose();
        SetStatus(new OpenVpnRuntimeStatus
        {
            ProfileId = profileId,
            State = OpenVpnConnectionState.Disconnected
        });
        EmitLog(LogLevelKind.Info, session.Profile.Name, "OpenVPN tunnel disconnected.");
    }

    public async Task DisconnectAllAsync()
    {
        string[] ids = _sessions.Keys.ToArray();
        foreach (string id in ids)
        {
            await DisconnectAsync(id).ConfigureAwait(false);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await DisconnectAllAsync().ConfigureAwait(false);
    }

    private async Task MonitorConnectionAsync(ActiveSession session, CancellationToken outerCt)
    {
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(session.Cts.Token, outerCt);
        CancellationToken ct = linkedCts.Token;

        try
        {
            TcpClient? client = null;
            DateTime connectDeadline = DateTime.UtcNow.AddSeconds(15);

            while (DateTime.UtcNow < connectDeadline && !ct.IsCancellationRequested)
            {
                if (session.Process.HasExited)
                {
                    break;
                }

                try
                {
                    var candidate = new TcpClient();
                    await candidate.ConnectAsync(IPAddress.Loopback, session.ManagementPort, ct).ConfigureAwait(false);
                    client = candidate;
                    break;
                }
                catch
                {
                    await Task.Delay(250, ct).ConfigureAwait(false);
                }
            }

            if (client is not null)
            {
                using (client)
                using (NetworkStream stream = client.GetStream())
                using (var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, bufferSize: 1024, leaveOpen: true))
                using (var writer = new StreamWriter(stream, Utf8NoBom, bufferSize: 512, leaveOpen: true) { AutoFlush = true })
                {
                    lock (session.WriterLock)
                    {
                        session.MgmtWriter = writer;
                    }

                    await writer.WriteAsync("state on\r\nlog on\r\n").ConfigureAwait(false);

                    while (!ct.IsCancellationRequested && !session.Process.HasExited)
                    {
                        string? line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
                        if (line is null)
                        {
                            break;
                        }

                        if (line.StartsWith(">STATE:", StringComparison.Ordinal))
                        {
                            HandleStateLine(session, line);
                        }
                        else if (line.StartsWith(">LOG:", StringComparison.Ordinal))
                        {
                            HandleLogLine(session, line);
                        }
                    }

                    lock (session.WriterLock)
                    {
                        session.MgmtWriter = null;
                    }
                }
            }

            // Pastikan proses selesai sebelum membersihkan file sementara
            if (!session.Process.HasExited && !ct.IsCancellationRequested)
            {
                await session.Process.WaitForExitAsync(ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Shutdown normal
        }
        catch (IOException) when (session.Process.HasExited || session.IntentionalDisconnect)
        {
            // Socket management ditutup saat OpenVPN keluar
        }
        catch (Exception ex)
        {
            string safe = DpapiSecretProtector.RedactSecrets(ex.Message, session.Secrets);
            EmitLog(LogLevelKind.Warning, session.Profile.Name, $"OpenVPN monitor error: {safe}");
        }
        finally
        {
            if (!session.IntentionalDisconnect && _sessions.TryRemove(session.Profile.Id, out _))
            {
                try
                {
                    if (!session.Process.HasExited)
                    {
                        using var flushCts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                        await session.Process.WaitForExitAsync(flushCts.Token).ConfigureAwait(false);
                    }
                }
                catch
                {
                    // Abaikan bila proses sudah keluar atau timeout tunggu flush log
                }

                string tailError = ReadLogTailError(session.LogFilePath, session.Secrets);
                bool shouldRetryTap = session.AllowTapFallback &&
                                      (tailError.Contains("Wintun requires", StringComparison.OrdinalIgnoreCase) ||
                                       tailError.Contains("Wintun requires SYSTEM privileges", StringComparison.OrdinalIgnoreCase) ||
                                       tailError.Contains("topology net30", StringComparison.OrdinalIgnoreCase) ||
                                       tailError.Contains("no TAP-Windows, Wintun", StringComparison.OrdinalIgnoreCase));

                CleanupSessionFiles(session.RuntimeOvpnPath, session.AuthFilePath);
                session.Process.Dispose();
                session.Cts.Dispose();

                if (shouldRetryTap)
                {
                    EmitLog(LogLevelKind.Warning, session.Profile.Name, "Server requires topology net30 / TAP-Windows6 — automatically retrying with TAP-Windows6 driver...");
                    _ = Task.Run(async () =>
                    {
                        var (retryOk, retryMsg) = await ConnectInternalAsync(
                            session.Profile,
                            session.SettingsSnapshot,
                            forceTapFallback: true,
                            CancellationToken.None).ConfigureAwait(false);
                        if (!retryOk)
                        {
                            EmitLog(LogLevelKind.Error, session.Profile.Name, $"TAP-Windows6 fallback failed: {retryMsg}");
                        }
                    });
                }
                else if (!string.IsNullOrWhiteSpace(tailError))
                {
                    SetStatus(new OpenVpnRuntimeStatus
                    {
                        ProfileId = session.Profile.Id,
                        State = OpenVpnConnectionState.Error,
                        LastError = tailError
                    });
                    EmitLog(LogLevelKind.Error, session.Profile.Name, $"OpenVPN exited: {tailError}");
                }
                else
                {
                    SetStatus(new OpenVpnRuntimeStatus
                    {
                        ProfileId = session.Profile.Id,
                        State = OpenVpnConnectionState.Disconnected
                    });
                    EmitLog(LogLevelKind.Info, session.Profile.Name, "OpenVPN process exited.");
                }
            }
        }
    }

    private void HandleStateLine(ActiveSession session, string stateLine)
    {
        // Format: >STATE:timestamp,state_name,description,local_ip,remote_ip,...
        string payload = stateLine[7..];
        string[] parts = payload.Split(',');
        if (parts.Length < 2)
        {
            return;
        }

        string stateName = parts[1].Trim().ToUpperInvariant();
        string desc = parts.Length >= 3 ? parts[2].Trim() : string.Empty;
        string localIp = parts.Length >= 4 ? parts[3].Trim() : string.Empty;
        string remoteIp = parts.Length >= 5 ? parts[4].Trim() : string.Empty;

        switch (stateName)
        {
            case "CONNECTED":
                // Hapus file kredensial sementara segera setelah tunnel sukses terbentuk
                TryDeleteFile(session.AuthFilePath);
                SetStatus(new OpenVpnRuntimeStatus
                {
                    ProfileId = session.Profile.Id,
                    State = OpenVpnConnectionState.Connected,
                    ProcessId = session.Process.Id,
                    AssignedIPv4 = localIp,
                    RemoteIPv4 = remoteIp,
                    ConnectedAtUtc = DateTimeOffset.UtcNow
                });
                string modeNote = session.Profile.SplitOnlyMode ? " [Split-Only]" : " [Full Tunnel]";
                EmitLog(
                    LogLevelKind.Success,
                    session.Profile.Name,
                    $"Connected{modeNote} — VPN IP {localIp} (remote {remoteIp}). Assign apps to the VPN adapter in sidebar.");
                break;

            case "AUTH":
            case "GET_CONFIG":
            case "ASSIGN_IP":
            case "ADD_ROUTES":
            case "RESOLVE":
            case "TCP_CONNECT":
            case "WAIT":
            case "RECONNECTING":
                SetStatus(GetStatus(session.Profile.Id) with
                {
                    State = OpenVpnConnectionState.Connecting,
                    ProcessId = session.Process.Id
                });
                break;

            case "EXITING":
                if (!session.IntentionalDisconnect && desc.Contains("auth-failure", StringComparison.OrdinalIgnoreCase))
                {
                    SetStatus(new OpenVpnRuntimeStatus
                    {
                        ProfileId = session.Profile.Id,
                        State = OpenVpnConnectionState.Error,
                        LastError = "Authentication failed (check username/password)."
                    });
                }
                break;
        }
    }

    private void HandleLogLine(ActiveSession session, string logLine)
    {
        // Format: >LOG:timestamp,flags,message
        string[] parts = logLine[5..].Split(',', 3);
        if (parts.Length < 3)
        {
            return;
        }

        string flags = parts[1];
        string msg = DpapiSecretProtector.RedactSecrets(parts[2].Trim(), session.Secrets);
        if (flags.Contains('F', StringComparison.Ordinal) || flags.Contains('E', StringComparison.Ordinal))
        {
            EmitLog(LogLevelKind.Error, session.Profile.Name, msg);
        }
        else if (flags.Contains('W', StringComparison.Ordinal))
        {
            EmitLog(LogLevelKind.Warning, session.Profile.Name, msg);
        }
        else if (msg.Contains("AUTH_FAILED", StringComparison.OrdinalIgnoreCase) ||
                 msg.Contains("Initialization Sequence Completed", StringComparison.OrdinalIgnoreCase) ||
                 msg.Contains("SIGTERM", StringComparison.OrdinalIgnoreCase))
        {
            EmitLog(LogLevelKind.Info, session.Profile.Name, msg);
        }
    }

    private static string ReadLogTailError(string logFilePath, string[] secrets)
    {
        try
        {
            if (!File.Exists(logFilePath))
            {
                return string.Empty;
            }

            var lines = new List<string>();
            using (var fs = new FileStream(logFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var sr = new StreamReader(fs, Encoding.UTF8))
            {
                string? line;
                while ((line = sr.ReadLine()) is not null)
                {
                    lines.Add(line);
                }
            }

            for (int i = lines.Count - 1; i >= Math.Max(0, lines.Count - 30); i--)
            {
                string line = lines[i];
                if (line.Contains("AUTH_FAILED", StringComparison.OrdinalIgnoreCase))
                {
                    return "Authentication failed (invalid username or password).";
                }
                if (line.Contains("FATAL:", StringComparison.OrdinalIgnoreCase) ||
                    line.Contains("ERROR:", StringComparison.OrdinalIgnoreCase) ||
                    line.Contains("Options error:", StringComparison.OrdinalIgnoreCase) ||
                    line.Contains("There are no TAP-Windows", StringComparison.OrdinalIgnoreCase) ||
                    line.Contains("Wintun requires", StringComparison.OrdinalIgnoreCase) ||
                    line.Contains("topology net30", StringComparison.OrdinalIgnoreCase))
                {
                    return DpapiSecretProtector.RedactSecrets(line.Trim(), secrets);
                }
            }
        }
        catch
        {
            // Abaikan error baca log tail
        }

        return string.Empty;
    }

    private void CleanupOrphanedRuntimeFiles()
    {
        try
        {
            if (!Directory.Exists(_paths.VpnDirectory))
            {
                return;
            }

            foreach (string pattern in new[] { ".auth-*.tmp", ".runtime-*.ovpn" })
            {
                foreach (string file in Directory.GetFiles(_paths.VpnDirectory, pattern))
                {
                    TryDeleteFile(file);
                }
            }
        }
        catch
        {
            // Abaikan error cleanup startup
        }
    }

    private static void CleanupSessionFiles(string runtimeOvpnPath, string? authFilePath)
    {
        TryDeleteFile(authFilePath);
        TryDeleteFile(runtimeOvpnPath);
    }

    private static void TryDeleteFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Abaikan jika file sedang terkunci
        }
    }

    private static int AllocateFreeLoopbackPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }
        finally
        {
            listener.Stop();
        }
    }

    private static bool TryGetInlineOpeningTag(string trimmedLine, out string? tagName)
    {
        tagName = null;
        if (!trimmedLine.StartsWith('<') || !trimmedLine.EndsWith('>') || trimmedLine.StartsWith("</", StringComparison.Ordinal))
        {
            return false;
        }

        string candidate = trimmedLine[1..^1].Trim();
        if (InlineBlockTags.Contains(candidate))
        {
            tagName = candidate;
            return true;
        }

        return false;
    }

    private static string NormalizeProto(string raw)
    {
        string lower = raw.Trim().ToLowerInvariant();
        if (lower.StartsWith("tcp", StringComparison.Ordinal))
        {
            return "tcp";
        }
        return "udp";
    }

    private static string EscapeOvpnPath(string fullPath) =>
        fullPath.Replace('\\', '/');

    private void SetErrorStatus(string profileId, string errorMessage) =>
        SetStatus(new OpenVpnRuntimeStatus
        {
            ProfileId = profileId,
            State = OpenVpnConnectionState.Error,
            LastError = errorMessage
        });

    private void SetStatus(OpenVpnRuntimeStatus status)
    {
        _statuses[status.ProfileId] = status;
        StatusChanged?.Invoke(status);
    }

    private void EmitLog(LogLevelKind level, string profileName, string message)
    {
        LogEmitted?.Invoke(new TrafficLogEntry
        {
            TimestampUtc = DateTimeOffset.UtcNow,
            Level = level,
            Protocol = "OVPN",
            RuleName = profileName,
            Message = message
        });
    }
}
