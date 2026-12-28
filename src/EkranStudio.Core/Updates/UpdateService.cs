using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using EkranStudio.Core.Models;
using EkranStudio.Core.Utils;

namespace EkranStudio.Core.Updates;

public sealed record UpdateInfo(
    string CurrentVersion,
    string LatestVersion,
    string TagName,
    string DownloadUrl,
    string AssetName,
    string? ExpectedSha256,
    string? ChecksumUrl,
    string ReleasePageUrl,
    string ReleaseNotes,
    long AssetSizeBytes,
    bool UsedFallback,
    bool IsUpdateAvailable);

public sealed record UpdateCheckResult(
    bool Success,
    UpdateInfo? Update,
    string? ErrorMessage = null,
    bool UsedFallback = false);

public sealed record UpdateDownloadProgress(
    long BytesDownloaded,
    long TotalBytes,
    int Percent);

public sealed record UpdateDownloadResult(
    bool Success,
    string? LocalFilePath = null,
    string? ActualSha256 = null,
    string? ErrorMessage = null);

/// <summary>
/// Checks GitHub Releases for EkranStudio updates with automatic rate-limit (403/429) fallback
/// to the web <c>/releases/latest</c> redirect + <c>HEAD</c> check, and enforces SHA-256 verification
/// before launching the silent installer.
/// </summary>
public sealed class UpdateService : IDisposable
{
    public const string RepoOwner = "artemii258";
    public const string RepoName = "EkranStudio";
    public const string ApiLatestReleaseUrl = $"https://api.github.com/repos/{RepoOwner}/{RepoName}/releases/latest";
    public const string WebLatestReleaseUrl = $"https://github.com/{RepoOwner}/{RepoName}/releases/latest";
    public const string StableInstallerAssetName = "EkranStudio-Setup.exe";
    public const string ChecksumsAssetName = "SHA256SUMS.txt";

    private readonly AppLogger? _logger;
    private readonly HttpClient _http;
    private readonly HttpClient _noRedirectHttp;
    private readonly TimeSpan _apiTimeout;
    private readonly bool _ownsHandlers;

    public UpdateService(
        AppLogger? logger = null,
        HttpMessageHandler? httpHandlerOverride = null,
        HttpMessageHandler? noRedirectHandlerOverride = null,
        TimeSpan? apiTimeoutOverride = null)
    {
        _logger = logger;
        _apiTimeout = apiTimeoutOverride ?? TimeSpan.FromSeconds(8);
        string ua = $"EkranStudio/{GetCurrentAppVersion()}";

        if (httpHandlerOverride is not null)
        {
            _http = new HttpClient(httpHandlerOverride, disposeHandler: false) { Timeout = TimeSpan.FromMinutes(10) };
            _noRedirectHttp = new HttpClient(noRedirectHandlerOverride ?? httpHandlerOverride, disposeHandler: false) { Timeout = TimeSpan.FromSeconds(12) };
            _ownsHandlers = false;
        }
        else
        {
            _http = new HttpClient(new SocketsHttpHandler
            {
                AllowAutoRedirect = true,
                ConnectTimeout = TimeSpan.FromSeconds(6),
                PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            }) { Timeout = TimeSpan.FromMinutes(10) };
            _noRedirectHttp = new HttpClient(new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                ConnectTimeout = TimeSpan.FromSeconds(6),
                PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            }) { Timeout = TimeSpan.FromSeconds(12) };
            _ownsHandlers = true;
        }

