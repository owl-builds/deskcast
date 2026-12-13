using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using DeskCast.Core.Models;
using DeskCast.Core.Services.Interfaces;

namespace DeskCast.Core.Services;

/// <summary>
/// Сервис автообновления через GitHub Releases API с проверкой SHA-256 и отказоустойчивой заменой exe.
/// </summary>
public sealed partial class UpdateService : IUpdateService
{
    public const string LatestReleaseApiUrl = "https://api.github.com/repos/owl-builds/deskcast/releases/latest";
    public const string ReleasesPageFallbackUrl = "https://github.com/owl-builds/deskcast/releases/latest";

    private static readonly TimeSpan DefaultApiTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan InitialCheckDelay = TimeSpan.FromSeconds(15);

    private readonly IStorageService _storageService;
    private readonly IAppLogger _logger;
    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;
    private readonly Func<string?> _processPathProvider;
    private readonly ExecutableSwapper _executableSwapper;
    private readonly Action<ProcessStartInfo> _processStarter;
    private readonly TimeSpan _apiTimeout;
    private readonly SemaphoreSlim _checkGate = new(1, 1);
    private readonly object _timerSync = new();

    private Timer? _schedulerTimer;
    private bool _schedulerStarted;
    private string? _cachedSkippedVersion;
    private bool _disposed;

    public string CurrentVersion { get; }
    public UpdateInfo? AvailableUpdate { get; private set; }
    public bool IsChecking { get; private set; }

    public bool HasVisibleUpdate
    {
        get
        {
            UpdateInfo? available = AvailableUpdate;
            if (available is null || !AppVersionInfo.IsNewer(available.Version, CurrentVersion))
            {
                return false;
            }

            string? skippedVersion = Volatile.Read(ref _cachedSkippedVersion);
            return !AppVersionInfo.AreSame(available.Version, skippedVersion);
        }
    }

    public event Action? AvailableUpdateChanged;
    public event Action<UpdateInfo>? TrayNotificationRequested;

    public UpdateService(
        IStorageService storageService,
        IAppLogger logger,
        HttpClient? httpClient = null,
        string? currentVersion = null,
        Func<string?>? processPathProvider = null,
        ExecutableSwapper? executableSwapper = null,
        Action<ProcessStartInfo>? processStarter = null,
        Func<string, long>? freeSpaceProvider = null,
        TimeSpan? apiTimeout = null)
    {
        _storageService = storageService;
        _logger = logger;
        CurrentVersion = string.IsNullOrWhiteSpace(currentVersion)
            ? AppVersionInfo.CurrentVersion
            : AppVersionInfo.Normalize(currentVersion);
        _processPathProvider = processPathProvider ?? (() => Environment.ProcessPath);
        _executableSwapper = executableSwapper ?? new ExecutableSwapper(logger, freeSpaceProvider: freeSpaceProvider);
        _processStarter = processStarter ?? (psi => Process.Start(psi));
        _apiTimeout = apiTimeout ?? DefaultApiTimeout;

        _cachedSkippedVersion = _storageService.LoadSettings().SkippedUpdateVersion;
        _storageService.SettingsChanged += OnSettingsChanged;

        if (httpClient is not null)
        {
            _httpClient = httpClient;
            _ownsHttpClient = false;
        }
        else
        {
            var handler = new SocketsHttpHandler
            {
                AutomaticDecompression = DecompressionMethods.All,
                PooledConnectionLifetime = TimeSpan.FromMinutes(2),
                DefaultProxyCredentials = CredentialCache.DefaultCredentials
            };
            _httpClient = new HttpClient(handler, disposeHandler: true)
            {
                Timeout = TimeSpan.FromMinutes(15)
            };
            _ownsHttpClient = true;
        }
    }

    private void OnSettingsChanged(AppSettings settings)
    {
        Volatile.Write(ref _cachedSkippedVersion, settings.SkippedUpdateVersion);
    }

