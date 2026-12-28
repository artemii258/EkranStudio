using System.Net;
using System.Security.Cryptography;
using System.Text;
using EkranStudio.Core.Updates;
using Xunit;

namespace EkranStudio.Tests;

public class UpdateServiceTests
{
    [Fact]
    public void IsNewerVersion_ComparesSemverCorrectly()
    {
        Assert.True(UpdateService.IsNewerVersion("v1.0.1", "1.0.0"));
        Assert.True(UpdateService.IsNewerVersion("1.2.0", "v1.1.9"));
        Assert.True(UpdateService.IsNewerVersion("v2.0.0", "1.9.9"));
        Assert.False(UpdateService.IsNewerVersion("1.0.0", "1.0.0"));
        Assert.False(UpdateService.IsNewerVersion("v1.0.0", "1.0.0"));
        Assert.False(UpdateService.IsNewerVersion("0.9.9", "1.0.0"));
        Assert.False(UpdateService.IsNewerVersion("invalid", "1.0.0"));
    }

    [Fact]
    public void ParseSha256FromChecksums_HandlesStandardFormats()
    {
        string validHash = new('a', 64);
        string otherHash = new('b', 64);
        string content = $"""
            # release checksums
            {otherHash}  EkranStudio-Setup-1.2.0.exe
            {validHash} *EkranStudio-Setup.exe
            short  EkranStudio-Setup.exe
            """;

        Assert.Equal(validHash, UpdateService.ParseSha256FromChecksums(content, "EkranStudio-Setup.exe"));
        Assert.Equal(otherHash, UpdateService.ParseSha256FromChecksums(content, "EkranStudio-Setup-1.2.0.exe"));
        Assert.Null(UpdateService.ParseSha256FromChecksums(content, "missing.exe"));
    }