        _http.DefaultRequestHeaders.UserAgent.ParseAdd(ua);
        _noRedirectHttp.DefaultRequestHeaders.UserAgent.ParseAdd(ua);
    }

    public static string GetCurrentAppVersion()
    {
        var ver = Assembly.GetEntryAssembly()?.GetName().Version
                  ?? typeof(UpdateService).Assembly.GetName().Version;
        if (ver is null) return "1.0.0";
        return $"{ver.Major}.{ver.Minor}.{Math.Max(0, ver.Build)}";
    }

    public static string CleanVersion(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "0.0.0";
        return raw.Trim().TrimStart('v', 'V');
    }

    public static bool IsNewerVersion(string candidate, string current)
    {
        if (!TryParseVersion(candidate, out var candVer) || !TryParseVersion(current, out var currVer))
        {
            return false;
        }
        return candVer > currVer;
    }

    private static bool TryParseVersion(string raw, out Version version)
    {
        string cleaned = CleanVersion(raw);
        int dashIdx = cleaned.IndexOfAny(['-', '+']);
        if (dashIdx >= 0) cleaned = cleaned[..dashIdx];
        if (cleaned.Split('.').Length == 2) cleaned += ".0";
        if (Version.TryParse(cleaned, out var parsed) && parsed is not null)
        {
            version = new Version(parsed.Major, parsed.Minor, Math.Max(0, parsed.Build), Math.Max(0, parsed.Revision));
            return true;
        }
        version = new Version(0, 0, 0, 0);
        return false;
    }

    public static string? ParseSha256FromChecksums(string content, string targetFileName)
    {
        if (string.IsNullOrWhiteSpace(content) || string.IsNullOrWhiteSpace(targetFileName))
            return null;

        foreach (var rawLine in content.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            string line = rawLine.Trim();
            if (line.Length < 66 || line.StartsWith('#')) continue;

            // Standard sha256sum format: "<64-hex>  filename" or "<64-hex> *filename"
            int sep = line.IndexOfAny([' ', '\t']);
            if (sep != 64) continue;

            string hash = line[..64];
            if (!IsHex64(hash)) continue;

            string filePart = line[sep..].TrimStart(' ', '\t', '*').Trim();
            string baseName = Path.GetFileName(filePart);
            if (string.Equals(baseName, targetFileName, StringComparison.OrdinalIgnoreCase))
            {
                return hash.ToLowerInvariant();
            }
        }
        return null;
    }

    private static bool IsHex64(string? value)
    {
        if (value is null || value.Length != 64) return false;
        foreach (char c in value)
        {
            bool ok = c is (>= '0' and <= '9') or (>= 'a' and <= 'f') or (>= 'A' and <= 'F');
            if (!ok) return false;
        }
        return true;
    }

    public async Task<UpdateCheckResult> CheckForUpdateAsync(string? currentVersionOverride = null, CancellationToken ct = default)
    {
        string currentVersion = CleanVersion(currentVersionOverride ?? GetCurrentAppVersion());

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, ApiLatestReleaseUrl);
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));

            using var apiCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            apiCts.CancelAfter(_apiTimeout);
            using var resp = await _http.SendAsync(req, apiCts.Token);

            // Shared office IP / VPN rate limit or transient GitHub API outage -> seamlessly switch to redirect + HEAD fallback!
            if (resp.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests || (int)resp.StatusCode >= 500)
            {
                _logger?.Warn("Update", $"GitHub API returned {(int)resp.StatusCode}; switching to redirect+HEAD fallback.");
                return await CheckViaRedirectFallbackAsync(currentVersion, ct);
            }

            if (resp.StatusCode == HttpStatusCode.NotFound)
            {
                // Repo exists but has no published releases yet
                return new UpdateCheckResult(Success: true, Update: null);
            }

            if (!resp.IsSuccessStatusCode)
            {
                return new UpdateCheckResult(
                    Success: false,
                    Update: null,
                    ErrorMessage: $"Ошибка проверки обновлений (HTTP {(int)resp.StatusCode}).");
            }

            string json = await resp.Content.ReadAsStringAsync(apiCts.Token);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            string tagName = root.TryGetProperty("tag_name", out var tProp) ? tProp.GetString() ?? string.Empty : string.Empty;
            string latestVersion = CleanVersion(tagName);
            string releasePageUrl = root.TryGetProperty("html_url", out var hProp) ? hProp.GetString() ?? WebLatestReleaseUrl : WebLatestReleaseUrl;
            string notes = root.TryGetProperty("body", out var bProp) ? bProp.GetString() ?? string.Empty : string.Empty;

            if (string.IsNullOrEmpty(tagName))
            {
                return new UpdateCheckResult(Success: true, Update: null);
            }

            string? installerUrl = null;
            string? installerName = null;
            string? apiDigestSha = null;
            string? checksumUrl = null;
            long assetSize = 0;

            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assets.EnumerateArray())
                {
                    string name = asset.TryGetProperty("name", out var nProp) ? nProp.GetString() ?? string.Empty : string.Empty;
                    string url = asset.TryGetProperty("browser_download_url", out var uProp) ? uProp.GetString() ?? string.Empty : string.Empty;
                    long size = asset.TryGetProperty("size", out var sProp) && sProp.ValueKind == JsonValueKind.Number ? sProp.GetInt64() : 0;

                    if (string.Equals(name, ChecksumsAssetName, StringComparison.OrdinalIgnoreCase))
                    {
                        checksumUrl = url;
                        continue;
                    }

                    bool isStable = string.Equals(name, StableInstallerAssetName, StringComparison.OrdinalIgnoreCase);
                    bool isVersioned = name.StartsWith("EkranStudio-Setup", StringComparison.OrdinalIgnoreCase) &&
                                       name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);

                    if (isStable || (isVersioned && installerUrl is null))
                    {
                        installerUrl = url;
                        installerName = name;
                        assetSize = size;
                        if (asset.TryGetProperty("digest", out var dProp) && dProp.ValueKind == JsonValueKind.String)
                        {
                            string digest = dProp.GetString() ?? string.Empty;
                            if (digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                            {
                                string hex = digest[7..].Trim().ToLowerInvariant();
                                if (IsHex64(hex)) apiDigestSha = hex;
                            }
                        }
                    }
                }
            }

            bool newer = IsNewerVersion(latestVersion, currentVersion);
            if (!newer)
            {
                return new UpdateCheckResult(
                    Success: true,
                    Update: new UpdateInfo(
                        currentVersion, latestVersion, tagName,
                        installerUrl ?? string.Empty, installerName ?? StableInstallerAssetName,
                        apiDigestSha, checksumUrl, releasePageUrl, notes, assetSize,
                        UsedFallback: false, IsUpdateAvailable: false));
            }

            if (string.IsNullOrEmpty(installerUrl))
            {
                return new UpdateCheckResult(
                    Success: false,
                    Update: null,
                    ErrorMessage: $"В релизе {tagName} не найден установщик {StableInstallerAssetName}.");
            }

            string? expectedSha = apiDigestSha;
            if (expectedSha is null && !string.IsNullOrEmpty(checksumUrl))
            {
                expectedSha = await FetchExpectedSha256Async(checksumUrl, installerName ?? StableInstallerAssetName, ct);
            }

            return new UpdateCheckResult(
                Success: true,
                Update: new UpdateInfo(
                    currentVersion, latestVersion, tagName,
                    installerUrl, installerName ?? StableInstallerAssetName,
                    expectedSha, checksumUrl, releasePageUrl, notes, assetSize,
                    UsedFallback: false, IsUpdateAvailable: true));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return new UpdateCheckResult(Success: false, Update: null, ErrorMessage: "Проверка обновлений отменена.");
        }
        catch (OperationCanceledException)
        {
            _logger?.Warn("Update", $"Primary API timed out after {_apiTimeout.TotalSeconds:0.#}s; switching to redirect+HEAD fallback.");
            return await CheckViaRedirectFallbackAsync(currentVersion, ct);
        }
        catch (Exception ex)
        {
            _logger?.Warn("Update", $"Primary API update check failed ({ex.Message}); trying redirect+HEAD fallback.");
            return await CheckViaRedirectFallbackAsync(currentVersion, ct);
        }
    }

    private async Task<UpdateCheckResult> CheckViaRedirectFallbackAsync(string currentVersion, CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, WebLatestReleaseUrl);
            using var resp = await _noRedirectHttp.SendAsync(req, ct);

            Uri? resolved = resp.StatusCode is HttpStatusCode.MovedPermanently
                or HttpStatusCode.Found
                or HttpStatusCode.SeeOther
                or HttpStatusCode.TemporaryRedirect
                or HttpStatusCode.PermanentRedirect
                ? resp.Headers.Location
                : resp.RequestMessage?.RequestUri;

            if (resolved is null)
            {
                return new UpdateCheckResult(Success: false, Update: null, ErrorMessage: "Не удалось определить последний релиз на GitHub.", UsedFallback: true);
            }

            string loc = resolved.IsAbsoluteUri ? resolved.AbsoluteUri : new Uri(new Uri("https://github.com"), resolved).AbsoluteUri;
            int tagMarker = loc.IndexOf("/releases/tag/", StringComparison.OrdinalIgnoreCase);
            if (tagMarker < 0)
            {
                // Redirected to /releases (no releases published yet)
                return new UpdateCheckResult(Success: true, Update: null, UsedFallback: true);
            }

            string tagName = Uri.UnescapeDataString(loc[(tagMarker + "/releases/tag/".Length)..].Split(['/', '?', '#'])[0]);
            string latestVersion = CleanVersion(tagName);
            bool newer = IsNewerVersion(latestVersion, currentVersion);

            string baseDl = $"https://github.com/{RepoOwner}/{RepoName}/releases/download/{Uri.EscapeDataString(tagName)}";
            string[] candidateAssets = [StableInstallerAssetName, $"EkranStudio-Setup-{latestVersion}.exe"];
            string? foundAsset = null;
            string? foundUrl = null;
            long assetSize = 0;

            foreach (string assetName in candidateAssets)
            {
                string candidateUrl = $"{baseDl}/{assetName}";
                using var headReq = new HttpRequestMessage(HttpMethod.Head, candidateUrl);
                using var headResp = await _noRedirectHttp.SendAsync(headReq, ct);

                bool exists = headResp.IsSuccessStatusCode || headResp.StatusCode is HttpStatusCode.Found
                    or HttpStatusCode.MovedPermanently
                    or HttpStatusCode.TemporaryRedirect
                    or HttpStatusCode.SeeOther;

                if (exists)
                {
                    foundAsset = assetName;
                    foundUrl = candidateUrl;
                    assetSize = headResp.Content.Headers.ContentLength ?? 0;
                    break;
                }
            }

            if (!newer)
            {
                return new UpdateCheckResult(
                    Success: true,
                    Update: new UpdateInfo(
                        currentVersion, latestVersion, tagName,
                        foundUrl ?? string.Empty, foundAsset ?? StableInstallerAssetName,
                        null, $"{baseDl}/{ChecksumsAssetName}", loc, string.Empty, assetSize,
                        UsedFallback: true, IsUpdateAvailable: false),
                    UsedFallback: true);
            }

            if (foundUrl is null || foundAsset is null)
            {
                return new UpdateCheckResult(
                    Success: false,
                    Update: null,
                    ErrorMessage: $"Резервная проверка: установщик в релизе {tagName} не найден.",
                    UsedFallback: true);
            }

            string checksumUrl = $"{baseDl}/{ChecksumsAssetName}";
            string? expectedSha = await FetchExpectedSha256Async(checksumUrl, foundAsset, ct);
            _logger?.Info("Update", $"Fallback check succeeded: tag={tagName}, asset={foundAsset}, shaOk={expectedSha is not null}");

            return new UpdateCheckResult(
                Success: true,
                Update: new UpdateInfo(
                    currentVersion, latestVersion, tagName,
                    foundUrl, foundAsset, expectedSha, checksumUrl, loc, string.Empty, assetSize,
                    UsedFallback: true, IsUpdateAvailable: true),
                UsedFallback: true);
        }
        catch (Exception ex)
        {
            _logger?.Warn("Update", $"Fallback redirect+HEAD check failed: {ex.Message}");
            return new UpdateCheckResult(
                Success: false,
                Update: null,
                ErrorMessage: $"Не удалось проверить обновления (резервный канал): {ex.Message}",
                UsedFallback: true);
        }
    }

    private async Task<string?> FetchExpectedSha256Async(string checksumUrl, string targetFileName, CancellationToken ct)
    {
        try
        {
            using var shaCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            shaCts.CancelAfter(TimeSpan.FromSeconds(15));
            using var resp = await _http.GetAsync(checksumUrl, shaCts.Token);
            if (!resp.IsSuccessStatusCode) return null;
            string text = await resp.Content.ReadAsStringAsync(shaCts.Token);
            return ParseSha256FromChecksums(text, targetFileName);
        }
        catch (Exception ex)
        {
            _logger?.Warn("Update", $"Could not fetch SHA256SUMS.txt: {ex.Message}");
            return null;
        }
    }

    public async Task<UpdateDownloadResult> DownloadAndVerifyAsync(
        UpdateInfo info,
        IProgress<UpdateDownloadProgress>? progress = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(info.DownloadUrl))
        {
            return new UpdateDownloadResult(Success: false, ErrorMessage: "Ссылка на установщик отсутствует.");
        }

        string? expectedSha = info.ExpectedSha256;
        if (!IsHex64(expectedSha) && !string.IsNullOrEmpty(info.ChecksumUrl))
        {
            expectedSha = await FetchExpectedSha256Async(info.ChecksumUrl, info.AssetName, ct);
        }
        if (!IsHex64(expectedSha))
        {
            return new UpdateDownloadResult(
                Success: false,
                ErrorMessage: "Не удалось получить контрольную сумму SHA-256 релиза — установка отменена.");
        }

        string updatesDir = Path.Combine(Path.GetTempPath(), "EkranStudio-Updates");
        Directory.CreateDirectory(updatesDir);
        string safeName = Path.GetFileName(string.IsNullOrWhiteSpace(info.AssetName) ? StableInstallerAssetName : info.AssetName);
        string partPath = Path.Combine(updatesDir, safeName + ".part");
        string finalPath = Path.Combine(updatesDir, safeName);

        try
        {
            if (File.Exists(partPath)) File.Delete(partPath);

            using var resp = await _http.GetAsync(info.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!resp.IsSuccessStatusCode)
            {
                return new UpdateDownloadResult(Success: false, ErrorMessage: $"Ошибка загрузки обновления (HTTP {(int)resp.StatusCode}).");
            }

            long total = resp.Content.Headers.ContentLength ?? info.AssetSizeBytes;
            long downloaded = 0;

            using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var src = await resp.Content.ReadAsStreamAsync(ct))
            await using (var dst = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                byte[] buffer = new byte[81920];
                int read;
                while ((read = await src.ReadAsync(buffer, ct)) > 0)
                {
                    await dst.WriteAsync(buffer.AsMemory(0, read), ct);
                    hasher.AppendData(buffer, 0, read);
                    downloaded += read;
                    if (total > 0)
                    {
                        int pct = (int)Math.Clamp(downloaded * 100 / total, 0, 100);
                        progress?.Report(new UpdateDownloadProgress(downloaded, total, pct));
                    }
                }
            }

            string actualSha = Convert.ToHexStringLower(hasher.GetHashAndReset());
            if (!string.Equals(actualSha, expectedSha, StringComparison.OrdinalIgnoreCase))
            {
                try { File.Delete(partPath); } catch { /* ignore */ }
                _logger?.Error("Update", $"SHA-256 mismatch! expected={expectedSha} actual={actualSha}");
                return new UpdateDownloadResult(
                    Success: false,
                    ActualSha256: actualSha,
                    ErrorMessage: "Контрольная сумма SHA-256 не совпала — установка отменена.");
            }

            File.Move(partPath, finalPath, overwrite: true);
            _logger?.Info("Update", $"Update verified (SHA-256 {actualSha}) and saved to {finalPath}");
            return new UpdateDownloadResult(Success: true, LocalFilePath: finalPath, ActualSha256: actualSha);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            try { if (File.Exists(partPath)) File.Delete(partPath); } catch { /* ignore */ }
            return new UpdateDownloadResult(Success: false, ErrorMessage: "Загрузка обновления отменена.");
        }
        catch (Exception ex)
        {
            try { if (File.Exists(partPath)) File.Delete(partPath); } catch { /* ignore */ }
            _logger?.Error("Update", $"Download/verify error: {ex.Message}");
            return new UpdateDownloadResult(Success: false, ErrorMessage: $"Ошибка загрузки обновления: {ex.Message}");
        }
    }

    public static void CleanupOldDownloads(AppLogger? logger = null, TimeSpan? minAge = null)
    {
        try
        {
            string updatesDir = Path.Combine(Path.GetTempPath(), "EkranStudio-Updates");
            if (!Directory.Exists(updatesDir)) return;

            DateTime cutoff = DateTime.UtcNow - (minAge ?? TimeSpan.FromHours(1));
            foreach (var file in Directory.GetFiles(updatesDir))
            {
                try
                {
                    if (File.GetLastWriteTimeUtc(file) <= cutoff)
                    {
                        File.Delete(file);
                        logger?.Info("Update", $"Removed stale update temp file: {Path.GetFileName(file)}");
                    }
                }
                catch
                {
                    // Ignore locked/in-use installer
                }
            }
        }
        catch
        {
            // Never fail startup over temp cleanup
        }
    }

    public static string BuildInstallerArguments(bool silent = true, bool autoRelaunch = true, bool startMinimized = false)
    {
        if (!silent)
        {
            return "/CLOSEAPPLICATIONS";
        }

        string args = $"/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS /RELAUNCH={(autoRelaunch ? "1" : "0")}";
        if (autoRelaunch && startMinimized)
        {
            args += " /MINIMIZED=1";
        }
        return args;
    }

    public static bool IsVerifiedInstallerReady(string? path, string? expectedSha256 = null)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return false;
        try
        {
            var info = new FileInfo(path);
            if (info.Length <= 0) return false;
            if (!IsHex64(expectedSha256)) return true;

            using var stream = File.OpenRead(path);
            string actual = Convert.ToHexStringLower(SHA256.HashData(stream));
            return string.Equals(actual, expectedSha256, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    public static bool ShouldShowUpdateReminder(
        string latestVersion,
        AppSettings settings,
        DateTime nowUtc,
        bool isStartup)
    {
        if (string.IsNullOrWhiteSpace(latestVersion)) return false;

        bool isNewVersion = !string.Equals(settings.LastNotifiedUpdateVersion, latestVersion, StringComparison.OrdinalIgnoreCase);
        if (!isNewVersion && settings.UpdateSnoozeUntilUtc is DateTime snooze && nowUtc < snooze)
        {
            return false;
        }

        if (isStartup || isNewVersion || settings.LastUpdateToastUtc is not DateTime lastToastUtc)
        {
            return true;
        }

        TimeSpan interval = settings.UpdateRemindCount < 3
            ? TimeSpan.FromHours(2)
            : TimeSpan.FromHours(6);
        return nowUtc - lastToastUtc >= interval;
    }

    public static bool LaunchInstaller(string installerPath, bool silent = true, bool autoRelaunch = true, bool startMinimized = false)
    {
        if (!File.Exists(installerPath)) return false;
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = installerPath,
                Arguments = BuildInstallerArguments(silent, autoRelaunch, startMinimized),
                UseShellExecute = true,
            };
            Process.Start(psi);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public void Dispose()
    {
        if (_ownsHandlers)
        {
            _http.Dispose();
            _noRedirectHttp.Dispose();
        }
    }
}