    public void StartScheduler()
    {
        if (_disposed)
        {
            return;
        }

        lock (_timerSync)
        {
            if (_schedulerStarted)
            {
                return;
            }

            _schedulerStarted = true;
            AppSettings settings = _storageService.LoadSettings();
            ConfigureTimerLocked(settings, InitialCheckDelay);
        }
    }

    public void ReloadSettings(AppSettings settings)
    {
        if (_disposed)
        {
            return;
        }

        lock (_timerSync)
        {
            if (!_schedulerStarted)
            {
                return;
            }

            TimeSpan interval = GetInterval(settings);
            ConfigureTimerLocked(settings, interval);
        }
    }

    private void ConfigureTimerLocked(AppSettings settings, TimeSpan dueTime)
    {
        if (!settings.AutoCheckUpdatesEnabled)
        {
            _schedulerTimer?.Dispose();
            _schedulerTimer = null;
            return;
        }

        TimeSpan period = GetInterval(settings);
        if (_schedulerTimer is null)
        {
            _schedulerTimer = new Timer(OnSchedulerTick, null, dueTime, period);
        }
        else
        {
            _schedulerTimer.Change(dueTime, period);
        }
    }

    private static TimeSpan GetInterval(AppSettings settings)
    {
        int hours = AppSettings.AllowedUpdateCheckIntervalsHours.Contains(settings.UpdateCheckIntervalHours)
            ? settings.UpdateCheckIntervalHours
            : 6;
        return TimeSpan.FromHours(hours);
    }

