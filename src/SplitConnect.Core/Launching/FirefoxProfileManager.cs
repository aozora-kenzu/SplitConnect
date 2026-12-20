using System.Text;
using SplitConnect.Core.Models;

namespace SplitConnect.Core.Launching;

/// <summary>
/// Mendeteksi profil utama Firefox (default-release) dan mengelola blok konfigurasi proxy
/// crash-safe (PAC) pada user.js/prefs.js tanpa mengganggu preferensi pribadi user.
/// </summary>
public static class FirefoxProfileManager
{
    public const string ManagedStartMarker = "// >>> SPLITCONNECT-MANAGED-START >>>";
    public const string ManagedEndMarker = "// <<< SPLITCONNECT-MANAGED-END <<<";
    public const string PacPath = "/splitconnect.pac";

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static readonly string[] ManagedPrefNames =
    [
        "network.proxy.type",
        "network.proxy.autoconfig_url",
        "network.proxy.socks_remote_dns",
        "network.trr.mode",
        "media.peerconnection.ice.proxy_only_if_behind_proxy",
        "network.http.http3.enabled"
    ];

    /// <summary>
    /// Menemukan direktori profil utama browser berbasis Gecko (Firefox, LibreWolf, Waterfox, Floorp, Zen).
    /// Jika customProfilePath adalah path absolut yang ada, path tersebut langsung digunakan.
    /// </summary>
    public static string? ResolveMainProfileDirectory(string executablePath, string? customProfilePath = null)
    {
        if (!string.IsNullOrWhiteSpace(customProfilePath))
        {
            string trimmedCustom = customProfilePath.Trim().Trim('"');
            if (Path.IsPathRooted(trimmedCustom) && Directory.Exists(trimmedCustom))
            {
                return Path.GetFullPath(trimmedCustom);
            }
        }

        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (string.IsNullOrWhiteSpace(appData))
        {
            return null;
        }

        string exeFileName = string.IsNullOrWhiteSpace(executablePath)
            ? string.Empty
            : Path.GetFileName(executablePath.Trim().Trim('"')).ToLowerInvariant();

        string dataRoot = exeFileName switch
        {
            "firefox.exe" => Path.Combine(appData, "Mozilla", "Firefox"),
            "librewolf.exe" => Path.Combine(appData, "librewolf"),
            "waterfox.exe" => Path.Combine(appData, "Waterfox"),
            "floorp.exe" => Path.Combine(appData, "Floorp"),
            "zen.exe" => Path.Combine(appData, "zen"),
            _ => Path.Combine(appData, "Mozilla", "Firefox")
        };

        return ResolveDefaultProfileFromDirectory(dataRoot);
    }

