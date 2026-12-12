using DeskCast.Core.Models;

namespace DeskCast.Core.Services.Interfaces;

/// <summary>
/// Сервис проверки, планирования, скачивания и безопасной установки обновлений DeskCast.
/// </summary>
public interface IUpdateService : IDisposable
{
    string CurrentVersion { get; }
    UpdateInfo? AvailableUpdate { get; }
    bool HasVisibleUpdate { get; }
    bool IsChecking { get; }

    event Action? AvailableUpdateChanged;
    event Action<UpdateInfo>? TrayNotificationRequested;

    void StartScheduler();
    void ReloadSettings(AppSettings settings);

    Task<UpdateCheckResult> CheckForUpdatesAsync(bool isManual, CancellationToken ct = default);

    UpdateInstallBlockReason GetInstallBlockReason(string? processPath = null);

    Task<UpdateInstallResult> DownloadAndInstallAsync(
        UpdateInfo update,
        bool restartMinimized,
        IProgress<UpdateDownloadProgress>? progress = null,
        Func<Task>? prepareForExitAsync = null,
        CancellationToken ct = default);

    void SkipVersion(string version);
    void MarkVersionNotified(string version);
}