    private async void OnSchedulerTick(object? state)
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            await CheckForUpdatesAsync(isManual: false).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.Warn($"Фоновая проверка обновлений завершилась с ошибкой: {ex.Message}");
        }
    }

    public async Task<UpdateCheckResult> CheckForUpdatesAsync(bool isManual, CancellationToken ct = default)
    {
        if (_disposed)
        {
            return new UpdateCheckResult(UpdateCheckStatus.Failed, ErrorMessage: "Сервис обновлений остановлен.");
        }

        await _checkGate.WaitAsync(ct).ConfigureAwait(false);
        IsChecking = true;

        try
        {
            AppSettings settings = _storageService.LoadSettings();

            using var request = new HttpRequestMessage(HttpMethod.Get, LatestReleaseApiUrl);
            request.Headers.UserAgent.ParseAdd($"DeskCast/{CurrentVersion}");
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));

            if (!isManual && !string.IsNullOrWhiteSpace(settings.UpdateCheckETag))
            {
                request.Headers.TryAddWithoutValidation("If-None-Match", settings.UpdateCheckETag);
            }

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(_apiTimeout);

            using HttpResponseMessage response = await _httpClient
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token)
                .ConfigureAwait(false);

            if (response.StatusCode == HttpStatusCode.NotModified)
            {
                return new UpdateCheckResult(UpdateCheckStatus.NotModified, AvailableUpdate);
            }

            if (!response.IsSuccessStatusCode)
            {
                string statusError = FormatHttpStatusError(response.StatusCode);
                _logger.Warn($"Проверка обновлений не удалась: {statusError}");
                return new UpdateCheckResult(UpdateCheckStatus.Failed, ErrorMessage: statusError);
            }

            string? mediaType = response.Content.Headers.ContentType?.MediaType;
            if (!string.IsNullOrWhiteSpace(mediaType) &&
                !mediaType.Contains("json", StringComparison.OrdinalIgnoreCase))
            {
                _logger.Warn($"Проверка обновлений отклонена: неожиданный Content-Type '{mediaType}'.");
                return new UpdateCheckResult(
                    UpdateCheckStatus.Failed,
                    ErrorMessage: "Сервер вернул неожиданный ответ вместо данных релиза (возможна страница авторизации сети или прокси).");
            }

            string? responseETag = response.Headers.ETag?.Tag;
            if (string.IsNullOrWhiteSpace(responseETag) &&
                response.Headers.TryGetValues("ETag", out IEnumerable<string>? etagValues))
            {
                responseETag = etagValues.FirstOrDefault();
            }

            string json = await response.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
            UpdateInfo? parsed = ParseReleaseJson(json);

            if (parsed is null || !AppVersionInfo.IsNewer(parsed.Version, CurrentVersion))
            {
                AvailableUpdate = null;
                UpdateStoredETag(settings.UpdateCheckETag, responseETag);
                AvailableUpdateChanged?.Invoke();
                return new UpdateCheckResult(UpdateCheckStatus.UpToDate);
            }

            AvailableUpdate = parsed;
            // Очищаем ETag при наличии новой версии, чтобы после перезапуска приложение не получило 304 вместо показа кнопки.
            UpdateStoredETag(settings.UpdateCheckETag, null);
            AvailableUpdateChanged?.Invoke();

            bool isSkipped = AppVersionInfo.AreSame(parsed.Version, Volatile.Read(ref _cachedSkippedVersion));
            if (!isManual && ShouldNotifyInTray(parsed, CurrentVersion, settings, isManual: false))
            {
                TrayNotificationRequested?.Invoke(parsed);
            }

            return new UpdateCheckResult(
                UpdateCheckStatus.UpdateAvailable,
                parsed,
                IsSkippedByUser: isSkipped);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            _logger.Warn("Превышен таймаут при проверке обновлений.");
            return new UpdateCheckResult(UpdateCheckStatus.Failed, ErrorMessage: "Не удалось дождаться ответа от GitHub.");
        }
        catch (OperationCanceledException)
        {
            return new UpdateCheckResult(UpdateCheckStatus.Failed, ErrorMessage: "Проверка обновлений отменена.");
        }
        catch (JsonException ex)
        {
            _logger.Warn($"Повреждённый JSON в ответе сервера обновлений: {ex.Message}");
            return new UpdateCheckResult(UpdateCheckStatus.Failed, ErrorMessage: "Получен повреждённый ответ от сервера обновлений.");
        }
        catch (Exception ex)
        {
            _logger.Warn($"Ошибка при проверке обновлений: {ex.Message}");
            return new UpdateCheckResult(UpdateCheckStatus.Failed, ErrorMessage: "Не удалось проверить обновления. Проверьте подключение к интернету.");
        }
        finally
        {
            IsChecking = false;
            _checkGate.Release();
        }
    }

    private static string FormatHttpStatusError(HttpStatusCode statusCode)
    {
        int code = (int)statusCode;
        if (statusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
        {
            return $"Превышен лимит запросов к GitHub API (статус {code}). Попробуйте позже.";
        }

        if (code >= 500)
        {
            return $"Сервер GitHub временно недоступен (статус {code}).";
        }

        return $"Сервер GitHub вернул статус {code}.";
    }

    private void UpdateStoredETag(string? currentETag, string? newETag)
    {
        if (string.Equals(currentETag, newETag, StringComparison.Ordinal))
        {
            return;
        }

        _storageService.UpdateSettings(s => s.UpdateCheckETag = newETag);
    }

    public UpdateInstallBlockReason GetInstallBlockReason(string? processPath = null)
    {
        string? exePath = processPath ?? _processPathProvider();
        if (string.IsNullOrWhiteSpace(exePath))
        {
            return UpdateInstallBlockReason.DevelopmentBuild;
        }

        string fileName = Path.GetFileName(exePath);
        if (string.Equals(fileName, "dotnet.exe", StringComparison.OrdinalIgnoreCase) ||
            exePath.Contains(@"\bin\Debug\", StringComparison.OrdinalIgnoreCase) ||
            exePath.Contains(@"\bin\Release\", StringComparison.OrdinalIgnoreCase))
        {
            return UpdateInstallBlockReason.DevelopmentBuild;
        }

        string? directory = Path.GetDirectoryName(exePath);
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
        {
            return UpdateInstallBlockReason.NoWritePermission;
        }

        string probePath = Path.Combine(directory, $".deskcast-write-test-{Guid.NewGuid():N}.tmp");
        try
        {
            using (FileStream fs = File.Create(probePath, 1, FileOptions.DeleteOnClose))
            {
                fs.WriteByte(0);
            }

            return UpdateInstallBlockReason.None;
        }
        catch (UnauthorizedAccessException)
        {
            return UpdateInstallBlockReason.NoWritePermission;
        }
        catch (IOException)
        {
            return UpdateInstallBlockReason.NoWritePermission;
        }
    }

    public async Task<UpdateInstallResult> DownloadAndInstallAsync(
        UpdateInfo update,
        bool restartMinimized,
        IProgress<UpdateDownloadProgress>? progress = null,
        Func<Task>? prepareForExitAsync = null,
        CancellationToken ct = default)
    {
        string? currentExePath = _processPathProvider();
        UpdateInstallBlockReason blockReason = GetInstallBlockReason(currentExePath);
        if (blockReason != UpdateInstallBlockReason.None)
        {
            string message = blockReason == UpdateInstallBlockReason.DevelopmentBuild
                ? "Автоматическое обновление недоступно в режиме разработки."
                : "Нет прав на запись в папку с программой. Откройте страницу загрузки и обновите файл вручную.";
            return new UpdateInstallResult(false, blockReason, message);
        }

        if (string.IsNullOrWhiteSpace(update.ExpectedSha256))
        {
            _logger.Error($"Обновление {update.DisplayVersion} отклонено: отсутствует контрольная сумма SHA-256.");
            return new UpdateInstallResult(
                false,
                ErrorMessage: "В описании релиза не найдена контрольная сумма SHA-256. Установка отменена из соображений безопасности.");
        }

        string exePath = currentExePath!;
        string newExePath = exePath + ".new";

        if (!_executableSwapper.HasEnoughFreeSpace(exePath, update.AssetSizeBytes, out long availableBytes, out long requiredBytes))
        {
            string requiredMb = FormatMegabytes(requiredBytes);
            string availableMb = FormatMegabytes(availableBytes);
            _logger.Warn($"Недостаточно свободного места для обновления {update.DisplayVersion}: требуется {requiredMb} МБ, доступно {availableMb} МБ.");
            return new UpdateInstallResult(
                false,
                ErrorMessage: $"Недостаточно свободного места на диске (требуется {requiredMb} МБ, доступно {availableMb} МБ). Освободите место и повторите попытку.");
        }

        ExecutableSwapResult? swapResult = null;
        try
        {
            await DownloadFileAsync(update.DownloadUrl, newExePath, update.AssetSizeBytes, progress, ct).ConfigureAwait(false);

            string actualHash = await ComputeSha256HexAsync(newExePath, ct).ConfigureAwait(false);
            if (!string.Equals(actualHash, update.ExpectedSha256, StringComparison.OrdinalIgnoreCase))
            {
                TryDeleteFile(newExePath, _logger);
                _logger.Error($"Контрольная сумма SHA-256 не совпала для {update.DisplayVersion}. Ожидалось: {update.ExpectedSha256}, получено: {actualHash}");
                return new UpdateInstallResult(
                    false,
                    ErrorMessage: "Загруженный файл повреждён или не прошёл проверку подлинности (SHA-256 не совпал).");
            }

            swapResult = _executableSwapper.Swap(exePath, newExePath);

            // Запускаем новый процесс ДО освобождения сервисов/трея текущего процесса:
            // новый процесс (--updated) ждёт освобождения Single-Instance Mutex до 5 сек,
            // а при сбое Process.Start текущий экземпляр останется полностью рабочим после отката.
            string arguments = restartMinimized ? "--updated --minimized" : "--updated";
            var startInfo = new ProcessStartInfo
            {
                FileName = exePath,
                Arguments = arguments,
                WorkingDirectory = Path.GetDirectoryName(exePath) ?? string.Empty,
                UseShellExecute = true
            };

            try
            {
                _processStarter(startInfo);
            }
            catch (Exception startEx)
            {
                _logger.Error($"Не удалось запустить обновлённый исполняемый файл {exePath}", startEx);
                bool rolledBack = _executableSwapper.TryRollback(exePath, swapResult.BackupExePath);
                TryDeleteFile(newExePath, _logger);

                string rollbackMessage = rolledBack
                    ? $"Не удалось запустить обновлённый файл ({startEx.Message}). Предыдущая версия DeskCast восстановлена. Попробуйте обновить вручную со страницы GitHub."
                    : $"Не удалось запустить обновлённый файл ({startEx.Message}) и выполнить автоматический откат. Откройте папку с программой и восстановите файл {Path.GetFileName(swapResult.BackupExePath)}.";
                return new UpdateInstallResult(false, ErrorMessage: rollbackMessage);
            }

            if (prepareForExitAsync is not null)
            {
                await prepareForExitAsync().ConfigureAwait(false);
            }

            return new UpdateInstallResult(true);
        }
        catch (OperationCanceledException)
        {
            TryDeleteFile(newExePath, _logger);
            return new UpdateInstallResult(false, ErrorMessage: "Загрузка обновления отменена.");
        }
        catch (Exception ex)
        {
            TryDeleteFile(newExePath, _logger);
            _logger.Error($"Ошибка при установке обновления {update.DisplayVersion}", ex);
            return new UpdateInstallResult(false, ErrorMessage: $"Не удалось установить обновление: {ex.Message}");
        }
    }

    private static string FormatMegabytes(long bytes) =>
        (bytes / (1024.0 * 1024.0)).ToString("0.0", CultureInfo.GetCultureInfo("ru-RU"));

    private async Task DownloadFileAsync(
        string downloadUrl,
        string destinationPath,
        long fallbackTotalBytes,
        IProgress<UpdateDownloadProgress>? progress,
        CancellationToken ct)
    {
        TryDeleteFile(destinationPath, _logger);

        using var request = new HttpRequestMessage(HttpMethod.Get, downloadUrl);
        request.Headers.UserAgent.ParseAdd($"DeskCast/{CurrentVersion}");

        using HttpResponseMessage response = await _httpClient
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct)
            .ConfigureAwait(false);

        response.EnsureSuccessStatusCode();

        long totalBytes = response.Content.Headers.ContentLength ?? fallbackTotalBytes;
        long bytesReadTotal = 0;

        await using Stream contentStream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using (var fileStream = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
        {
            byte[] buffer = new byte[81920];
            while (true)
            {
                int read = await contentStream.ReadAsync(buffer, ct).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                await fileStream.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                bytesReadTotal += read;
                progress?.Report(new UpdateDownloadProgress(bytesReadTotal, totalBytes));
            }
        }
    }

    public static async Task<string> ComputeSha256HexAsync(string filePath, CancellationToken ct = default)
    {
        await using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        byte[] hash = await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false);
        return Convert.ToHexString(hash);
    }

    /// <summary>
    /// Атомарно заменяет текущий исполняемый файл скачанным (.new -> текущий, текущий -> .old) с ретраями и откатом при сбое.
    /// </summary>
    public static void SwapExecutableFiles(string currentExePath, string newExePath)
    {
        new ExecutableSwapper().Swap(currentExePath, newExePath);
    }

    public void SkipVersion(string version)
    {
        string normalized = AppVersionInfo.Normalize(version);
        if (string.IsNullOrWhiteSpace(normalized))
        {
            return;
        }

        _storageService.UpdateSettings(s => s.SkippedUpdateVersion = normalized);
        Volatile.Write(ref _cachedSkippedVersion, normalized);
        AvailableUpdateChanged?.Invoke();
    }

    public void MarkVersionNotified(string version)
    {
        string normalized = AppVersionInfo.Normalize(version);
        if (string.IsNullOrWhiteSpace(normalized))
        {
            return;
        }

        _storageService.UpdateSettings(s =>
        {
            if (!AppVersionInfo.AreSame(s.LastNotifiedUpdateVersion, normalized))
            {
                s.LastNotifiedUpdateVersion = normalized;
            }
        });
    }

    public static bool ShouldNotifyInTray(
        UpdateInfo? update,
        string currentVersion,
        AppSettings settings,
        bool isManual)
    {
        if (isManual || update is null)
        {
            return false;
        }

        if (!AppVersionInfo.IsNewer(update.Version, currentVersion))
        {
            return false;
        }

        if (AppVersionInfo.AreSame(update.Version, settings.SkippedUpdateVersion))
        {
            return false;
        }

        if (AppVersionInfo.AreSame(update.Version, settings.LastNotifiedUpdateVersion))
        {
            return false;
        }

        return true;
    }

    /// <summary>
    /// Разбирает JSON-ответ GitHub Releases API, игнорируя черновики и пререлизы.
    /// </summary>
    public static UpdateInfo? ParseReleaseJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        if (GetBoolProperty(root, "draft") || GetBoolProperty(root, "prerelease"))
        {
            return null;
        }

        string? tagName = GetStringProperty(root, "tag_name");
        if (!AppVersionInfo.TryParse(tagName, out _))
        {
            return null;
        }

        string normalizedVersion = AppVersionInfo.Normalize(tagName);
        string body = GetStringProperty(root, "body") ?? string.Empty;
        string releasePageUrl = GetStringProperty(root, "html_url") ?? ReleasesPageFallbackUrl;

        DateTimeOffset? publishedAt = null;
        if (DateTimeOffset.TryParse(GetStringProperty(root, "published_at"), out DateTimeOffset parsedDate))
        {
            publishedAt = parsedDate;
        }

        if (!root.TryGetProperty("assets", out JsonElement assetsElem) || assetsElem.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        SelectedAsset? targetAsset = SelectTargetExecutableAsset(assetsElem);
        if (targetAsset is null)
        {
            return null;
        }

        string? sha256 = ExtractSha256(targetAsset.Digest, body);
        string notes = FormatReleaseNotes(body);

        return new UpdateInfo(
            Version: normalizedVersion,
            TagName: tagName!,
            DisplayVersion: $"v{normalizedVersion}",
            ReleaseNotes: notes,
            DownloadUrl: targetAsset.DownloadUrl,
            AssetFileName: targetAsset.Name,
            AssetSizeBytes: targetAsset.Size,
            ExpectedSha256: sha256,
            ReleasePageUrl: releasePageUrl,
            PublishedAtUtc: publishedAt);
    }

    private sealed record SelectedAsset(string Name, string DownloadUrl, long Size, string? Digest);

    private static SelectedAsset? SelectTargetExecutableAsset(JsonElement assetsElem)
    {
        var candidates = new List<SelectedAsset>();
        foreach (JsonElement asset in assetsElem.EnumerateArray())
        {
            if (asset.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            string? name = GetStringProperty(asset, "name");
            string? url = GetStringProperty(asset, "browser_download_url");
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(url))
            {
                continue;
            }

            if (!name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            long size = asset.TryGetProperty("size", out JsonElement sizeElem) && sizeElem.TryGetInt64(out long s)
                ? s
                : 0;
            string? digest = GetStringProperty(asset, "digest");

            candidates.Add(new SelectedAsset(name, url, size, digest));
        }

        if (candidates.Count == 0)
        {
            return null;
        }

        // Приоритетно ищем ровно DeskCast.exe, затем любой не-lite exe DeskCast, затем первый .exe ассет.
        return candidates.FirstOrDefault(a => string.Equals(a.Name, "DeskCast.exe", StringComparison.OrdinalIgnoreCase))
            ?? candidates.FirstOrDefault(a =>
                a.Name.StartsWith("DeskCast", StringComparison.OrdinalIgnoreCase) &&
                !a.Name.Contains("lite", StringComparison.OrdinalIgnoreCase))
            ?? candidates[0];
    }

    private static string? ExtractSha256(string? assetDigest, string releaseBody)
    {
        if (!string.IsNullOrWhiteSpace(assetDigest))
        {
            Match digestMatch = Sha256DigestRegex().Match(assetDigest.Trim());
            if (digestMatch.Success)
            {
                return digestMatch.Groups[1].Value.ToUpperInvariant();
            }
        }

        if (!string.IsNullOrWhiteSpace(releaseBody))
        {
            Match bodyMatch = Sha256BodyRegex().Match(releaseBody);
            if (bodyMatch.Success)
            {
                return bodyMatch.Groups[1].Value.ToUpperInvariant();
            }
        }

        return null;
    }

    /// <summary>
    /// Превращает Markdown-описание релиза в чистый человекочитаемый список изменений для UI.
    /// </summary>
    public static string FormatReleaseNotes(string? body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return "Список изменений не указан.";
        }

        string[] rawLines = body.Replace("\r\n", "\n").Split('\n');
        var resultLines = new List<string>();
        bool skipChecksumSection = false;

        foreach (string rawLine in rawLines)
        {
            string line = rawLine.Trim();
            if (string.IsNullOrWhiteSpace(line))
            {
                if (resultLines.Count > 0 && !string.IsNullOrEmpty(resultLines[^1]))
                {
                    resultLines.Add(string.Empty);
                }
                continue;
            }

            if (line.StartsWith('#'))
            {
                string heading = line.TrimStart('#', ' ');
                if (heading.Contains("Проверка и контрольная сумма", StringComparison.OrdinalIgnoreCase) ||
                    heading.Contains("Скачивание", StringComparison.OrdinalIgnoreCase))
                {
                    skipChecksumSection = true;
                    continue;
                }

                skipChecksumSection = false;
                resultLines.Add(CleanMarkdownInline(heading));
                continue;
            }

            if (skipChecksumSection)
            {
                continue;
            }

            if (line.StartsWith("- ", StringComparison.Ordinal) || line.StartsWith("* ", StringComparison.Ordinal))
            {
                string bulletText = CleanMarkdownInline(line[2..].Trim());
                if (!string.IsNullOrWhiteSpace(bulletText))
                {
                    resultLines.Add($"• {bulletText}");
                }
                continue;
            }

            string cleaned = CleanMarkdownInline(line);
            if (!string.IsNullOrWhiteSpace(cleaned))
            {
                resultLines.Add(cleaned);
            }
        }

        while (resultLines.Count > 0 && string.IsNullOrEmpty(resultLines[^1]))
        {
            resultLines.RemoveAt(resultLines.Count - 1);
        }

        return resultLines.Count == 0
            ? "Список изменений не указан."
            : string.Join(Environment.NewLine, resultLines);
    }

    private static string CleanMarkdownInline(string text)
    {
        string cleaned = MarkdownLinkRegex().Replace(text, "$1");
        cleaned = cleaned.Replace("**", string.Empty)
                         .Replace("__", string.Empty)
                         .Replace("`", string.Empty);
        return cleaned.Trim();
    }

    private static bool GetBoolProperty(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out JsonElement val) && val.ValueKind == JsonValueKind.True;

    private static string? GetStringProperty(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out JsonElement val) && val.ValueKind == JsonValueKind.String
            ? val.GetString()
            : null;

    private static void TryDeleteFile(string path, IAppLogger logger)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex)
        {
            logger.Warn($"Не удалось удалить временный файл {Path.GetFileName(path)}: {ex.Message}");
        }
    }

    [GeneratedRegex(@"^sha256:([0-9a-fA-F]{64})$", RegexOptions.Compiled | RegexOptions.IgnoreCase)]
    private static partial Regex Sha256DigestRegex();

    [GeneratedRegex(@"SHA-256\s*:\s*[\*`\s]*([0-9a-fA-F]{64})", RegexOptions.Compiled | RegexOptions.IgnoreCase)]
    private static partial Regex Sha256BodyRegex();

    [GeneratedRegex(@"\[([^\]]+)\]\([^\)]+\)", RegexOptions.Compiled)]
    private static partial Regex MarkdownLinkRegex();

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _storageService.SettingsChanged -= OnSettingsChanged;

        lock (_timerSync)
        {
            _schedulerTimer?.Dispose();
            _schedulerTimer = null;
        }

        _checkGate.Dispose();
        if (_ownsHttpClient)
        {
            _httpClient.Dispose();
        }
    }
}
