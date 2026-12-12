using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using DeskCast.Core.Models;
using DeskCast.Core.Services;
using Xunit;

namespace DeskCast.Tests;

public sealed class UpdateServiceTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "DeskCast_UpdateTests_" + Guid.NewGuid().ToString("N"));

    public UpdateServiceTests()
    {
        Directory.CreateDirectory(_tempDir);
    }

    [Theory]
    [InlineData("v1.2.0", "1.1.0", true)]
    [InlineData("1.10.0", "1.2.0", true)]
    [InlineData("v1.1.0", "1.1.0", false)]
    [InlineData("1.1.0.0", "v1.1.0", false)]
    [InlineData("v1.2.0-beta.1+abc", "1.1.0", true)]
    [InlineData("1.0.9", "1.1.0", false)]
    public void AppVersionInfo_IsNewer_ComparesSemVerCorrectly(string candidate, string current, bool expectedIsNewer)
    {
        Assert.Equal(expectedIsNewer, AppVersionInfo.IsNewer(candidate, current));
    }

    [Fact]
    public void AppVersionInfo_AreSame_IgnoresPrefixAndSuffix()
    {
        Assert.True(AppVersionInfo.AreSame("v1.1.0", "1.1.0"));
        Assert.True(AppVersionInfo.AreSame("1.1.0-rc1+build42", "1.1.0.0"));
        Assert.False(AppVersionInfo.AreSame("1.2.0", "1.1.0"));
    }

    [Fact]
    public void ParseReleaseJson_PrefersDeskCastExe_AndExtractsDigestSha256()
    {
        const string digestHex = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
        string json = $$"""
            {
              "tag_name": "v1.2.0",
              "draft": false,
              "prerelease": false,
              "html_url": "https://github.com/owl-builds/deskcast/releases/tag/v1.2.0",
              "body": "## Что нового\n- **Автообновление:** проверка в фоне",
              "assets": [
                {
                  "name": "DeskCast-v1.2.0-source.zip",
                  "browser_download_url": "https://example.com/src.zip",
                  "size": 1000
                },
                {
                  "name": "DeskCast-v1.2.0-win-x64.exe",
                  "browser_download_url": "https://example.com/DeskCast-v1.2.0-win-x64.exe",
                  "size": 71000000,
                  "digest": "sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"
                },
                {
                  "name": "DeskCast.exe",
                  "browser_download_url": "https://example.com/DeskCast.exe",
                  "size": 70600000,
                  "digest": "sha256:{{digestHex}}"
                }
              ]
            }
            """;

        UpdateInfo? info = UpdateService.ParseReleaseJson(json);

        Assert.NotNull(info);
        Assert.Equal("1.2.0", info!.Version);
        Assert.Equal("v1.2.0", info.DisplayVersion);
        Assert.Equal("DeskCast.exe", info.AssetFileName);
        Assert.Equal(digestHex.ToUpperInvariant(), info.ExpectedSha256);
        Assert.Contains("Автообновление: проверка в фоне", info.ReleaseNotes);
    }

    [Fact]
    public void ParseReleaseJson_FallsBackToVersionedExe_AndBodySha256()
    {
        const string bodyHex = "ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789";
        string json = $$"""
            {
              "tag_name": "v1.2.0",
              "draft": false,
              "prerelease": false,
              "body": "### Проверка и контрольная сумма\n- **SHA-256:** `{{bodyHex}}`",
              "assets": [
                {
                  "name": "DeskCast-archive.tar.gz",
                  "browser_download_url": "https://example.com/DeskCast.tar.gz",
                  "size": 12345
                },
                {
                  "name": "DeskCast-v1.2.0-win-x64.exe",
                  "browser_download_url": "https://example.com/DeskCast-v1.2.0-win-x64.exe",
                  "size": 72000000
                }
              ]
            }
            """;

        UpdateInfo? info = UpdateService.ParseReleaseJson(json);

        Assert.NotNull(info);
        Assert.Equal("DeskCast-v1.2.0-win-x64.exe", info!.AssetFileName);
        Assert.Equal(bodyHex, info.ExpectedSha256);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void ParseReleaseJson_IgnoresDraftAndPrerelease(bool isDraft, bool isPrerelease)
    {
        string json = $$"""
            {
              "tag_name": "v1.2.0",
              "draft": {{isDraft.ToString().ToLowerInvariant()}},
              "prerelease": {{isPrerelease.ToString().ToLowerInvariant()}},
              "assets": [
                {
                  "name": "DeskCast.exe",
                  "browser_download_url": "https://example.com/DeskCast.exe",
                  "size": 70000000
                }
              ]
            }
            """;

        Assert.Null(UpdateService.ParseReleaseJson(json));
    }

    [Fact]
    public async Task CheckForUpdatesAsync_SendsIfNoneMatch_AndHandles304NotModified()
    {
        var logger = new AppLogger(_tempDir);
        var storage = new StorageService(logger, _tempDir);
        storage.SaveSettings(new AppSettings { UpdateCheckETag = "\"etag-v1\"" });

        HttpRequestMessage? capturedRequest = null;
        var handler = new StubHttpMessageHandler((req, _) =>
        {
            capturedRequest = req;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotModified));
        });

        using var httpClient = new HttpClient(handler);
        using var service = new UpdateService(storage, logger, httpClient, currentVersion: "1.1.0");

        UpdateCheckResult result = await service.CheckForUpdatesAsync(isManual: false);

        Assert.Equal(UpdateCheckStatus.NotModified, result.Status);
        Assert.NotNull(capturedRequest);
        Assert.Contains("DeskCast/1.1.0", capturedRequest!.Headers.UserAgent.ToString());
        Assert.Equal("\"etag-v1\"", capturedRequest.Headers.IfNoneMatch.ToString());
    }

    [Fact]
    public void ShouldNotifyInTray_RespectsLastNotifiedAndSkippedVersions()
    {
        var update = new UpdateInfo(
            Version: "1.2.0",
            TagName: "v1.2.0",
            DisplayVersion: "v1.2.0",
            ReleaseNotes: "Changes",
            DownloadUrl: "https://example.com/DeskCast.exe",
            AssetFileName: "DeskCast.exe",
            AssetSizeBytes: 100,
            ExpectedSha256: "ABC",
            ReleasePageUrl: "https://example.com",
            PublishedAtUtc: null);

        var freshSettings = new AppSettings();
        Assert.True(UpdateService.ShouldNotifyInTray(update, "1.1.0", freshSettings, isManual: false));
        Assert.False(UpdateService.ShouldNotifyInTray(update, "1.1.0", freshSettings, isManual: true));

        var notifiedSettings = new AppSettings { LastNotifiedUpdateVersion = "1.2.0" };
        Assert.False(UpdateService.ShouldNotifyInTray(update, "1.1.0", notifiedSettings, isManual: false));

        var skippedSettings = new AppSettings { SkippedUpdateVersion = "1.2.0" };
        Assert.False(UpdateService.ShouldNotifyInTray(update, "1.1.0", skippedSettings, isManual: false));
    }

    [Fact]
    public void SwapExecutableFiles_ReplacesCurrentAndCreatesOldBackup()
    {
        string currentPath = Path.Combine(_tempDir, "DeskCast.exe");
        string newPath = Path.Combine(_tempDir, "DeskCast.exe.new");
        File.WriteAllText(currentPath, "old-binary");
        File.WriteAllText(newPath, "new-binary");

        UpdateService.SwapExecutableFiles(currentPath, newPath);

        Assert.Equal("new-binary", File.ReadAllText(currentPath));
        Assert.Equal("old-binary", File.ReadAllText(currentPath + ".old"));
        Assert.False(File.Exists(newPath));
    }

    [Fact]
    public async Task DownloadAndInstallAsync_AbortsAndDeletesNewFile_WhenSha256Mismatches()
    {
        var logger = new AppLogger(_tempDir);
        var storage = new StorageService(logger, _tempDir);

        string exePath = Path.Combine(_tempDir, "DeskCast.exe");
        await File.WriteAllTextAsync(exePath, "original-exe");

        byte[] payload = Encoding.UTF8.GetBytes("tampered-payload");
        string wrongSha256 = new('0', 64);

        var handler = new StubHttpMessageHandler((_, _) =>
        {
            var resp = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(payload)
            };
            resp.Content.Headers.ContentLength = payload.Length;
            return Task.FromResult(resp);
        });

        using var httpClient = new HttpClient(handler);
        using var service = new UpdateService(storage, logger, httpClient, currentVersion: "1.1.0", () => exePath);

        var update = new UpdateInfo(
            Version: "1.2.0",
            TagName: "v1.2.0",
            DisplayVersion: "v1.2.0",
            ReleaseNotes: "Notes",
            DownloadUrl: "https://example.com/DeskCast.exe",
            AssetFileName: "DeskCast.exe",
            AssetSizeBytes: payload.Length,
            ExpectedSha256: wrongSha256,
            ReleasePageUrl: "https://example.com",
            PublishedAtUtc: null);

        UpdateInstallResult result = await service.DownloadAndInstallAsync(update, restartMinimized: false);

        Assert.False(result.Succeeded);
        Assert.Equal(UpdateInstallBlockReason.None, result.BlockReason);
        Assert.Equal("original-exe", await File.ReadAllTextAsync(exePath));
        Assert.False(File.Exists(exePath + ".new"));
        Assert.False(File.Exists(exePath + ".old"));
    }

    [Fact]
    public void GetInstallBlockReason_BlocksDevelopmentPaths()
    {
        var logger = new AppLogger(_tempDir);
        var storage = new StorageService(logger, _tempDir);

        using var service = new UpdateService(
            storage,
            logger,
            currentVersion: "1.1.0",
            processPathProvider: () => @"D:\Projects\DeskCast\src\DeskCast\bin\Debug\net8.0-windows\DeskCast.exe");

        Assert.Equal(UpdateInstallBlockReason.DevelopmentBuild, service.GetInstallBlockReason());
        Assert.Equal(UpdateInstallBlockReason.DevelopmentBuild, service.GetInstallBlockReason(@"C:\Program Files\dotnet\dotnet.exe"));
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    private sealed class StubHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _responder;

        public StubHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder)
        {
            _responder = responder;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => _responder(request, cancellationToken);
    }
}
