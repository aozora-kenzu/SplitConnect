using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using SplitConnect.Core.Models;
using SplitConnect.Core.Storage;

namespace SplitConnect.Core.Launching;

/// <summary>
/// Spesifikasi hasil persiapan peluncuran proses (argumen, env vars, dan folder profil portable).
/// </summary>
public sealed record AppLaunchSpec
{
    public required string FileName { get; init; }
    public required string Arguments { get; init; }
    public string? WorkingDirectory { get; init; }
    public string? IsolatedProfileDirectory { get; init; }
    public string? MainProfileDirectory { get; init; }
    public IReadOnlyDictionary<string, string> EnvironmentVariables { get; init; } =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// Menyiapkan profil terisolasi (Chromium / Firefox user.js), meluncurkan aplikasi target
/// dengan rute proxy lokal SplitConnect, serta melacak dan me-restart proses aplikasi milik rule secara aman.
/// </summary>
public sealed class AppLauncherService
{
    private sealed record TrackedProcessInfo(int Pid, string ProcessName, DateTime StartTimeUtc);

    private readonly PortablePaths _paths;
    private readonly ConcurrentDictionary<string, List<TrackedProcessInfo>> _trackedByRule =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly object _trackSync = new();

    public AppLauncherService(PortablePaths paths)
    {
        _paths = paths;
    }

