using System.IO;
using DeskCast.Core.Services.Interfaces;

namespace DeskCast.Core.Services;

/// <summary>
/// Итог успешной замены исполняемого файла с указанием фактического пути резервной копии.
/// </summary>
public sealed record ExecutableSwapResult(string CurrentExePath, string BackupExePath);

/// <summary>
/// Отказоустойчивая замена исполняемого файла (.new -> текущий, текущий -> .old)
/// с проверкой свободного места, ретраями при блокировке антивирусом и аварийным откатом.
/// </summary>
public sealed class ExecutableSwapper
{
    public const long MinRequiredSpaceFloorBytes = 80_000_000;

    // 6 попыток (1 начальная + 5 повторов с экспоненциальной задержкой 100 -> 500 мс).
    private static readonly int[] DefaultRetryDelaysMs = [100, 150, 225, 325, 500];

    private readonly IAppLogger? _logger;
    private readonly int[] _retryDelaysMs;
    private readonly Action<string, string> _fileMove;
    private readonly Action<string> _fileDelete;
    private readonly Func<string, bool> _fileExists;
    private readonly Func<string, long>? _freeSpaceProvider;

    public ExecutableSwapper(
        IAppLogger? logger = null,
        int[]? retryDelaysMs = null,
        Action<string, string>? fileMove = null,
        Action<string>? fileDelete = null,
        Func<string, bool>? fileExists = null,
        Func<string, long>? freeSpaceProvider = null)
    {
        _logger = logger;
        _retryDelaysMs = retryDelaysMs ?? DefaultRetryDelaysMs;
        _fileMove = fileMove ?? ((src, dst) => File.Move(src, dst));
        _fileDelete = fileDelete ?? File.Delete;
        _fileExists = fileExists ?? File.Exists;
        _freeSpaceProvider = freeSpaceProvider;
    }

    /// <summary>
    /// Проверяет, достаточно ли свободного места на томе для скачивания и безопасной замены исполняемого файла.
    /// Требуется минимум 2x от max(assetSizeBytes, 80 МБ).
    /// </summary>
    public bool HasEnoughFreeSpace(
        string targetExePath,
        long assetSizeBytes,
        out long availableBytes,
        out long requiredBytes)
    {
        requiredBytes = Math.Max(assetSizeBytes, MinRequiredSpaceFloorBytes) * 2;

        try
        {
            string fullPath = Path.GetFullPath(targetExePath);
            string? root = Path.GetPathRoot(fullPath);

            if (_freeSpaceProvider is not null)
            {
                availableBytes = _freeSpaceProvider(root ?? fullPath);
                return availableBytes >= requiredBytes;
            }

            if (string.IsNullOrWhiteSpace(root) || root.StartsWith(@"\\", StringComparison.Ordinal))
            {
                availableBytes = long.MaxValue;
                return true;
            }

            var driveInfo = new DriveInfo(root);
            availableBytes = driveInfo.AvailableFreeSpace;
            return availableBytes >= requiredBytes;
        }
        catch (Exception ex)
        {
            _logger?.Warn($"Не удалось проверить свободное место на диске для {targetExePath}: {ex.Message}");
            availableBytes = long.MaxValue;
            return true;
        }
    }