    /// <summary>
    /// Menyelesaikan direktori profil default dari folder root data Firefox (memuat installs.ini / profiles.ini).
    /// </summary>
    public static string? ResolveDefaultProfileFromDirectory(string firefoxDataRoot)
    {
        if (string.IsNullOrWhiteSpace(firefoxDataRoot) || !Directory.Exists(firefoxDataRoot))
        {
            return null;
        }

        string fullRoot = Path.GetFullPath(firefoxDataRoot);

        // Prioritas 1: installs.ini (Firefox modern menyimpan profil aktif di sini, bukan di Default=1 legacy)
        string installsIniPath = Path.Combine(fullRoot, "installs.ini");
        if (File.Exists(installsIniPath))
        {
            string? fromInstalls = PickBestInstallDefault(ParseIni(installsIniPath), fullRoot, requireInstallPrefix: false);
            if (fromInstalls is not null)
            {
                return fromInstalls;
            }
        }

        // Prioritas 2: profiles.ini bagian [Install*]
        string profilesIniPath = Path.Combine(fullRoot, "profiles.ini");
        Dictionary<string, Dictionary<string, string>>? profilesIni = null;
        if (File.Exists(profilesIniPath))
        {
            profilesIni = ParseIni(profilesIniPath);
            string? fromInstallSections = PickBestInstallDefault(profilesIni, fullRoot, requireInstallPrefix: true);
            if (fromInstallSections is not null)
            {
                return fromInstallSections;
            }

            // Prioritas 3: profiles.ini bagian [Profile*]
            var profileCandidates = new List<(string DirPath, bool IsDefaultRelease, bool IsDefaultFlag, DateTime LastWriteUtc)>();
            foreach (var (sectionName, entries) in profilesIni)
            {
                if (!sectionName.StartsWith("Profile", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (!entries.TryGetValue("Path", out string? rawPath) || string.IsNullOrWhiteSpace(rawPath))
                {
                    continue;
                }

                bool isRelative = !entries.TryGetValue("IsRelative", out string? relVal) ||
                    string.Equals(relVal.Trim(), "1", StringComparison.Ordinal);

                string candidatePath = ResolveProfilePath(fullRoot, rawPath, isRelative);
                if (!Directory.Exists(candidatePath))
                {
                    continue;
                }

                bool isDefaultRelease = entries.TryGetValue("Name", out string? nameVal) &&
                    string.Equals(nameVal.Trim(), "default-release", StringComparison.OrdinalIgnoreCase);
                bool isDefaultFlag = entries.TryGetValue("Default", out string? defVal) &&
                    string.Equals(defVal.Trim(), "1", StringComparison.Ordinal);

                profileCandidates.Add((candidatePath, isDefaultRelease, isDefaultFlag, GetProfileLastWriteUtc(candidatePath)));
            }

            if (profileCandidates.Count > 0)
            {
                return profileCandidates
                    .OrderByDescending(c => c.IsDefaultRelease)
                    .ThenByDescending(c => c.IsDefaultFlag)
                    .ThenByDescending(c => c.LastWriteUtc)
                    .First()
                    .DirPath;
            }
        }

        // Prioritas 4: Fallback pindai folder Profiles/
        string profilesSubDir = Path.Combine(fullRoot, "Profiles");
        if (Directory.Exists(profilesSubDir))
        {
            string[] allDirs = Directory.GetDirectories(profilesSubDir);
            string[] releaseDirs = allDirs
                .Where(d => Path.GetFileName(d).EndsWith(".default-release", StringComparison.OrdinalIgnoreCase))
                .ToArray();
            if (releaseDirs.Length > 0)
            {
                return releaseDirs
                    .OrderByDescending(GetProfileLastWriteUtc)
                    .First();
            }

            string[] defaultDirs = allDirs
                .Where(d => Path.GetFileName(d).Contains(".default", StringComparison.OrdinalIgnoreCase))
                .ToArray();
            if (defaultDirs.Length > 0)
            {
                return defaultDirs
                    .OrderByDescending(GetProfileLastWriteUtc)
                    .First();
            }
        }

        return null;
    }

    /// <summary>
    /// Menghasilkan isi file user.js untuk profil terisolasi SplitConnect (SOCKS5 manual + anti-leak).
    /// </summary>
    public static string BuildIsolatedUserJs(AppRouteRule rule)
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
        sb.AppendLine("user_pref(\"network.trr.mode\", 5);");
        sb.AppendLine("user_pref(\"media.peerconnection.ice.proxy_only_if_behind_proxy\", true);");
        sb.AppendLine("user_pref(\"network.http.http3.enabled\", false);");
        return sb.ToString();
    }

    /// <summary>
    /// Menghasilkan blok konfigurasi user.js terkelola untuk profil utama Firefox menggunakan PAC lokal
    /// sehingga Firefox tetap aman fallback ke DIRECT apabila SplitConnect ditutup/crash.
    /// </summary>
    public static string BuildMainProfileManagedBlock(AppRouteRule rule)
    {
        string remoteDns = rule.UseBoundDns ? "true" : "false";
        var sb = new StringBuilder();
        sb.AppendLine(ManagedStartMarker);
        sb.AppendLine("// Auto-generated by SplitConnect — Firefox Main Profile Routing (Startup-Safe Local PAC)");
        sb.AppendLine($"// Rule: {rule.Name} (Port {rule.LocalPort})");
        sb.AppendLine("user_pref(\"network.proxy.type\", 2);");
        sb.AppendLine($"user_pref(\"network.proxy.autoconfig_url\", \"http://127.0.0.1:{rule.LocalPort}{PacPath}\");");
        sb.AppendLine($"user_pref(\"network.proxy.socks_remote_dns\", {remoteDns});");
        sb.AppendLine("user_pref(\"network.trr.mode\", 5);");
        sb.AppendLine("user_pref(\"media.peerconnection.ice.proxy_only_if_behind_proxy\", true);");
        sb.AppendLine("user_pref(\"network.http.http3.enabled\", false);");
        sb.Append(ManagedEndMarker);
        return sb.ToString();
    }

    /// <summary>
    /// Menyisipkan atau memperbarui blok SplitConnect di user.js profil Firefox secara atomik
    /// sambil mempertahankan seluruh preferensi milik user di luar marker.
    /// </summary>
    public static void ApplyManagedUserJs(string profileDir, string managedBlock)
    {
        Directory.CreateDirectory(profileDir);
        string userJsPath = Path.Combine(profileDir, "user.js");

        string existing = File.Exists(userJsPath) ? File.ReadAllText(userJsPath, Utf8NoBom) : string.Empty;
        string stripped = StripManagedBlock(existing).TrimEnd();

        string finalContent = string.IsNullOrEmpty(stripped)
            ? managedBlock.TrimEnd() + Environment.NewLine
            : stripped + Environment.NewLine + Environment.NewLine + managedBlock.TrimEnd() + Environment.NewLine;

        WriteTextAtomic(userJsPath, finalContent);
    }

    /// <summary>
    /// Menghapus blok SplitConnect dari user.js. Jika file menjadi kosong, user.js dihapus.
    /// </summary>
    public static bool RemoveManagedUserJs(string profileDir)
    {
        if (string.IsNullOrWhiteSpace(profileDir))
        {
            return false;
        }

        string userJsPath = Path.Combine(profileDir, "user.js");
        if (!File.Exists(userJsPath))
        {
            return false;
        }

        string existing = File.ReadAllText(userJsPath, Utf8NoBom);
        if (!existing.Contains(ManagedStartMarker, StringComparison.Ordinal))
        {
            return false;
        }

        string stripped = StripManagedBlock(existing).Trim();
        if (string.IsNullOrWhiteSpace(stripped))
        {
            File.Delete(userJsPath);
        }
        else
        {
            WriteTextAtomic(userJsPath, stripped + Environment.NewLine);
        }

        return true;
    }

    /// <summary>
    /// Membersihkan preferensi proxy SplitConnect yang sudah tersimpan Firefox di prefs.js.
    /// HANYA panggil saat Firefox sedang TIDAK berjalan, dan hanya jika prefs.js memuat URL PAC SplitConnect.
    /// </summary>
    public static bool CleanupPrefsJsIfManaged(string profileDir, int? localPort = null)
    {
        if (string.IsNullOrWhiteSpace(profileDir))
        {
            return false;
        }

        string prefsJsPath = Path.Combine(profileDir, "prefs.js");
        if (!File.Exists(prefsJsPath))
        {
            return false;
        }

        string content = File.ReadAllText(prefsJsPath, Utf8NoBom);
        string markerNeedle = localPort.HasValue
            ? $"127.0.0.1:{localPort.Value}{PacPath}"
            : PacPath;

        if (!content.Contains(markerNeedle, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string newline = content.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        string[] lines = content.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var kept = new List<string>(lines.Length);
        bool removedAny = false;

        foreach (string line in lines)
        {
            if (IsManagedPrefLine(line))
            {
                removedAny = true;
                continue;
            }
            kept.Add(line);
        }

        if (!removedAny)
        {
            return false;
        }

        WriteTextAtomic(prefsJsPath, string.Join(newline, kept));
        return true;
    }

    private static bool IsManagedPrefLine(string line)
    {
        string trimmed = line.TrimStart();
        foreach (string prefName in ManagedPrefNames)
        {
            if (trimmed.StartsWith($"user_pref(\"{prefName}\",", StringComparison.Ordinal))
            {
                return true;
            }
        }
        return false;
    }

    private static string StripManagedBlock(string content)
    {
        if (string.IsNullOrEmpty(content))
        {
            return string.Empty;
        }

        string result = content;
        while (true)
        {
            int startIdx = result.IndexOf(ManagedStartMarker, StringComparison.Ordinal);
            if (startIdx < 0)
            {
                break;
            }

            int endIdx = result.IndexOf(ManagedEndMarker, startIdx, StringComparison.Ordinal);
            if (endIdx < 0)
            {
                result = result[..startIdx];
                break;
            }

            int afterEnd = endIdx + ManagedEndMarker.Length;
            while (afterEnd < result.Length && (result[afterEnd] == '\r' || result[afterEnd] == '\n'))
            {
                afterEnd++;
            }

            result = result[..startIdx] + result[afterEnd..];
        }

        return result;
    }

    private static string? PickBestInstallDefault(
        Dictionary<string, Dictionary<string, string>> ini,
        string fullRoot,
        bool requireInstallPrefix)
    {
        var candidates = new List<(string DirPath, bool IsLocked, DateTime LastWriteUtc)>();

        foreach (var (sectionName, entries) in ini)
        {
            if (requireInstallPrefix && !sectionName.StartsWith("Install", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!entries.TryGetValue("Default", out string? defaultPath) || string.IsNullOrWhiteSpace(defaultPath))
            {
                continue;
            }

            string resolved = ResolveProfilePath(fullRoot, defaultPath, isRelative: !Path.IsPathRooted(defaultPath.Trim()));
            if (!Directory.Exists(resolved))
            {
                continue;
            }

            bool isLocked = entries.TryGetValue("Locked", out string? lockedVal) &&
                string.Equals(lockedVal.Trim(), "1", StringComparison.Ordinal);

            candidates.Add((resolved, isLocked, GetProfileLastWriteUtc(resolved)));
        }

        if (candidates.Count == 0)
        {
            return null;
        }

        return candidates
            .OrderByDescending(c => c.IsLocked)
            .ThenByDescending(c => c.LastWriteUtc)
            .First()
            .DirPath;
    }

    private static string ResolveProfilePath(string fullRoot, string rawPath, bool isRelative)
    {
        string normalized = rawPath.Trim().Trim('"').Replace('/', Path.DirectorySeparatorChar);
        if (!isRelative || Path.IsPathRooted(normalized))
        {
            return Path.GetFullPath(normalized);
        }
        return Path.GetFullPath(Path.Combine(fullRoot, normalized));
    }

    private static DateTime GetProfileLastWriteUtc(string profileDir)
    {
        DateTime best = DateTime.MinValue;
        foreach (string probe in new[] { "prefs.js", "places.sqlite" })
        {
            string full = Path.Combine(profileDir, probe);
            if (File.Exists(full))
            {
                DateTime ts = File.GetLastWriteTimeUtc(full);
                if (ts > best)
                {
                    best = ts;
                }
            }
        }
        return best;
    }

    private static Dictionary<string, Dictionary<string, string>> ParseIni(string filePath)
    {
        var sections = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, string>? current = null;

        foreach (string rawLine in File.ReadAllLines(filePath))
        {
            string line = rawLine.Trim();
            if (string.IsNullOrEmpty(line) || line.StartsWith(';') || line.StartsWith('#'))
            {
                continue;
            }

            if (line.StartsWith('[') && line.EndsWith(']') && line.Length > 2)
            {
                string sectionName = line[1..^1].Trim();
                if (!sections.TryGetValue(sectionName, out current))
                {
                    current = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    sections[sectionName] = current;
                }
                continue;
            }

            if (current is null)
            {
                continue;
            }

            int eq = line.IndexOf('=');
            if (eq > 0)
            {
                string key = line[..eq].Trim();
                string value = line[(eq + 1)..].Trim();
                current[key] = value;
            }
        }

        return sections;
    }

    private static void WriteTextAtomic(string targetPath, string content)
    {
        string tempPath = targetPath + ".splitconnect.tmp";
        File.WriteAllText(tempPath, content, Utf8NoBom);
        File.Move(tempPath, targetPath, overwrite: true);
    }
}