    /// <summary>
    /// Membangun spesifikasi peluncuran dan (khusus Firefox) menyiapkan file user.js pada folder profil portable.
    /// </summary>
    public AppLaunchSpec PrepareLaunchSpec(AppRouteRule rule, bool writeProfileFiles = true)
    {
        if (rule.LaunchMode == AppLaunchMode.ManualProxy)
        {
            throw new InvalidOperationException("ManualProxy rules are configured inside the target application directly.");
        }

        if (string.IsNullOrWhiteSpace(rule.ExecutablePath))
        {
            throw new InvalidOperationException("Executable path is required to launch this rule.");
        }

        string exePath = rule.ExecutablePath.Trim().Trim('"');
        string? workingDir = Path.GetDirectoryName(exePath);
        string? profileDir = null;
        string? mainProfileDir = null;
        var envVars = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var args = new List<string>();

        if (rule.UseIsolatedProfile &&
            (rule.LaunchMode == AppLaunchMode.ChromiumBrowser || rule.LaunchMode == AppLaunchMode.FirefoxBrowser))
        {
            string folder = SanitizeFolderName(
                string.IsNullOrWhiteSpace(rule.ProfileFolderName) ? rule.Name : rule.ProfileFolderName,
                rule.Id);
            profileDir = Path.Combine(_paths.ProfilesDirectory, folder);
            if (writeProfileFiles)
            {
                Directory.CreateDirectory(profileDir);
            }
        }

        switch (rule.LaunchMode)
        {
            case AppLaunchMode.ChromiumBrowser:
                args.Add($"--proxy-server=\"{rule.Socks5Endpoint}\"");
                if (rule.UseBoundDns)
                {
                    // Cegah DNS leak lokal Chromium dengan memaksa semua resolusi melewati proxy SOCKS5
                    args.Add("--host-resolver-rules=\"MAP * ~NOTFOUND , EXCLUDE 127.0.0.1\"");
                }
                if (!string.IsNullOrWhiteSpace(profileDir))
                {
                    args.Add($"--user-data-dir=\"{profileDir}\"");
                    args.Add("--no-first-run");
                }
                break;

            case AppLaunchMode.FirefoxBrowser:
                if (rule.UseIsolatedProfile)
                {
                    if (string.IsNullOrWhiteSpace(profileDir))
                    {
                        string folder = SanitizeFolderName(
                            string.IsNullOrWhiteSpace(rule.ProfileFolderName) ? rule.Name : rule.ProfileFolderName,
                            rule.Id);
                        profileDir = Path.Combine(_paths.ProfilesDirectory, folder);
                    }

                    if (writeProfileFiles)
                    {
                        Directory.CreateDirectory(profileDir);
                        string userJsPath = Path.Combine(profileDir, "user.js");
                        File.WriteAllText(
                            userJsPath,
                            FirefoxProfileManager.BuildIsolatedUserJs(rule),
                            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                    }

                    args.Add("-no-remote");
                    args.Add($"-profile \"{profileDir}\"");
                }
                else
                {
                    mainProfileDir = FirefoxProfileManager.ResolveMainProfileDirectory(exePath, rule.ProfileFolderName);
                    if (string.IsNullOrWhiteSpace(mainProfileDir))
                    {
                        throw new InvalidOperationException(
                            "Could not locate Firefox main profile directory. Open Firefox once first, paste the profile path, or enable Isolated Profile.");
                    }

                    if (writeProfileFiles)
                    {
                        FirefoxProfileManager.ApplyManagedUserJs(
                            mainProfileDir,
                            FirefoxProfileManager.BuildMainProfileManagedBlock(rule));
                    }

                    if (!string.IsNullOrWhiteSpace(rule.ProfileFolderName) &&
                        Path.IsPathRooted(rule.ProfileFolderName.Trim().Trim('"')))
                    {
                        args.Add($"-profile \"{mainProfileDir}\"");
                    }
                }
                break;

            case AppLaunchMode.CliEnvironment:
                envVars["HTTP_PROXY"] = rule.HttpEndpoint;
                envVars["HTTPS_PROXY"] = rule.HttpEndpoint;
                envVars["ALL_PROXY"] = rule.Socks5Endpoint;
                envVars["http_proxy"] = rule.HttpEndpoint;
                envVars["https_proxy"] = rule.HttpEndpoint;
                envVars["all_proxy"] = rule.Socks5Endpoint;
                envVars["NO_PROXY"] = "localhost,127.0.0.1";
                envVars["no_proxy"] = "localhost,127.0.0.1";
                break;
        }

        if (!string.IsNullOrWhiteSpace(rule.ExtraArguments))
        {
            args.Add(rule.ExtraArguments.Trim());
        }

        return new AppLaunchSpec
        {
            FileName = exePath,
            Arguments = string.Join(" ", args),
            WorkingDirectory = string.IsNullOrWhiteSpace(workingDir) ? null : workingDir,
            IsolatedProfileDirectory = profileDir,
            MainProfileDirectory = mainProfileDir,
            EnvironmentVariables = envVars
        };
    }

    /// <summary>
    /// Meluncurkan proses aplikasi target berdasarkan rule yang diberikan dan mencatat PID-nya untuk pelacakan.
    /// </summary>
    public (bool Success, int? ProcessId, string Message) LaunchRule(AppRouteRule rule)
    {
        try
        {
            AppLaunchSpec spec = PrepareLaunchSpec(rule, writeProfileFiles: true);
            if (!File.Exists(spec.FileName))
            {
                return (false, null, $"Executable not found: {spec.FileName}");
            }

            var psi = new ProcessStartInfo
            {
                FileName = spec.FileName,
                Arguments = spec.Arguments,
                UseShellExecute = false,
                WorkingDirectory = spec.WorkingDirectory ?? _paths.AppDirectory
            };

            foreach (var kv in spec.EnvironmentVariables)
            {
                psi.Environment[kv.Key] = kv.Value;
            }

            Process? proc = Process.Start(psi);
            if (proc is null)
            {
                return (false, null, $"Failed to start '{Path.GetFileName(spec.FileName)}'.");
            }

            RecordLaunchedProcess(rule.Id, proc);
            return (true, proc.Id, $"Launched {Path.GetFileName(spec.FileName)} (PID {proc.Id}) via 127.0.0.1:{rule.LocalPort}");
        }
        catch (Exception ex)
        {
            return (false, null, $"Launch error: {ex.Message}");
        }
    }

    /// <summary>
    /// Memeriksa apakah aplikasi target yang diluncurkan untuk rule ini sedang aktif/berjalan.
    /// Tidak pernah menyentuh instance browser reguler di luar profil terisolasi rule.
    /// </summary>
    public bool IsRuleAppRunning(AppRouteRule rule)
    {
        List<Process> matching = FindRunningProcessesForRule(rule);
        bool anyRunning = matching.Count > 0;
        DisposeProcesses(matching);
        return anyRunning;
    }

    /// <summary>
    /// Menyisipkan blok konfigurasi PAC crash-safe ke user.js profil utama Firefox.
    /// </summary>
    public (bool Applied, string? ProfileDir, string Message) ApplyMainProfileRouting(AppRouteRule rule)
    {
        if (rule.LaunchMode != AppLaunchMode.FirefoxBrowser || rule.UseIsolatedProfile)
        {
            return (false, null, "Rule is not configured for Firefox Main Profile mode.");
        }

        string? mainProfileDir = FirefoxProfileManager.ResolveMainProfileDirectory(rule.ExecutablePath, rule.ProfileFolderName);
        if (string.IsNullOrWhiteSpace(mainProfileDir))
        {
            return (false, null, "Could not locate Firefox main profile directory. Open Firefox once first, paste the profile path, or enable Isolated Profile.");
        }

        try
        {
            FirefoxProfileManager.ApplyManagedUserJs(
                mainProfileDir,
                FirefoxProfileManager.BuildMainProfileManagedBlock(rule));
            return (true, mainProfileDir, $"Applied crash-safe PAC routing to Firefox Main Profile ({mainProfileDir}).");
        }
        catch (Exception ex)
        {
            return (false, mainProfileDir, $"Failed to write Firefox user.js: {ex.Message}");
        }
    }

    /// <summary>
    /// Menghapus blok konfigurasi SplitConnect dari user.js profil utama Firefox,
    /// dan membersihkan prefs.js bila Firefox sedang tidak berjalan.
    /// </summary>
    public (bool Cleaned, string? ProfileDir) CleanupMainProfileRouting(AppRouteRule rule)
    {
        if (rule.LaunchMode != AppLaunchMode.FirefoxBrowser || rule.UseIsolatedProfile)
        {
            return (false, null);
        }

        string? mainProfileDir = FirefoxProfileManager.ResolveMainProfileDirectory(rule.ExecutablePath, rule.ProfileFolderName);
        if (string.IsNullOrWhiteSpace(mainProfileDir))
        {
            return (false, null);
        }

        bool cleaned = false;
        try
        {
            cleaned |= FirefoxProfileManager.RemoveManagedUserJs(mainProfileDir);
        }
        catch
        {
            // Abaikan jika file sedang terkunci
        }

        try
        {
            if (!IsRuleAppRunning(rule))
            {
                cleaned |= FirefoxProfileManager.CleanupPrefsJsIfManaged(mainProfileDir, rule.LocalPort);
            }
        }
        catch
        {
            // Abaikan error pembersihan prefs.js
        }

        return (cleaned, mainProfileDir);
    }

    /// <summary>
    /// Menutup secara aman seluruh proses aplikasi yang sedang berjalan milik rule tertentu
    /// (graceful CloseMainWindow terlebih dahulu, lalu fallback Kill jika masih aktif).
    /// </summary>
    public async Task<int> StopRuleAppAsync(AppRouteRule rule, CancellationToken ct = default)
    {
        bool isMainFirefox = rule.LaunchMode == AppLaunchMode.FirefoxBrowser && !rule.UseIsolatedProfile;
        int gracefulMs = isMainFirefox ? 3500 : 2500;
        int settleMs = isMainFirefox ? 350 : 250;

        List<Process> initial = FindRunningProcessesForRule(rule);
        if (initial.Count == 0)
        {
            return 0;
        }

        var stoppedPids = new HashSet<int>();
        try
        {
            // 1. Minta penutupan normal jendela utama agar sesi/profil browser tersimpan bersih
            foreach (Process p in initial)
            {
                try
                {
                    stoppedPids.Add(p.Id);
                    if (!p.HasExited && p.MainWindowHandle != IntPtr.Zero)
                    {
                        p.CloseMainWindow();
                    }
                }
                catch
                {
                    // Abaikan jika proses sudah keluar saat diminta tutup
                }
            }
        }
        finally
        {
            DisposeProcesses(initial);
        }

        // 2. Tunggu agar proses keluar sendiri
        DateTime gracefulDeadline = DateTime.UtcNow.AddMilliseconds(gracefulMs);
        while (DateTime.UtcNow < gracefulDeadline && !ct.IsCancellationRequested)
        {
            List<Process> remaining = FindRunningProcessesForRule(rule);
            int count = remaining.Count;
            DisposeProcesses(remaining);
            if (count == 0)
            {
                break;
            }
            await Task.Delay(120, ct).ConfigureAwait(false);
        }

        // 3. Paksa hentikan proses sisa milik rule ini saja (mis. background keep-alive Chromium)
        List<Process> stubborn = FindRunningProcessesForRule(rule);
        try
        {
            foreach (Process p in stubborn)
            {
                try
                {
                    stoppedPids.Add(p.Id);
                    if (!p.HasExited)
                    {
                        p.Kill(entireProcessTree: true);
                    }
                }
                catch
                {
                    // Abaikan jika sudah keluar
                }
            }
        }
        finally
        {
            DisposeProcesses(stubborn);
        }

        // 4. Tunggu sampai seluruh lock file profil (parent.lock / SingletonLock) dilepas OS
        DateTime killDeadline = DateTime.UtcNow.AddMilliseconds(1800);
        while (DateTime.UtcNow < killDeadline && !ct.IsCancellationRequested)
        {
            List<Process> leftover = FindRunningProcessesForRule(rule);
            int count = leftover.Count;
            DisposeProcesses(leftover);
            if (count == 0)
            {
                break;
            }
            await Task.Delay(100, ct).ConfigureAwait(false);
        }

        ClearTrackedProcesses(rule.Id);
        await Task.Delay(settleMs, ct).ConfigureAwait(false);
        return stoppedPids.Count;
    }

    /// <summary>
    /// Mengambil command line proses Windows milik user aktif tanpa dependensi eksternal (NtQueryInformationProcess).
    /// </summary>
    public static string? TryGetProcessCommandLine(int processId)
    {
        if (!OperatingSystem.IsWindows() || processId <= 0)
        {
            return null;
        }

        IntPtr hProcess = OpenProcess(ProcessQueryLimitedInformation, false, processId);
        if (hProcess == IntPtr.Zero)
        {
            return null;
        }

        IntPtr buffer = IntPtr.Zero;
        try
        {
            int bufferSize = 2048;
            buffer = Marshal.AllocHGlobal(bufferSize);
            int status = NtQueryInformationProcess(
                hProcess,
                ProcessCommandLineInformation,
                buffer,
                bufferSize,
                out int requiredLength);

            if (status != 0 && requiredLength > bufferSize && requiredLength <= 131072)
            {
                Marshal.FreeHGlobal(buffer);
                bufferSize = requiredLength + 64;
                buffer = Marshal.AllocHGlobal(bufferSize);
                status = NtQueryInformationProcess(
                    hProcess,
                    ProcessCommandLineInformation,
                    buffer,
                    bufferSize,
                    out _);
            }

            if (status != 0)
            {
                return null;
            }

            UnicodeString us = Marshal.PtrToStructure<UnicodeString>(buffer);
            if (us.Buffer == IntPtr.Zero || us.Length == 0)
            {
                return string.Empty;
            }

            return Marshal.PtrToStringUni(us.Buffer, us.Length / 2);
        }
        catch
        {
            return null;
        }
        finally
        {
            if (buffer != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(buffer);
            }
            CloseHandle(hProcess);
        }
    }

    private List<Process> FindRunningProcessesForRule(AppRouteRule rule)
    {
        var found = new Dictionary<int, Process>();

        if (rule.LaunchMode == AppLaunchMode.ManualProxy || string.IsNullOrWhiteSpace(rule.ExecutablePath))
        {
            return [];
        }

        string exeName = Path.GetFileNameWithoutExtension(rule.ExecutablePath.Trim().Trim('"'));

        // 1. Cocokkan proses dari PID yang pernah diluncurkan SplitConnect untuk rule ini
        List<TrackedProcessInfo> snapshot = GetTrackedSnapshot(rule.Id);
        foreach (TrackedProcessInfo tracked in snapshot)
        {
            try
            {
                Process proc = Process.GetProcessById(tracked.Pid);
                if (!proc.HasExited &&
                    string.Equals(proc.ProcessName, tracked.ProcessName, StringComparison.OrdinalIgnoreCase) &&
                    Math.Abs((proc.StartTime.ToUniversalTime() - tracked.StartTimeUtc).TotalSeconds) <= 3.0)
                {
                    found[proc.Id] = proc;
                }
                else
                {
                    proc.Dispose();
                }
            }
            catch
            {
                // Proses sudah keluar atau tidak dapat diakses
            }
        }

        // 2. Untuk browser berprofil terisolasi, pindai seluruh proses dengan nama exe sama
        //    yang argumen command line-nya memuat direktori profil portable milik rule ini
        AppLaunchSpec? spec = null;
        try
        {
            spec = PrepareLaunchSpec(rule, writeProfileFiles: false);
        }
        catch
        {
            // Abaikan jika rule tidak valid
        }

        if (!string.IsNullOrWhiteSpace(spec?.IsolatedProfileDirectory) && !string.IsNullOrWhiteSpace(exeName))
        {
            string normalizedProfile = Path.GetFullPath(spec.IsolatedProfileDirectory)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

            Process[] candidates;
            try
            {
                candidates = Process.GetProcessesByName(exeName);
            }
            catch
            {
                candidates = [];
            }

            foreach (Process proc in candidates)
            {
                if (found.ContainsKey(proc.Id))
                {
                    proc.Dispose();
                    continue;
                }

                try
                {
                    if (proc.HasExited)
                    {
                        proc.Dispose();
                        continue;
                    }

                    string? cmdLine = TryGetProcessCommandLine(proc.Id);
                    if (!string.IsNullOrWhiteSpace(cmdLine) &&
                        cmdLine.Contains(normalizedProfile, StringComparison.OrdinalIgnoreCase))
                    {
                        found[proc.Id] = proc;
                    }
                    else
                    {
                        proc.Dispose();
                    }
                }
                catch
                {
                    proc.Dispose();
                }
            }
        }

        else if (rule.LaunchMode == AppLaunchMode.FirefoxBrowser &&
                 !rule.UseIsolatedProfile &&
                 !string.IsNullOrWhiteSpace(exeName))
        {
            string normalizedIsolatedRoot = Path.GetFullPath(_paths.ProfilesDirectory)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string? resolvedMainProfile = FirefoxProfileManager.ResolveMainProfileDirectory(
                rule.ExecutablePath,
                rule.ProfileFolderName);
            string? normalizedMainProfile = string.IsNullOrWhiteSpace(resolvedMainProfile)
                ? null
                : Path.GetFullPath(resolvedMainProfile).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

            Process[] candidates;
            try
            {
                candidates = Process.GetProcessesByName(exeName);
            }
            catch
            {
                candidates = [];
            }

            foreach (Process proc in candidates)
            {
                if (found.ContainsKey(proc.Id))
                {
                    proc.Dispose();
                    continue;
                }

                try
                {
                    if (proc.HasExited)
                    {
                        proc.Dispose();
                        continue;
                    }

                    string? cmdLine = TryGetProcessCommandLine(proc.Id);
                    if (string.IsNullOrWhiteSpace(cmdLine))
                    {
                        proc.Dispose();
                        continue;
                    }

                    if (!IsMainFirefoxProcessCommandLine(cmdLine, normalizedIsolatedRoot, normalizedMainProfile))
                    {
                        proc.Dispose();
                        continue;
                    }

                    found[proc.Id] = proc;
                }
                catch
                {
                    proc.Dispose();
                }
            }
        }

        return found.Values.ToList();
    }

    internal static bool IsMainFirefoxProcessCommandLine(
        string? cmdLine,
        string normalizedIsolatedRoot,
        string? normalizedMainProfile)
    {
        if (string.IsNullOrWhiteSpace(cmdLine))
        {
            return false;
        }

        // Lewati proses child, profil terisolasi SplitConnect, dan dialog manajemen profil
        if (cmdLine.Contains("-contentproc", StringComparison.OrdinalIgnoreCase) ||
            cmdLine.Contains(normalizedIsolatedRoot, StringComparison.OrdinalIgnoreCase) ||
            cmdLine.Contains("-ProfileManager", StringComparison.OrdinalIgnoreCase) ||
            cmdLine.Contains("-CreateProfile", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // Jika dijalankan dengan --profile / -profile eksplisit, wajib cocok dengan profil utama
        if (Regex.IsMatch(cmdLine, @"(?:^|\s)--?profile(?:\s+|=)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
        {
            return normalizedMainProfile is not null &&
                   cmdLine.Contains(normalizedMainProfile, StringComparison.OrdinalIgnoreCase);
        }

        // Jika dijalankan dengan flag -P / -p, tolak kecuali secara eksplisit menargetkan default-release
        Match pMatch = Regex.Match(
            cmdLine,
            @"(?:^|\s)-[pP](?:\s+|=)(?:""([^""]*)""|(\S+))",
            RegexOptions.CultureInvariant);
        if (pMatch.Success)
        {
            string profileName = pMatch.Groups[1].Success
                ? pMatch.Groups[1].Value
                : pMatch.Groups[2].Value;
            return string.Equals(profileName, "default-release", StringComparison.OrdinalIgnoreCase);
        }

        if (Regex.IsMatch(cmdLine, @"(?:^|\s)-[pP](?:\s+|=|$)", RegexOptions.CultureInvariant))
        {
            return false;
        }

        return true;
    }

    private void RecordLaunchedProcess(string ruleId, Process proc)
    {
        try
        {
            var info = new TrackedProcessInfo(proc.Id, proc.ProcessName, proc.StartTime.ToUniversalTime());
            lock (_trackSync)
            {
                List<TrackedProcessInfo> list = _trackedByRule.GetOrAdd(ruleId, static _ => []);
                list.RemoveAll(t => t.Pid == info.Pid);
                list.Add(info);
                if (list.Count > 12)
                {
                    list.RemoveAt(0);
                }
            }
        }
        catch
        {
            // Proses bisa saja langsung keluar sangat cepat (launcher stub)
        }
    }

    private List<TrackedProcessInfo> GetTrackedSnapshot(string ruleId)
    {
        lock (_trackSync)
        {
            return _trackedByRule.TryGetValue(ruleId, out List<TrackedProcessInfo>? list)
                ? list.ToList()
                : [];
        }
    }

    private void ClearTrackedProcesses(string ruleId)
    {
        lock (_trackSync)
        {
            _trackedByRule.TryRemove(ruleId, out _);
        }
    }

    private static void DisposeProcesses(IEnumerable<Process> processes)
    {
        foreach (Process p in processes)
        {
            try
            {
                p.Dispose();
            }
            catch
            {
                // Abaikan error dispose
            }
        }
    }

    /// <summary>
    /// Menghasilkan isi file user.js Firefox untuk mengarahkan seluruh trafik + DNS lewat SOCKS5 lokal.
    /// </summary>
    public static string BuildFirefoxUserJs(AppRouteRule rule) =>
        FirefoxProfileManager.BuildIsolatedUserJs(rule);

    public static string SanitizeFolderName(string rawName, string fallbackId)
    {
        string candidate = string.IsNullOrWhiteSpace(rawName) ? fallbackId : rawName.Trim();
        char[] invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(candidate.Length);

        foreach (char c in candidate)
        {
            if (char.IsLetterOrDigit(c) || c is '-' or '_')
            {
                sb.Append(char.ToLowerInvariant(c));
            }
            else if (char.IsWhiteSpace(c))
            {
                sb.Append('-');
            }
            else if (!invalid.Contains(c))
            {
                sb.Append('_');
            }
        }

        string cleaned = sb.ToString().Trim('-', '_');
        return string.IsNullOrWhiteSpace(cleaned) ? $"profile-{fallbackId}" : cleaned;
    }

    private const int ProcessCommandLineInformation = 60;
    private const uint ProcessQueryLimitedInformation = 0x1000;

    [StructLayout(LayoutKind.Sequential)]
    private struct UnicodeString
    {
        public ushort Length;
        public ushort MaximumLength;
        public IntPtr Buffer;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, int dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(
        IntPtr processHandle,
        int processInformationClass,
        IntPtr processInformation,
        int processInformationLength,
        out int returnLength);
}