    /// <summary>
    /// Атомарно заменяет текущий исполняемый файл новым с ретраями и автоматическим откатом при ошибке.
    /// </summary>
    public ExecutableSwapResult Swap(string currentExePath, string newExePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(currentExePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(newExePath);

        string backupPath = currentExePath + ".old";
        if (_fileExists(backupPath))
        {
            try
            {
                ExecuteWithRetry(
                    () =>
                    {
                        if (_fileExists(backupPath))
                        {
                            _fileDelete(backupPath);
                        }
                    },
                    $"удаление предыдущей резервной копии {Path.GetFileName(backupPath)}");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                backupPath = ResolveUniqueBackupPath(currentExePath);
                _logger?.Warn(
                    $"Файл {Path.GetFileName(currentExePath)}.old заблокирован ({ex.Message}); " +
                    $"используется альтернативный путь резервной копии {Path.GetFileName(backupPath)}.");
            }
        }

        ExecuteWithRetry(
            () => _fileMove(currentExePath, backupPath),
            $"перемещение {Path.GetFileName(currentExePath)} в {Path.GetFileName(backupPath)}");

        try
        {
            ExecuteWithRetry(
                () => _fileMove(newExePath, currentExePath),
                $"перемещение {Path.GetFileName(newExePath)} на место {Path.GetFileName(currentExePath)}");
        }
        catch (Exception moveNewEx)
        {
            _logger?.Warn(
                $"Ошибка перемещения нового исполняемого файла ({moveNewEx.Message}). " +
                $"Выполняем откат из {Path.GetFileName(backupPath)}.");

            if (!TryRollback(currentExePath, backupPath))
            {
                _logger?.Error(
                    $"Не удалось автоматически восстановить {currentExePath} из {backupPath}.",
                    moveNewEx);
            }

            throw;
        }

        return new ExecutableSwapResult(currentExePath, backupPath);
    }

    /// <summary>
    /// Восстанавливает исходный исполняемый файл из резервной копии .old (в том числе после сбоя Process.Start).
    /// </summary>
    public bool TryRollback(string currentExePath, string backupExePath)
    {
        if (string.IsNullOrWhiteSpace(currentExePath) ||
            string.IsNullOrWhiteSpace(backupExePath) ||
            !_fileExists(backupExePath))
        {
            return false;
        }

        if (_fileExists(currentExePath))
        {
            bool cleared = TryRemoveOrQuarantineFailedTarget(currentExePath);
            if (!cleared)
            {
                return false;
            }
        }

        try
        {
            ExecuteWithRetry(
                () => _fileMove(backupExePath, currentExePath),
                $"откат {Path.GetFileName(backupExePath)} -> {Path.GetFileName(currentExePath)}");
            _logger?.Info($"Исходный файл {Path.GetFileName(currentExePath)} восстановлен из резервной копии.");
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger?.Error($"Аварийный откат {backupExePath} -> {currentExePath} завершился ошибкой", ex);
            return false;
        }
    }

    private bool TryRemoveOrQuarantineFailedTarget(string targetPath)
    {
        try
        {
            ExecuteWithRetry(
                () =>
                {
                    if (_fileExists(targetPath))
                    {
                        _fileDelete(targetPath);
                    }
                },
                $"удаление сбойного файла {Path.GetFileName(targetPath)} перед откатом");
            return true;
        }
        catch (Exception deleteEx) when (deleteEx is IOException or UnauthorizedAccessException)
        {
            string quarantinePath = $"{targetPath}.failed.{Guid.NewGuid().ToString("N")[..8]}";
            try
            {
                ExecuteWithRetry(
                    () => _fileMove(targetPath, quarantinePath),
                    $"переименование сбойного файла в {Path.GetFileName(quarantinePath)}");
                return true;
            }
            catch (Exception moveEx) when (moveEx is IOException or UnauthorizedAccessException)
            {
                _logger?.Error(
                    $"Не удалось освободить путь {targetPath} для отката (удаление: {deleteEx.Message}; переименование: {moveEx.Message}).",
                    moveEx);
                return false;
            }
        }
    }

    private string ResolveUniqueBackupPath(string currentExePath)
    {
        string pidCandidate = $"{currentExePath}.old.{Environment.ProcessId}";
        if (!_fileExists(pidCandidate))
        {
            return pidCandidate;
        }

        return $"{currentExePath}.old.{Environment.ProcessId}.{Guid.NewGuid().ToString("N")[..6]}";
    }

    private void ExecuteWithRetry(Action operation, string operationDescription)
    {
        int totalAttempts = _retryDelaysMs.Length + 1;
        for (int attempt = 0; attempt < totalAttempts; attempt++)
        {
            try
            {
                operation();
                return;
            }
            catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) && attempt < _retryDelaysMs.Length)
            {
                int delayMs = _retryDelaysMs[attempt];
                _logger?.Warn(
                    $"Попытка {attempt + 1}/{totalAttempts} ({operationDescription}) не удалась: {ex.Message}. " +
                    $"Повтор через {delayMs} мс.");

                if (delayMs > 0)
                {
                    Thread.Sleep(delayMs);
                }
            }
        }
    }
}
