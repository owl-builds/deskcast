using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using DeskCast.Core.Models;
using DeskCast.Core.Services;
using DeskCast.Core.Services.Interfaces;
using Xunit;

namespace DeskCast.Tests;

public sealed class UpdateServiceFullLifecycleTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(
        Path.GetTempPath(),
        "DeskCast_UpdateLifecycle_" + Guid.NewGuid().ToString("N"));

    private static readonly int[] FastRetries = [5, 5, 5, 5, 5];

    public UpdateServiceFullLifecycleTests()
    {
        Directory.CreateDirectory(_tempDir);
    }

    private static string BuildReleaseJson(string version, string sha256) => $$"""
        {
          "tag_name": "v{{version}}",
          "draft": false,
          "prerelease": false,
          "html_url": "https://github.com/owl-builds/deskcast/releases/tag/v{{version}}",
          "body": "## Что нового\n- Улучшение стабильности",
          "assets": [
            {
              "name": "DeskCast.exe",
              "browser_download_url": "https://example.com/DeskCast.exe",
              "size": 1024,
              "digest": "sha256:{{sha256}}"
            }
          ]
        }
        """;

    private static HttpResponseMessage CreateJsonResponse(string json, string? etag = null)
    {
        var resp = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
        if (!string.IsNullOrWhiteSpace(etag))
        {
            resp.Headers.ETag = new EntityTagHeaderValue(etag);
        }

        return resp;
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task CheckForUpdatesAsync_HandlesHttpErrors_AndPreservesAvailableUpdate(HttpStatusCode errorStatus)
    {
        var logger = new AppLogger(_tempDir);
        var storage = new StorageService(logger, _tempDir);
        string validSha = new('a', 64);

        int callIndex = 0;
        var handler = new StubHttpMessageHandler((_, _) =>
        {
            callIndex++;
            if (callIndex == 1)
            {
                return Task.FromResult(CreateJsonResponse(BuildReleaseJson("1.2.0", validSha)));
            }

            return Task.FromResult(new HttpResponseMessage(errorStatus));
        });

        using var httpClient = new HttpClient(handler);
        using var service = new UpdateService(storage, logger, httpClient, currentVersion: "1.1.0");

        UpdateCheckResult first = await service.CheckForUpdatesAsync(isManual: true);
        Assert.Equal(UpdateCheckStatus.UpdateAvailable, first.Status);
        Assert.NotNull(service.AvailableUpdate);

        UpdateCheckResult second = await service.CheckForUpdatesAsync(isManual: true);
        Assert.Equal(UpdateCheckStatus.Failed, second.Status);
        Assert.False(string.IsNullOrWhiteSpace(second.ErrorMessage));
        Assert.NotNull(service.AvailableUpdate);
        Assert.Equal("1.2.0", service.AvailableUpdate!.Version);
    }

    [Fact]
    public async Task CheckForUpdatesAsync_HandlesTimeout_ReturnsFailedStatus()
    {
        var logger = new AppLogger(_tempDir);
        var storage = new StorageService(logger, _tempDir);

        var handler = new StubHttpMessageHandler(async (_, ct) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(5), ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });

        using var httpClient = new HttpClient(handler);
        using var service = new UpdateService(
            storage,
            logger,
            httpClient,
            currentVersion: "1.1.0",
            apiTimeout: TimeSpan.FromMilliseconds(120));

        UpdateCheckResult result = await service.CheckForUpdatesAsync(isManual: true);

        Assert.Equal(UpdateCheckStatus.Failed, result.Status);
        Assert.Contains("дождаться ответа", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task CheckForUpdatesAsync_HandlesHtmlProxyCaptivePortal_WithoutCrash()
    {
        var logger = new AppLogger(_tempDir);
        var storage = new StorageService(logger, _tempDir);

        var handler = new StubHttpMessageHandler((_, _) =>
        {
            var resp = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("<html><body>Wi-Fi Login Portal</body></html>", Encoding.UTF8, "text/html")
            };
            return Task.FromResult(resp);
        });

        using var httpClient = new HttpClient(handler);
        using var service = new UpdateService(storage, logger, httpClient, currentVersion: "1.1.0");

        UpdateCheckResult result = await service.CheckForUpdatesAsync(isManual: true);

        Assert.Equal(UpdateCheckStatus.Failed, result.Status);
        Assert.Null(service.AvailableUpdate);
        Assert.Contains("неожиданный ответ", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task CheckForUpdatesAsync_HandlesMalformedJson_ReturnsFailedWithoutCrash()
    {
        var logger = new AppLogger(_tempDir);
        var storage = new StorageService(logger, _tempDir);

        var handler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(CreateJsonResponse("{ broken json [")));

        using var httpClient = new HttpClient(handler);
        using var service = new UpdateService(storage, logger, httpClient, currentVersion: "1.1.0");

        UpdateCheckResult result = await service.CheckForUpdatesAsync(isManual: true);

        Assert.Equal(UpdateCheckStatus.Failed, result.Status);
        Assert.Contains("повреждённый", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task CheckForUpdatesAsync_NewVersionAvailable_ClearsETagAndUpdatesHasVisibleUpdate()
    {
        var logger = new AppLogger(_tempDir);
        var storage = new StorageService(logger, _tempDir);
        storage.UpdateSettings(s => s.UpdateCheckETag = "\"old-etag\"");

        string validSha = new('b', 64);
        var handler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(CreateJsonResponse(BuildReleaseJson("1.2.0", validSha), "\"new-etag\"")));

        using var httpClient = new HttpClient(handler);
        using var service = new UpdateService(storage, logger, httpClient, currentVersion: "1.1.0");

        UpdateCheckResult result = await service.CheckForUpdatesAsync(isManual: false);

        Assert.Equal(UpdateCheckStatus.UpdateAvailable, result.Status);
        Assert.True(service.HasVisibleUpdate);
        Assert.Null(storage.LoadSettings().UpdateCheckETag);
    }

    [Fact]
    public async Task CheckForUpdatesAsync_UpToDate_SavesETag_AndSubsequent304ReturnsNotModified()
    {
        var logger = new AppLogger(_tempDir);
        var storage = new StorageService(logger, _tempDir);
        string validSha = new('c', 64);
        string? secondIfNoneMatch = null;
        int call = 0;

        var handler = new StubHttpMessageHandler((req, _) =>
        {
            call++;
            if (call == 1)
            {
                return Task.FromResult(CreateJsonResponse(BuildReleaseJson("1.1.0", validSha), "\"etag-110\""));
            }

            secondIfNoneMatch = req.Headers.IfNoneMatch.ToString();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotModified));
        });

        using var httpClient = new HttpClient(handler);
        using var service = new UpdateService(storage, logger, httpClient, currentVersion: "1.1.0");

        UpdateCheckResult first = await service.CheckForUpdatesAsync(isManual: false);
        Assert.Equal(UpdateCheckStatus.UpToDate, first.Status);
        Assert.Equal("\"etag-110\"", storage.LoadSettings().UpdateCheckETag);

        UpdateCheckResult second = await service.CheckForUpdatesAsync(isManual: false);
        Assert.Equal(UpdateCheckStatus.NotModified, second.Status);
        Assert.Equal("\"etag-110\"", secondIfNoneMatch);
    }

    [Fact]
    public async Task SkipVersion_HidesHasVisibleUpdate_WithoutDiskReadOnEveryGetter()
    {
        var logger = new AppLogger(_tempDir);
        var innerStorage = new StorageService(logger, _tempDir);
        var spyStorage = new SpyStorageService(innerStorage);

        string validSha = new('d', 64);
        var handler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(CreateJsonResponse(BuildReleaseJson("1.2.0", validSha))));

        using var httpClient = new HttpClient(handler);
        using var service = new UpdateService(spyStorage, logger, httpClient, currentVersion: "1.1.0");

        await service.CheckForUpdatesAsync(isManual: true);
        int loadsBeforeGetter = spyStorage.LoadSettingsCalls;

        for (int i = 0; i < 25; i++)
        {
            Assert.True(service.HasVisibleUpdate);
        }

        Assert.Equal(loadsBeforeGetter, spyStorage.LoadSettingsCalls);

        service.SkipVersion("v1.2.0");
        int loadsAfterSkip = spyStorage.LoadSettingsCalls;

        for (int i = 0; i < 25; i++)
        {
            Assert.False(service.HasVisibleUpdate);
        }

        Assert.Equal(loadsAfterSkip, spyStorage.LoadSettingsCalls);
        Assert.Equal("1.2.0", innerStorage.LoadSettings().SkippedUpdateVersion);
    }

    [Fact]
    public async Task DownloadAndInstallAsync_MissingSha256_AbortsBeforeDownload()
    {
        var logger = new AppLogger(_tempDir);
        var storage = new StorageService(logger, _tempDir);
        string exePath = Path.Combine(_tempDir, "DeskCast.exe");
        await File.WriteAllTextAsync(exePath, "current-exe");

        int httpCalls = 0;
        var handler = new StubHttpMessageHandler((_, _) =>
        {
            httpCalls++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        });

        using var httpClient = new HttpClient(handler);
        using var service = new UpdateService(storage, logger, httpClient, currentVersion: "1.1.0", () => exePath);

        var updateWithoutHash = new UpdateInfo(
            Version: "1.2.0",
            TagName: "v1.2.0",
            DisplayVersion: "v1.2.0",
            ReleaseNotes: "Notes",
            DownloadUrl: "https://example.com/DeskCast.exe",
            AssetFileName: "DeskCast.exe",
            AssetSizeBytes: 100,
            ExpectedSha256: null,
            ReleasePageUrl: "https://example.com",
            PublishedAtUtc: null);

        UpdateInstallResult result = await service.DownloadAndInstallAsync(updateWithoutHash, restartMinimized: false);

        Assert.False(result.Succeeded);
        Assert.Equal(0, httpCalls);
        Assert.Contains("SHA-256", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task DownloadAndInstallAsync_InsufficientDiskSpace_AbortsBeforeDownload()
    {
        var logger = new AppLogger(_tempDir);
        var storage = new StorageService(logger, _tempDir);
        string exePath = Path.Combine(_tempDir, "DeskCast.exe");
        await File.WriteAllTextAsync(exePath, "current-exe");

        int httpCalls = 0;
        var handler = new StubHttpMessageHandler((_, _) =>
        {
            httpCalls++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        });

        using var httpClient = new HttpClient(handler);
        using var service = new UpdateService(
            storage,
            logger,
            httpClient,
            currentVersion: "1.1.0",
            processPathProvider: () => exePath,
            freeSpaceProvider: _ => 50_000_000); // Меньше требуемых 160 МБ

        var update = new UpdateInfo(
            Version: "1.2.0",
            TagName: "v1.2.0",
            DisplayVersion: "v1.2.0",
            ReleaseNotes: "Notes",
            DownloadUrl: "https://example.com/DeskCast.exe",
            AssetFileName: "DeskCast.exe",
            AssetSizeBytes: 70_000_000,
            ExpectedSha256: new string('e', 64),
            ReleasePageUrl: "https://example.com",
            PublishedAtUtc: null);

        UpdateInstallResult result = await service.DownloadAndInstallAsync(update, restartMinimized: false);

        Assert.False(result.Succeeded);
        Assert.Equal(0, httpCalls);
        Assert.Contains("свободного места", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task DownloadAndInstallAsync_CancelledMidStream_DeletesPartialNewFile()
    {
        var logger = new AppLogger(_tempDir);
        var storage = new StorageService(logger, _tempDir);
        string exePath = Path.Combine(_tempDir, "DeskCast.exe");
        await File.WriteAllTextAsync(exePath, "current-exe");

        using var cts = new CancellationTokenSource();
        var handler = new StubHttpMessageHandler((_, _) =>
        {
            var stream = new CancellableChunkStream(cts);
            var resp = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StreamContent(stream)
            };
            resp.Content.Headers.ContentLength = 1024 * 1024;
            return Task.FromResult(resp);
        });

        using var httpClient = new HttpClient(handler);
        using var service = new UpdateService(
            storage,
            logger,
            httpClient,
            currentVersion: "1.1.0",
            processPathProvider: () => exePath,
            freeSpaceProvider: _ => 5_000_000_000);

        var update = new UpdateInfo(
            Version: "1.2.0",
            TagName: "v1.2.0",
            DisplayVersion: "v1.2.0",
            ReleaseNotes: "Notes",
            DownloadUrl: "https://example.com/DeskCast.exe",
            AssetFileName: "DeskCast.exe",
            AssetSizeBytes: 1024 * 1024,
            ExpectedSha256: new string('f', 64),
            ReleasePageUrl: "https://example.com",
            PublishedAtUtc: null);

        UpdateInstallResult result = await service.DownloadAndInstallAsync(
            update,
            restartMinimized: false,
            ct: cts.Token);

        Assert.False(result.Succeeded);
        Assert.False(File.Exists(exePath + ".new"));
        Assert.Equal("current-exe", await File.ReadAllTextAsync(exePath));
    }

    [Fact]
    public void ExecutableSwapper_RetriesWhenOldFileTemporarilyLocked_AndSucceeds()
    {
        string currentPath = Path.Combine(_tempDir, "DeskCast.exe");
        string newPath = Path.Combine(_tempDir, "DeskCast.exe.new");
        string oldPath = currentPath + ".old";
        File.WriteAllText(currentPath, "v1.1-exe");
        File.WriteAllText(newPath, "v1.2-exe");
        File.WriteAllText(oldPath, "stale-old");

        int deleteAttempts = 0;
        var swapper = new ExecutableSwapper(
            new AppLogger(_tempDir),
            retryDelaysMs: FastRetries,
            fileDelete: path =>
            {
                deleteAttempts++;
                if (deleteAttempts <= 2)
                {
                    throw new IOException("Файл временно занят антивирусом.");
                }

                File.Delete(path);
            });

        ExecutableSwapResult result = swapper.Swap(currentPath, newPath);

        Assert.Equal(3, deleteAttempts);
        Assert.Equal(oldPath, result.BackupExePath);
        Assert.Equal("v1.2-exe", File.ReadAllText(currentPath));
        Assert.Equal("v1.1-exe", File.ReadAllText(oldPath));
        Assert.False(File.Exists(newPath));
    }

    [Fact]
    public void ExecutableSwapper_OldFilePermanentlyLocked_FallsBackToUniquePidBackupName()
    {
        string currentPath = Path.Combine(_tempDir, "DeskCast.exe");
        string newPath = Path.Combine(_tempDir, "DeskCast.exe.new");
        string oldPath = currentPath + ".old";
        File.WriteAllText(currentPath, "v1.1-exe");
        File.WriteAllText(newPath, "v1.2-exe");
        File.WriteAllText(oldPath, "locked-old");

        var swapper = new ExecutableSwapper(
            new AppLogger(_tempDir),
            retryDelaysMs: FastRetries,
            fileDelete: path =>
            {
                if (string.Equals(path, oldPath, StringComparison.OrdinalIgnoreCase))
                {
                    throw new IOException("Постоянная блокировка .old");
                }

                File.Delete(path);
            });

        ExecutableSwapResult result = swapper.Swap(currentPath, newPath);

        Assert.NotEqual(oldPath, result.BackupExePath);
        Assert.Contains(".old.", result.BackupExePath, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("v1.2-exe", File.ReadAllText(currentPath));
        Assert.Equal("v1.1-exe", File.ReadAllText(result.BackupExePath));
    }

    [Fact]
    public void ExecutableSwapper_MoveNewFails_RestoresOriginalFromOldBackup()
    {
        string currentPath = Path.Combine(_tempDir, "DeskCast.exe");
        string newPath = Path.Combine(_tempDir, "DeskCast.exe.new");
        File.WriteAllText(currentPath, "v1.1-original");
        File.WriteAllText(newPath, "v1.2-new");

        var swapper = new ExecutableSwapper(
            new AppLogger(_tempDir),
            retryDelaysMs: FastRetries,
            fileMove: (src, dst) =>
            {
                if (string.Equals(src, newPath, StringComparison.OrdinalIgnoreCase))
                {
                    throw new IOException("Антивирус заблокировал .new");
                }

                File.Move(src, dst);
            });

        Assert.Throws<IOException>(() => swapper.Swap(currentPath, newPath));

        // Инвариант: исходный DeskCast.exe обязан быть восстановлен на диске.
        Assert.True(File.Exists(currentPath));
        Assert.Equal("v1.1-original", File.ReadAllText(currentPath));
        Assert.False(File.Exists(currentPath + ".old"));
    }

    [Fact]
    public async Task DownloadAndInstallAsync_ProcessStartFails_RollsBackExecutable_AndDoesNotCallPrepareForExit()
    {
        var logger = new AppLogger(_tempDir);
        var storage = new StorageService(logger, _tempDir);
        string exePath = Path.Combine(_tempDir, "DeskCast.exe");
        await File.WriteAllTextAsync(exePath, "v1.1-original");

        byte[] payload = Encoding.UTF8.GetBytes("v1.2-valid-binary");
        string expectedSha256 = Convert.ToHexString(SHA256.HashData(payload));

        var handler = new StubHttpMessageHandler((_, _) =>
        {
            var resp = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(payload)
            };
            resp.Content.Headers.ContentLength = payload.Length;
            return Task.FromResult(resp);
        });

        bool prepareForExitCalled = false;
        var swapper = new ExecutableSwapper(logger, retryDelaysMs: FastRetries, freeSpaceProvider: _ => 5_000_000_000);

        using var httpClient = new HttpClient(handler);
        using var service = new UpdateService(
            storage,
            logger,
            httpClient,
            currentVersion: "1.1.0",
            processPathProvider: () => exePath,
            executableSwapper: swapper,
            processStarter: _ => throw new Win32Exception("Заблокировано SmartScreen"));

        var update = new UpdateInfo(
            Version: "1.2.0",
            TagName: "v1.2.0",
            DisplayVersion: "v1.2.0",
            ReleaseNotes: "Notes",
            DownloadUrl: "https://example.com/DeskCast.exe",
            AssetFileName: "DeskCast.exe",
            AssetSizeBytes: payload.Length,
            ExpectedSha256: expectedSha256,
            ReleasePageUrl: "https://example.com",
            PublishedAtUtc: null);

        UpdateInstallResult result = await service.DownloadAndInstallAsync(
            update,
            restartMinimized: false,
            prepareForExitAsync: () =>
            {
                prepareForExitCalled = true;
                return Task.CompletedTask;
            });

        Assert.False(result.Succeeded);
        Assert.False(prepareForExitCalled);
        Assert.Contains("восстановлена", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        Assert.True(File.Exists(exePath));
        Assert.Equal("v1.1-original", await File.ReadAllTextAsync(exePath));
        Assert.False(File.Exists(exePath + ".old"));
        Assert.False(File.Exists(exePath + ".new"));
    }

    [Fact]
    public async Task DownloadAndInstallAsync_HappyPath_SwapsStartsProcessAndCallsPrepareForExit()
    {
        var logger = new AppLogger(_tempDir);
        var storage = new StorageService(logger, _tempDir);
        string exePath = Path.Combine(_tempDir, "DeskCast.exe");
        await File.WriteAllTextAsync(exePath, "v1.1-original");

        byte[] payload = Encoding.UTF8.GetBytes("v1.2-valid-binary");
        string expectedSha256 = Convert.ToHexString(SHA256.HashData(payload));

        var handler = new StubHttpMessageHandler((_, _) =>
        {
            var resp = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(payload)
            };
            resp.Content.Headers.ContentLength = payload.Length;
            return Task.FromResult(resp);
        });

        var callOrder = new List<string>();
        ProcessStartInfo? capturedStartInfo = null;
        var swapper = new ExecutableSwapper(logger, retryDelaysMs: FastRetries, freeSpaceProvider: _ => 5_000_000_000);

        using var httpClient = new HttpClient(handler);
        using var service = new UpdateService(
            storage,
            logger,
            httpClient,
            currentVersion: "1.1.0",
            processPathProvider: () => exePath,
            executableSwapper: swapper,
            processStarter: psi =>
            {
                capturedStartInfo = psi;
                callOrder.Add("ProcessStart");
            });

        var update = new UpdateInfo(
            Version: "1.2.0",
            TagName: "v1.2.0",
            DisplayVersion: "v1.2.0",
            ReleaseNotes: "Notes",
            DownloadUrl: "https://example.com/DeskCast.exe",
            AssetFileName: "DeskCast.exe",
            AssetSizeBytes: payload.Length,
            ExpectedSha256: expectedSha256,
            ReleasePageUrl: "https://example.com",
            PublishedAtUtc: null);

        UpdateInstallResult result = await service.DownloadAndInstallAsync(
            update,
            restartMinimized: true,
            prepareForExitAsync: () =>
            {
                callOrder.Add("PrepareForExit");
                return Task.CompletedTask;
            });

        Assert.True(result.Succeeded);
        Assert.Equal(["ProcessStart", "PrepareForExit"], callOrder);
        Assert.NotNull(capturedStartInfo);
        Assert.Equal("--updated --minimized", capturedStartInfo!.Arguments);
        Assert.Equal("v1.2-valid-binary", await File.ReadAllTextAsync(exePath));
        Assert.Equal("v1.1-original", await File.ReadAllTextAsync(exePath + ".old"));
    }

    [Fact]
    public void GetInstallBlockReason_MissingDirectory_ReturnsNoWritePermission()
    {
        var logger = new AppLogger(_tempDir);
        var storage = new StorageService(logger, _tempDir);
        string missingExe = Path.Combine(_tempDir, "NonExistentSubDir", "DeskCast.exe");

        using var service = new UpdateService(
            storage,
            logger,
            currentVersion: "1.1.0",
            processPathProvider: () => missingExe);

        Assert.Equal(UpdateInstallBlockReason.NoWritePermission, service.GetInstallBlockReason());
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
            => _responder = responder;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => _responder(request, cancellationToken);
    }

    private sealed class CancellableChunkStream : Stream
    {
        private readonly CancellationTokenSource _cts;
        private int _reads;

        public CancellableChunkStream(CancellationTokenSource cts) => _cts = cts;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => 1024 * 1024;
        public override long Position { get; set; }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            _reads++;
            if (_reads == 1)
            {
                buffer.Span[..16].Fill(0x42);
                _cts.Cancel();
                return ValueTask.FromResult(16);
            }

            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(0);
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class SpyStorageService : IStorageService
    {
        private readonly StorageService _inner;
        public int LoadSettingsCalls { get; private set; }

        public SpyStorageService(StorageService inner) => _inner = inner;

        public string DataDirectory => _inner.DataDirectory;

        public event Action<AppSettings>? SettingsChanged
        {
            add => _inner.SettingsChanged += value;
            remove => _inner.SettingsChanged -= value;
        }

        public PresetsFile LoadPresets() => _inner.LoadPresets();
        public void SavePresets(PresetsFile file) => _inner.SavePresets(file);

        public AppSettings LoadSettings()
        {
            LoadSettingsCalls++;
            return _inner.LoadSettings();
        }

        public void SaveSettings(AppSettings settings) => _inner.SaveSettings(settings);
        public AppSettings UpdateSettings(Action<AppSettings> mutate) => _inner.UpdateSettings(mutate);
        public Task ExportPresetsAsync(string filePath, IEnumerable<Preset> presets) => _inner.ExportPresetsAsync(filePath, presets);
        public Task<IReadOnlyList<Preset>> ImportPresetsAsync(string filePath) => _inner.ImportPresetsAsync(filePath);
    }
}
