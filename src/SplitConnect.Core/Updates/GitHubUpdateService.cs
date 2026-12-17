using System.Diagnostics;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SplitConnect.Core.Models;
using SplitConnect.Core.Storage;

namespace SplitConnect.Core.Updates;

/// <summary>
/// Layanan pemeriksa pembaruan GitHub Releases + verifikasi SHA-256 + replace-and-restart portable
/// yang menjaga folder data/ tetap utuh tanpa terhapus.
/// </summary>
public sealed class GitHubUpdateService
{
    public const string RepoOwner = "aozora-kenzu";
    public const string RepoName = "SplitConnect";

    private static string LatestReleaseApiUrl =>
        $"https://api.github.com/repos/{RepoOwner}/{RepoName}/releases/latest";

    private readonly PortablePaths _paths;
    private readonly HttpClient _httpClient;

    public GitHubUpdateService(PortablePaths paths, HttpClient? httpClient = null)
    {
        _paths = paths;
        _httpClient = httpClient ?? CreateDefaultHttpClient();
    }

    public async Task<UpdateCheckResult> CheckForUpdatesAsync(string currentVersion, CancellationToken ct = default)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, LatestReleaseApiUrl);
            using HttpResponseMessage resp = await _httpClient.SendAsync(req, ct).ConfigureAwait(false);

            if ((int)resp.StatusCode == 404)
            {
                return new UpdateCheckResult
                {
                    CurrentVersion = currentVersion,
                    LatestVersion = currentVersion,
                    IsUpdateAvailable = false,
                    ErrorMessage = "No published GitHub release found yet."
                };
            }

            resp.EnsureSuccessStatusCode();
            string json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            return ParseReleaseJson(json, currentVersion);
        }
        catch (Exception ex)
        {
            return new UpdateCheckResult
            {
                CurrentVersion = currentVersion,
                LatestVersion = currentVersion,
                IsUpdateAvailable = false,
                ErrorMessage = ex.Message
            };
        }
    }

    /// <summary>
    /// Mem-parsing respons JSON GitHub Releases API menjadi UpdateCheckResult (mudah diuji unit test).
    /// </summary>
    public static UpdateCheckResult ParseReleaseJson(string json, string currentVersion)
    {
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement root = doc.RootElement;

        string tagName = root.TryGetProperty("tag_name", out JsonElement tagEl) ? tagEl.GetString() ?? string.Empty : string.Empty;
        string latestVer = NormalizeVersion(tagName);
        string releaseName = root.TryGetProperty("name", out JsonElement nameEl) ? nameEl.GetString() ?? tagName : tagName;
        string body = root.TryGetProperty("body", out JsonElement bodyEl) ? bodyEl.GetString() ?? string.Empty : string.Empty;
        string htmlUrl = root.TryGetProperty("html_url", out JsonElement urlEl) ? urlEl.GetString() ?? string.Empty : string.Empty;

        DateTimeOffset? publishedAt = null;
        if (root.TryGetProperty("published_at", out JsonElement pubEl) &&
            DateTimeOffset.TryParse(pubEl.GetString(), out DateTimeOffset parsedDate))
        {
            publishedAt = parsedDate;
        }

        string exeUrl = string.Empty;
        string shaUrl = string.Empty;

        if (root.TryGetProperty("assets", out JsonElement assetsEl) && assetsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement asset in assetsEl.EnumerateArray())
            {
                string assetName = asset.TryGetProperty("name", out JsonElement aName) ? aName.GetString() ?? string.Empty : string.Empty;
                string downloadUrl = asset.TryGetProperty("browser_download_url", out JsonElement aUrl) ? aUrl.GetString() ?? string.Empty : string.Empty;

                if (assetName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    exeUrl = downloadUrl;
                }
                else if (assetName.EndsWith(".exe.sha256", StringComparison.OrdinalIgnoreCase))
                {
                    shaUrl = downloadUrl;
                }
            }
        }

        bool isNewer = IsNewerVersion(currentVersion, latestVer);

        return new UpdateCheckResult
        {
            CurrentVersion = NormalizeVersion(currentVersion),
            LatestVersion = latestVer,
            IsUpdateAvailable = isNewer,
            ReleaseName = releaseName,
            ReleaseNotes = body,
            ReleasePageUrl = htmlUrl,
            ExeDownloadUrl = exeUrl,
            Sha256DownloadUrl = shaUrl,
            PublishedAt = publishedAt
        };
    }

    /// <summary>
    /// Mengunduh file .exe terbaru ke data/updates/, memverifikasi SHA-256 (jika tersedia),
    /// dan menjalankan skrip pengganti eksternal yang aman saat proses lama keluar.
    /// </summary>
    public async Task<(bool Success, string Message)> DownloadAndStageUpdateAsync(
        UpdateCheckResult update,
        string currentExePath,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(update.ExeDownloadUrl))
        {
            return (false, "Release does not contain a portable .exe asset.");
        }

        _paths.EnsureDirectoriesExist();
        string stagedExe = Path.Combine(_paths.UpdatesDirectory, $"SplitConnect-v{update.LatestVersion}.exe.new");

        try
        {
            using HttpResponseMessage resp = await _httpClient.GetAsync(
                update.ExeDownloadUrl,
                HttpCompletionOption.ResponseHeadersRead,
                ct).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();

            long? totalBytes = resp.Content.Headers.ContentLength;
            await using Stream src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using (var dst = new FileStream(stagedExe, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                byte[] buf = new byte[81920];
                long downloaded = 0;
                int read;
                while ((read = await src.ReadAsync(buf, ct).ConfigureAwait(false)) > 0)
                {
                    await dst.WriteAsync(buf.AsMemory(0, read), ct).ConfigureAwait(false);
                    downloaded += read;
                    if (totalBytes is > 0)
                    {
                        progress?.Report(Math.Clamp((double)downloaded / totalBytes.Value, 0.0, 1.0));
                    }
                }
            }

            // Verifikasi SHA-256 jika asset .exe.sha256 tersedia
            if (!string.IsNullOrWhiteSpace(update.Sha256DownloadUrl))
            {
                string shaContent = await _httpClient.GetStringAsync(update.Sha256DownloadUrl, ct).ConfigureAwait(false);
                string expectedHash = ExtractSha256Token(shaContent);
                string actualHash = ComputeFileSha256(stagedExe);

                if (string.IsNullOrWhiteSpace(expectedHash) ||
                    !string.Equals(expectedHash, actualHash, StringComparison.OrdinalIgnoreCase))
                {
                    File.Delete(stagedExe);
                    return (false, $"SHA-256 verification failed. Expected {expectedHash}, got {actualHash}.");
                }
            }

            string scriptPath = Path.Combine(_paths.UpdatesDirectory, "apply-update.cmd");
            int currentPid = Environment.ProcessId;
            string scriptContent = BuildUpdateHelperScript(currentPid, stagedExe, currentExePath);
            File.WriteAllText(scriptPath, scriptContent, Encoding.ASCII);

            var psi = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c \"{scriptPath}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden
            };
            Process.Start(psi);

            return (true, $"Update v{update.LatestVersion} verified and staged. Restarting...");
        }
        catch (Exception ex)
        {
            try
            {
                if (File.Exists(stagedExe))
                {
                    File.Delete(stagedExe);
                }
            }
            catch
            {
                // Abaikan gagal hapus file sementara
            }
            return (false, $"Update failed: {ex.Message}");
        }
    }

    public static string BuildUpdateHelperScript(int currentPid, string stagedExePath, string targetExePath)
    {
        string backupPath = targetExePath + ".bak";
        var sb = new StringBuilder();
        sb.Append("@echo off\r\n");
        sb.Append("setlocal\r\n");
        sb.Append($"set \"PID={currentPid}\"\r\n");
        sb.Append($"set \"SRC={stagedExePath}\"\r\n");
        sb.Append($"set \"DST={targetExePath}\"\r\n");
        sb.Append($"set \"BAK={backupPath}\"\r\n");
        sb.Append(":waitloop\r\n");
        sb.Append("tasklist /FI \"PID eq %PID%\" 2>nul | find \"%PID%\" >nul\r\n");
        sb.Append("if not errorlevel 1 (\r\n");
        sb.Append("  timeout /t 1 /nobreak >nul\r\n");
        sb.Append("  goto waitloop\r\n");
        sb.Append(")\r\n");
        sb.Append("timeout /t 1 /nobreak >nul\r\n");
        sb.Append("if exist \"%DST%\" move /Y \"%DST%\" \"%BAK%\" >nul 2>&1\r\n");
        sb.Append("move /Y \"%SRC%\" \"%DST%\" >nul 2>&1\r\n");
        sb.Append("if errorlevel 1 (\r\n");
        sb.Append("  if exist \"%BAK%\" move /Y \"%BAK%\" \"%DST%\" >nul 2>&1\r\n");
        sb.Append("  exit /b 1\r\n");
        sb.Append(")\r\n");
        sb.Append("if exist \"%BAK%\" del /F /Q \"%BAK%\" >nul 2>&1\r\n");
        sb.Append("start \"\" \"%DST%\"\r\n");
        sb.Append("del /F /Q \"%~f0\" >nul 2>&1\r\n");
        return sb.ToString();
    }

    public static string NormalizeVersion(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return "0.0.0";
        }
        string v = raw.Trim();
        if (v.StartsWith('v') || v.StartsWith('V'))
        {
            v = v[1..];
        }
        int dash = v.IndexOf('-');
        if (dash >= 0)
        {
            v = v[..dash];
        }
        return v;
    }

    public static bool IsNewerVersion(string currentVersion, string candidateVersion)
    {
        string c = NormalizeVersion(currentVersion);
        string l = NormalizeVersion(candidateVersion);
        if (Version.TryParse(c, out Version? vCurrent) && Version.TryParse(l, out Version? vLatest))
        {
            return vLatest > vCurrent;
        }
        return false;
    }

    public static string ExtractSha256Token(string shaFileContent)
    {
        if (string.IsNullOrWhiteSpace(shaFileContent))
        {
            return string.Empty;
        }
        string[] parts = shaFileContent.Trim().Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        return parts.FirstOrDefault(p => p.Length == 64 && p.All(Uri.IsHexDigit)) ?? string.Empty;
    }

    public static string ComputeFileSha256(string filePath)
    {
        using FileStream fs = File.OpenRead(filePath);
        byte[] hash = SHA256.HashData(fs);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static HttpClient CreateDefaultHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("SplitConnect", "1.0.0"));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return client;
    }
}