    [Fact]
    public async Task CheckForUpdateAsync_PrimaryApi_ExtractsAssetAndDigest()
    {
        string expectedHash = new('c', 64);
        string json = $$"""
            {
              "tag_name": "v1.1.0",
              "html_url": "https://github.com/artemii258/EkranStudio/releases/tag/v1.1.0",
              "body": "Bug fixes",
              "assets": [
                {
                  "name": "EkranStudio-Setup.exe",
                  "browser_download_url": "https://github.com/artemii258/EkranStudio/releases/download/v1.1.0/EkranStudio-Setup.exe",
                  "size": 76000000,
                  "digest": "sha256:{{expectedHash}}"
                }
              ]
            }
            """;

        var handler = new StubHandler(req =>
        {
            Assert.Equal(UpdateService.ApiLatestReleaseUrl, req.RequestUri!.AbsoluteUri);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            });
        });

        using var svc = new UpdateService(httpHandlerOverride: handler, noRedirectHandlerOverride: handler);
        var res = await svc.CheckForUpdateAsync("1.0.0");

        Assert.True(res.Success);
        Assert.False(res.UsedFallback);
        Assert.NotNull(res.Update);
        Assert.True(res.Update!.IsUpdateAvailable);
        Assert.Equal("1.1.0", res.Update.LatestVersion);
        Assert.Equal(expectedHash, res.Update.ExpectedSha256);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    public async Task CheckForUpdateAsync_On403Or429_UsesRedirectAndHeadFallbackWithSha256(HttpStatusCode rateLimitStatus)
    {
        string expectedHash = new('d', 64);
        bool sawRedirectCheck = false;
        bool sawHeadCheck = false;
        bool sawShaCheck = false;

        var handler = new StubHandler(req =>
        {
            string url = req.RequestUri!.AbsoluteUri;
            if (url == UpdateService.ApiLatestReleaseUrl)
            {
                return Task.FromResult(new HttpResponseMessage(rateLimitStatus));
            }
            if (url == UpdateService.WebLatestReleaseUrl && req.Method == HttpMethod.Get)
            {
                sawRedirectCheck = true;
                var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                redirect.Headers.Location = new Uri("https://github.com/artemii258/EkranStudio/releases/tag/v1.2.0");
                return Task.FromResult(redirect);
            }
            if (url == "https://github.com/artemii258/EkranStudio/releases/download/v1.2.0/EkranStudio-Setup.exe" && req.Method == HttpMethod.Head)
            {
                sawHeadCheck = true;
                var ok = new HttpResponseMessage(HttpStatusCode.Found);
                ok.Content = new ByteArrayContent([]);
                ok.Content.Headers.ContentLength = 75000000;
                return Task.FromResult(ok);
            }
            if (url == "https://github.com/artemii258/EkranStudio/releases/download/v1.2.0/SHA256SUMS.txt" && req.Method == HttpMethod.Get)
            {
                sawShaCheck = true;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent($"{expectedHash}  EkranStudio-Setup.exe\n", Encoding.ASCII),
                });
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        });

        using var svc = new UpdateService(httpHandlerOverride: handler, noRedirectHandlerOverride: handler);
        var res = await svc.CheckForUpdateAsync("1.0.0");

        Assert.True(res.Success);
        Assert.True(res.UsedFallback);
        Assert.True(sawRedirectCheck);
        Assert.True(sawHeadCheck);
        Assert.True(sawShaCheck);
        Assert.NotNull(res.Update);
        Assert.True(res.Update!.IsUpdateAvailable);
        Assert.Equal("1.2.0", res.Update.LatestVersion);
        Assert.Equal(expectedHash, res.Update.ExpectedSha256);
        Assert.Equal(75000000, res.Update.AssetSizeBytes);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task CheckForUpdateAsync_On5xx_UsesRedirectFallback(HttpStatusCode serverStatus)
    {
        string expectedHash = new('e', 64);
        bool sawRedirectCheck = false;
        bool sawHeadCheck = false;

        var handler = new StubHandler(req =>
        {
            string url = req.RequestUri!.AbsoluteUri;
            if (url == UpdateService.ApiLatestReleaseUrl)
            {
                return Task.FromResult(new HttpResponseMessage(serverStatus));
            }
            if (url == UpdateService.WebLatestReleaseUrl && req.Method == HttpMethod.Get)
            {
                sawRedirectCheck = true;
                var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                redirect.Headers.Location = new Uri("https://github.com/artemii258/EkranStudio/releases/tag/v1.3.0");
                return Task.FromResult(redirect);
            }
            if (url == "https://github.com/artemii258/EkranStudio/releases/download/v1.3.0/EkranStudio-Setup.exe" && req.Method == HttpMethod.Head)
            {
                sawHeadCheck = true;
                var ok = new HttpResponseMessage(HttpStatusCode.Found);
                ok.Content = new ByteArrayContent([]);
                ok.Content.Headers.ContentLength = 76000000;
                return Task.FromResult(ok);
            }
            if (url == "https://github.com/artemii258/EkranStudio/releases/download/v1.3.0/SHA256SUMS.txt" && req.Method == HttpMethod.Get)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent($"{expectedHash}  EkranStudio-Setup.exe\n", Encoding.ASCII),
                });
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        });

        using var svc = new UpdateService(httpHandlerOverride: handler, noRedirectHandlerOverride: handler);
        var res = await svc.CheckForUpdateAsync("1.0.0");

        Assert.True(res.Success);
        Assert.True(res.UsedFallback);
        Assert.True(sawRedirectCheck);
        Assert.True(sawHeadCheck);
        Assert.NotNull(res.Update);
        Assert.Equal("1.3.0", res.Update!.LatestVersion);
        Assert.Equal(expectedHash, res.Update.ExpectedSha256);
    }

    [Fact]
    public async Task CheckForUpdateAsync_OnApiNetworkException_UsesRedirectFallback()
    {
        string expectedHash = new('f', 64);
        bool sawRedirectCheck = false;

        var handler = new StubHandler(req =>
        {
            string url = req.RequestUri!.AbsoluteUri;
            if (url == UpdateService.ApiLatestReleaseUrl)
            {
                throw new HttpRequestException("Simulated DNS/proxy block on api.github.com");
            }
            if (url == UpdateService.WebLatestReleaseUrl && req.Method == HttpMethod.Get)
            {
                sawRedirectCheck = true;
                var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                redirect.Headers.Location = new Uri("https://github.com/artemii258/EkranStudio/releases/tag/v1.4.0");
                return Task.FromResult(redirect);
            }
            if (url == "https://github.com/artemii258/EkranStudio/releases/download/v1.4.0/EkranStudio-Setup.exe" && req.Method == HttpMethod.Head)
            {
                var ok = new HttpResponseMessage(HttpStatusCode.Found);
                ok.Content = new ByteArrayContent([]);
                ok.Content.Headers.ContentLength = 77000000;
                return Task.FromResult(ok);
            }
            if (url == "https://github.com/artemii258/EkranStudio/releases/download/v1.4.0/SHA256SUMS.txt" && req.Method == HttpMethod.Get)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent($"{expectedHash}  EkranStudio-Setup.exe\n", Encoding.ASCII),
                });
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        });

        using var svc = new UpdateService(httpHandlerOverride: handler, noRedirectHandlerOverride: handler);
        var res = await svc.CheckForUpdateAsync("1.0.0");

        Assert.True(res.Success);
        Assert.True(res.UsedFallback);
        Assert.True(sawRedirectCheck);
        Assert.NotNull(res.Update);
        Assert.Equal("1.4.0", res.Update!.LatestVersion);
        Assert.Equal(expectedHash, res.Update.ExpectedSha256);
    }

    [Fact]
    public async Task DownloadAndVerifyAsync_SucceedsOnValidHashAndDeletesOnMismatch()
    {
        byte[] payload = Encoding.UTF8.GetBytes("fake-installer-bytes-for-sha256-test");
        string goodHash = Convert.ToHexStringLower(SHA256.HashData(payload));
        string badHash = new('0', 64);

        var handler = new StubHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(payload),
        }));

        using var svc = new UpdateService(httpHandlerOverride: handler, noRedirectHandlerOverride: handler);

        // 1. Valid SHA-256
        var goodInfo = new UpdateInfo("1.0.0", "1.1.0", "v1.1.0", "https://example.test/EkranStudio-Setup.exe",
            "EkranStudio-Setup-TestGood.exe", goodHash, null, "https://example.test", "", payload.Length, false, true);
        var goodRes = await svc.DownloadAndVerifyAsync(goodInfo);
        Assert.True(goodRes.Success);
        Assert.Equal(goodHash, goodRes.ActualSha256);
        Assert.True(File.Exists(goodRes.LocalFilePath));
        File.Delete(goodRes.LocalFilePath!);

        // 2. Tampered SHA-256 -> must fail and delete temp file
        var badInfo = new UpdateInfo("1.0.0", "1.1.0", "v1.1.0", "https://example.test/EkranStudio-Setup.exe",
            "EkranStudio-Setup-TestBad.exe", badHash, null, "https://example.test", "", payload.Length, false, true);
        var badRes = await svc.DownloadAndVerifyAsync(badInfo);
        Assert.False(badRes.Success);
        Assert.Contains("SHA-256", badRes.ErrorMessage);
        string expectedBadPath = Path.Combine(Path.GetTempPath(), "EkranStudio-Updates", "EkranStudio-Setup-TestBad.exe");
        Assert.False(File.Exists(expectedBadPath));
        Assert.False(File.Exists(expectedBadPath + ".part"));
    }

    [Fact]
    public async Task CheckForUpdateAsync_OnApiTimeout_SwitchesToRedirectFallback()
    {
        string expectedHash = new('9', 64);
        var handler = new StubHandler(async (req, ct) =>
        {
            string url = req.RequestUri!.AbsoluteUri;
            if (url == UpdateService.ApiLatestReleaseUrl)
            {
                await Task.Delay(TimeSpan.FromSeconds(10), ct);
                return new HttpResponseMessage(HttpStatusCode.OK);
            }
            if (url == UpdateService.WebLatestReleaseUrl && req.Method == HttpMethod.Get)
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                redirect.Headers.Location = new Uri("https://github.com/artemii258/EkranStudio/releases/tag/v1.5.0");
                return redirect;
            }
            if (url == "https://github.com/artemii258/EkranStudio/releases/download/v1.5.0/EkranStudio-Setup.exe" && req.Method == HttpMethod.Head)
            {
                var ok = new HttpResponseMessage(HttpStatusCode.Found);
                ok.Content = new ByteArrayContent([]);
                ok.Content.Headers.ContentLength = 78000000;
                return ok;
            }
            if (url == "https://github.com/artemii258/EkranStudio/releases/download/v1.5.0/SHA256SUMS.txt" && req.Method == HttpMethod.Get)
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent($"{expectedHash}  EkranStudio-Setup.exe\n", Encoding.ASCII),
                };
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using var svc = new UpdateService(
            httpHandlerOverride: handler,
            noRedirectHandlerOverride: handler,
            apiTimeoutOverride: TimeSpan.FromMilliseconds(150));

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var res = await svc.CheckForUpdateAsync("1.0.0");
        sw.Stop();

        Assert.True(res.Success);
        Assert.True(res.UsedFallback);
        Assert.NotNull(res.Update);
        Assert.Equal("1.5.0", res.Update!.LatestVersion);
        Assert.Equal(expectedHash, res.Update.ExpectedSha256);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(3), $"Fallback took too long: {sw.Elapsed}");
    }

    [Fact]
    public void BuildInstallerArguments_FormatsSilentAndRelaunchFlags()
    {
        Assert.Equal("/CLOSEAPPLICATIONS", UpdateService.BuildInstallerArguments(silent: false));
        Assert.Equal(
            "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS /RELAUNCH=1",
            UpdateService.BuildInstallerArguments(silent: true, autoRelaunch: true, startMinimized: false));
        Assert.Equal(
            "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS /RELAUNCH=1 /MINIMIZED=1",
            UpdateService.BuildInstallerArguments(silent: true, autoRelaunch: true, startMinimized: true));
        Assert.Equal(
            "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS /RELAUNCH=0",
            UpdateService.BuildInstallerArguments(silent: true, autoRelaunch: false, startMinimized: true));
    }

    [Fact]
    public void ShouldShowUpdateReminder_HandlesStartupBackoffSnoozeAndNewVersion()
    {
        var now = new DateTime(2026, 12, 28, 12, 0, 0, DateTimeKind.Utc);
        var s = new EkranStudio.Core.Models.AppSettings();

        // First time for v1.0.2 -> always show
        Assert.True(UpdateService.ShouldShowUpdateReminder("1.0.2", s, now, isStartup: false));

        // Same version, shown 1 hour ago, remind count 1 -> wait until 2h
        s.LastNotifiedUpdateVersion = "1.0.2";
        s.LastUpdateToastUtc = now.AddHours(-1);
        s.UpdateRemindCount = 1;
        Assert.False(UpdateService.ShouldShowUpdateReminder("1.0.2", s, now, isStartup: false));
        // Startup ignores interval unless snoozed
        Assert.True(UpdateService.ShouldShowUpdateReminder("1.0.2", s, now, isStartup: true));

        // After 2h (count < 3) -> show
        s.LastUpdateToastUtc = now.AddHours(-2);
        Assert.True(UpdateService.ShouldShowUpdateReminder("1.0.2", s, now, isStartup: false));

        // Count >= 3 -> backoff to 6h
        s.UpdateRemindCount = 3;
        s.LastUpdateToastUtc = now.AddHours(-4);
        Assert.False(UpdateService.ShouldShowUpdateReminder("1.0.2", s, now, isStartup: false));
        s.LastUpdateToastUtc = now.AddHours(-6);
        Assert.True(UpdateService.ShouldShowUpdateReminder("1.0.2", s, now, isStartup: false));

        // Snoozed -> suppressed even on startup
        s.UpdateSnoozeUntilUtc = now.AddMinutes(30);
        Assert.False(UpdateService.ShouldShowUpdateReminder("1.0.2", s, now, isStartup: true));
        // Newer version ignores previous snooze
        Assert.True(UpdateService.ShouldShowUpdateReminder("1.0.3", s, now, isStartup: false));
    }

    [Fact]
    public void CleanupOldDownloads_RemovesOnlyStaleFiles()
    {
        string updatesDir = Path.Combine(Path.GetTempPath(), "EkranStudio-Updates");
        Directory.CreateDirectory(updatesDir);
        string staleFile = Path.Combine(updatesDir, $"stale_{Guid.NewGuid():N}.exe");
        string freshFile = Path.Combine(updatesDir, $"fresh_{Guid.NewGuid():N}.exe");
        try
        {
            File.WriteAllText(staleFile, "old");
            File.SetLastWriteTimeUtc(staleFile, DateTime.UtcNow - TimeSpan.FromHours(2));
            File.WriteAllText(freshFile, "new");
            File.SetLastWriteTimeUtc(freshFile, DateTime.UtcNow);

            UpdateService.CleanupOldDownloads(minAge: TimeSpan.FromHours(1));

            Assert.False(File.Exists(staleFile));
            Assert.True(File.Exists(freshFile));
        }
        finally
        {
            try { if (File.Exists(staleFile)) File.Delete(staleFile); } catch { }
            try { if (File.Exists(freshFile)) File.Delete(freshFile); } catch { }
        }
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _responder;

        public StubHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> responder) =>
            _responder = (req, _) => responder(req);

        public StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder) =>
            _responder = responder;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            _responder(request, cancellationToken);
    }
}
