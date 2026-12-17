using System.Diagnostics;
using System.Text;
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
    public IReadOnlyDictionary<string, string> EnvironmentVariables { get; init; } =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// Menyiapkan profil terisolasi (Chromium / Firefox user.js) serta meluncurkan aplikasi target
/// dengan rute proxy lokal SplitConnect.
/// </summary>
public sealed class AppLauncherService
{
    private readonly PortablePaths _paths;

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
                // Firefox selalu membutuhkan folder profil agar user.js proxy terisolasi aman tanpa mengubah profil bawaan OS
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
                    File.WriteAllText(userJsPath, BuildFirefoxUserJs(rule), Encoding.UTF8);
                }

                args.Add("-no-remote");
                args.Add($"-profile \"{profileDir}\"");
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
            EnvironmentVariables = envVars
        };
    }

    /// <summary>
    /// Meluncurkan proses aplikasi target berdasarkan rule yang diberikan.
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

            return (true, proc.Id, $"Launched {Path.GetFileName(spec.FileName)} (PID {proc.Id}) via 127.0.0.1:{rule.LocalPort}");
        }
        catch (Exception ex)
        {
            return (false, null, $"Launch error: {ex.Message}");
        }
    }

    /// <summary>
    /// Menghasilkan isi file user.js Firefox untuk mengarahkan seluruh trafik + DNS lewat SOCKS5 lokal.
    /// </summary>
    public static string BuildFirefoxUserJs(AppRouteRule rule)
    {
        string remoteDns = rule.UseBoundDns ? "true" : "false";
        var sb = new StringBuilder();
        sb.AppendLine("// Auto-generated by SplitConnect — Portable Isolated Proxy Profile");
        sb.AppendLine($"// Rule: {rule.Name} (Port {rule.LocalPort})");
        sb.AppendLine("user_pref(\"network.proxy.type\", 1);");
        sb.AppendLine("user_pref(\"network.proxy.socks\", \"127.0.0.1\");");
        sb.AppendLine($"user_pref(\"network.proxy.socks_port\", {rule.LocalPort});");
        sb.AppendLine("user_pref(\"network.proxy.socks_version\", 5);");
        sb.AppendLine($"user_pref(\"network.proxy.socks_remote_dns\", {remoteDns});");
        sb.AppendLine("user_pref(\"network.proxy.no_proxies_on\", \"localhost, 127.0.0.1\");");
        sb.AppendLine("user_pref(\"network.trr.mode\", 5);"); // Matikan DoH internal agar tidak mem-bypass bound DNS
        return sb.ToString();
    }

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
}
