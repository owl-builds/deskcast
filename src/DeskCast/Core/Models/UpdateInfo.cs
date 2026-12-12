namespace DeskCast.Core.Models;

/// <summary>
/// Информация о доступном релизе DeskCast на GitHub.
/// </summary>
public sealed record UpdateInfo(
    string Version,
    string TagName,
    string DisplayVersion,
    string ReleaseNotes,
    string DownloadUrl,
    string AssetFileName,
    long AssetSizeBytes,
    string? ExpectedSha256,
    string ReleasePageUrl,
    DateTimeOffset? PublishedAtUtc);

/// <summary>
/// Итог проверки наличия обновлений.
/// </summary>
public enum UpdateCheckStatus
{
    UpToDate,
    UpdateAvailable,
    NotModified,
    Failed
}

/// <summary>
/// Результат проверки обновлений, возвращаемый сервисом.
/// </summary>
public sealed record UpdateCheckResult(
    UpdateCheckStatus Status,
    UpdateInfo? Update = null,
    string? ErrorMessage = null,
    bool IsSkippedByUser = false);

/// <summary>
/// Прогресс скачивания файла обновления.
/// </summary>
public readonly record struct UpdateDownloadProgress(long BytesReceived, long TotalBytes)
{
    public double ProgressPercent =>
        TotalBytes > 0
            ? Math.Clamp(BytesReceived * 100.0 / TotalBytes, 0, 100)
            : 0;
}

/// <summary>
/// Причина блокировки автоматической самозамены исполняемого файла.
/// </summary>
public enum UpdateInstallBlockReason
{
    None,
    DevelopmentBuild,
    NoWritePermission
}

/// <summary>
/// Результат скачивания и установки обновления.
/// </summary>
public sealed record UpdateInstallResult(
    bool Succeeded,
    UpdateInstallBlockReason BlockReason = UpdateInstallBlockReason.None,
    string? ErrorMessage = null);
