using System.Diagnostics;
using System.IO;
using DeskCast.Core.Models;
using DeskCast.Core.Services.Interfaces;

namespace DeskCast.Core.Services;

/// <summary>
/// Применение пресета: перемещение открытых окон, параллельный запуск отсутствующих (Win32 и UWP)
/// и потокобезопасный захват новых HWND без гонок.
/// </summary>
public sealed class PresetApplier : IPresetApplier
{
    private const int PollIntervalMs = 150;
    private const int ElectronSettleDelayMs = 250;

    private readonly IMonitorService _monitorService;
    private readonly IWindowEnumerator _windowEnumerator;
    private readonly IWindowMatcher _windowMatcher;
    private readonly IWindowManipulator _windowManipulator;
    private readonly IStorageService _storageService;
    private readonly IAppLogger _logger;
    private readonly IAudioDeviceService? _audioDeviceService;
    private readonly IPresetActionRunner? _actionRunner;

    public PresetApplier(
        IMonitorService monitorService,
        IWindowEnumerator windowEnumerator,
        IWindowMatcher windowMatcher,
        IWindowManipulator windowManipulator,
        IStorageService storageService,
        IAppLogger logger,
        IAudioDeviceService? audioDeviceService = null,
        IPresetActionRunner? actionRunner = null)
    {
        _monitorService = monitorService;
        _windowEnumerator = windowEnumerator;
        _windowMatcher = windowMatcher;
        _windowManipulator = windowManipulator;
        _storageService = storageService;
        _logger = logger;
        _audioDeviceService = audioDeviceService;
        _actionRunner = actionRunner;
    }

    public Task<PresetApplyResult> ApplyAsync(
        Preset preset,
        CancellationToken cancellationToken = default,
        nint anchorTopHwnd = 0)
    {
        var activeEntries = preset.Windows.Where(w => w.IsEnabled).ToList();
        var activeActions = preset.Actions?.Where(a => a.IsEnabled).ToList() ?? [];
        return Task.Run(
            () => ApplyInternalAsync(
                activeEntries,
                preset.ExtraWindowsPolicy,
                preset.AudioOutputDeviceId,
                preset.AudioOutputDeviceName,
                activeActions,
                anchorTopHwnd,
                cancellationToken),
            cancellationToken);
    }

    private async Task<PresetApplyResult> ApplyInternalAsync(
        IReadOnlyList<WindowSnapshot> activeEntries,
        ExtraWindowsPolicy extraWindowsPolicy,
        string? audioOutputDeviceId,
        string? audioOutputDeviceName,
        IReadOnlyList<PresetAction> activeActions,
        nint anchorTopHwnd,
        CancellationToken cancellationToken)
    {
        var result = new PresetApplyResult();

        if (!string.IsNullOrWhiteSpace(audioOutputDeviceId) && _audioDeviceService is not null)
        {
            if (_audioDeviceService.TrySetDefaultPlaybackDevice(audioOutputDeviceId, out string? audioError))
            {
                result.AudioSwitched = true;
                result.AudioDeviceName = audioOutputDeviceName;
            }
            else if (!string.IsNullOrWhiteSpace(audioError))
            {
                string label = string.IsNullOrWhiteSpace(audioOutputDeviceName)
                    ? audioError
                    : $"{audioOutputDeviceName}: {audioError}";
                result.FailedItems.Add(label);
            }
        }

        if (activeActions.Count > 0 && _actionRunner is not null)
        {
            PresetActionExecutionReport actionReport = _actionRunner.RunActions(activeActions);
            result.ActionsExecutedCount = actionReport.ExecutedCount;
            foreach (string err in actionReport.Errors)
            {
                result.FailedItems.Add(err);
            }
        }

        if (activeEntries.Count == 0)
        {
            return result;
        }

        var monitors = _monitorService.GetMonitors();
        if (monitors.Count == 0)
        {
            result.FailedItems.Add("Не обнаружено активных мониторов.");
            return result;
        }

        // При сопоставлении учитываем и свёрнутые открытые окна.
        var openWindows = _windowEnumerator.GetOpenWindows(includeMinimized: true);
        var matched = _windowMatcher.Match(activeEntries, openWindows);

        var claimLock = new object();
        var claimedHandles = new HashSet<nint>(openWindows.Select(w => w.Hwnd));
        var pendingLaunchEntries = new List<(WindowSnapshot Entry, int Index)>();
        var zOrderEntries = new List<(int ZOrder, int Index, nint Hwnd)>();

        for (int i = 0; i < activeEntries.Count; i++)
        {
            WindowSnapshot entry = activeEntries[i];
            cancellationToken.ThrowIfCancellationRequested();

            if (matched.TryGetValue(entry.Id, out OpenWindowInfo? existingWindow))
            {
                result.MatchedHandles.Add(existingWindow.Hwnd);

                if (existingWindow.IsElevated)
                {
                    result.SkippedElevatedCount++;
                    result.SkippedElevatedTitles.Add(entry.SummaryLabel);
                    _logger.Warn($"Пропущено окно с правами администратора (UIPI): {entry.SummaryLabel}");
                    continue;
                }

                await MoveMatchedWindowAsync(existingWindow.Hwnd, entry, monitors, result, cancellationToken).ConfigureAwait(false);
                lock (claimLock)
                {
                    zOrderEntries.Add((entry.ZOrder, i, existingWindow.Hwnd));
                }
            }
            else
            {
                pendingLaunchEntries.Add((entry, i));
            }
        }

        if (pendingLaunchEntries.Count > 0)
        {
            int timeoutMs = Math.Clamp(_storageService.LoadSettings().LaunchTimeoutMs, 2000, 60000);
            var launchTasks = pendingLaunchEntries.Select(item =>
                LaunchAndPlaceAsync(item.Entry, item.Index, monitors, claimedHandles, claimLock, zOrderEntries, timeoutMs, result, cancellationToken));
            await Task.WhenAll(launchTasks).ConfigureAwait(false);
        }

        ApplyExtraWindowsPolicy(extraWindowsPolicy, result, cancellationToken);

        if (zOrderEntries.Count > 0)
        {
            List<nint> orderedTopToBottom = zOrderEntries
                .OrderBy(x => x.ZOrder)
                .ThenBy(x => x.Index)
                .Select(x => x.Hwnd)
                .ToList();
            _windowManipulator.ApplyZOrder(orderedTopToBottom, anchorTopHwnd);
        }

        return result;
    }

    private void ApplyExtraWindowsPolicy(
        ExtraWindowsPolicy policy,
        PresetApplyResult result,
        CancellationToken cancellationToken)
    {
        if (policy == ExtraWindowsPolicy.Keep)
        {
            return;
        }

        var remainingOpen = _windowEnumerator.GetOpenWindows(includeMinimized: false);
        foreach (OpenWindowInfo window in remainingOpen)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (result.MatchedHandles.Contains(window.Hwnd))
            {
                continue;
            }

            string label = $"{window.ProcessName} — {window.Title}";
            if (window.IsElevated)
            {
                result.SkippedElevatedCount++;
                result.SkippedElevatedTitles.Add(label);
                _logger.Warn($"Пропущено лишнее окно с правами администратора (UIPI): {label}");
                continue;
            }

            WindowMoveStatus status = policy switch
            {
                ExtraWindowsPolicy.Minimize => _windowManipulator.MinimizeWindow(window.Hwnd),
                ExtraWindowsPolicy.Close => _windowManipulator.CloseWindow(window.Hwnd),
                _ => WindowMoveStatus.Success
            };

            switch (status)
            {
                case WindowMoveStatus.Success:
                    if (policy == ExtraWindowsPolicy.Minimize)
                    {
                        result.ExtraMinimizedCount++;
                    }
                    else if (policy == ExtraWindowsPolicy.Close)
                    {
                        result.ExtraClosedCount++;
                    }
                    _logger.Info($"Политика лишних окон ({policy}): обработано окно {label}.");
                    break;
                case WindowMoveStatus.AccessDenied:
                    result.SkippedElevatedCount++;
                    result.SkippedElevatedTitles.Add(label);
                    break;
                case WindowMoveStatus.Hung:
                    result.SkippedHungCount++;
                    result.SkippedHungTitles.Add(label);
                    break;
            }
        }
    }

    private async Task MoveMatchedWindowAsync(
        nint hwnd,
        WindowSnapshot entry,
        IReadOnlyList<MonitorInfo> monitors,
        PresetApplyResult result,
        CancellationToken cancellationToken)
    {
        MonitorInfo? targetMonitor = WindowRectMath.ResolveTargetMonitor(entry, monitors);
        if (targetMonitor is null)
        {
            result.FailedItems.Add($"Не найден монитор для {entry.SummaryLabel}");
            return;
        }

        WindowRect targetRect = WindowRectMath.AdaptRectToMonitor(entry, targetMonitor);
        WindowMoveStatus status = await _windowManipulator.MoveWindowAsync(
            hwnd,
            targetRect,
            targetMonitor,
            entry.WindowState,
            cancellationToken).ConfigureAwait(false);

        switch (status)
        {
            case WindowMoveStatus.Success:
                result.AppliedCount++;
                break;
            case WindowMoveStatus.AccessDenied:
                result.SkippedElevatedCount++;
                result.SkippedElevatedTitles.Add(entry.SummaryLabel);
                break;
            case WindowMoveStatus.Hung:
                result.SkippedHungCount++;
                result.SkippedHungTitles.Add(entry.SummaryLabel);
                break;
            default:
                result.FailedItems.Add($"Не удалось переместить: {entry.SummaryLabel}");
                break;
        }
    }

    private async Task LaunchAndPlaceAsync(
        WindowSnapshot entry,
        int entryIndex,
        IReadOnlyList<MonitorInfo> monitors,
        HashSet<nint> claimedHandles,
        object claimLock,
        List<(int ZOrder, int Index, nint Hwnd)> zOrderEntries,
        int timeoutMs,
        PresetApplyResult result,
        CancellationToken cancellationToken)
    {
        if (!TryStartProcess(entry, out string? startError))
        {
            lock (claimLock)
            {
                result.FailedItems.Add(startError ?? $"Не удалось запустить: {entry.SummaryLabel}");
            }
            return;
        }

        Stopwatch sw = Stopwatch.StartNew();
        OpenWindowInfo? appearedWindow = null;

        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var currentWindows = _windowEnumerator.GetOpenWindows(includeMinimized: false);
            lock (claimLock)
            {
                var candidates = currentWindows
                    .Where(w => !claimedHandles.Contains(w.Hwnd) && WindowMatcher.IsProcessMatch(entry, w))
                    .ToList();

                if (WindowTitleAnalyzer.IsBrowserProcess(entry.ProcessName) || entry.IsPrivateWindow)
                {
                    candidates = candidates
                        .Where(w => w.IsPrivateWindow == entry.IsPrivateWindow)
                        .ToList();
                }

                if (!string.IsNullOrWhiteSpace(entry.ExplorerPath))
                {
                    string expectedPath = WindowMatcher.NormalizeExplorerPath(entry.ExplorerPath);
                    appearedWindow = candidates.FirstOrDefault(w =>
                        !string.IsNullOrWhiteSpace(w.ExplorerPath) &&
                        string.Equals(
                            WindowMatcher.NormalizeExplorerPath(w.ExplorerPath),
                            expectedPath,
                            StringComparison.OrdinalIgnoreCase));
                }

                appearedWindow ??= candidates.FirstOrDefault();

                if (appearedWindow is not null)
                {
                    claimedHandles.Add(appearedWindow.Hwnd);
                    result.MatchedHandles.Add(appearedWindow.Hwnd);
                    zOrderEntries.Add((entry.ZOrder, entryIndex, appearedWindow.Hwnd));
                }
            }

            if (appearedWindow is not null)
            {
                break;
            }

            await Task.Delay(PollIntervalMs, cancellationToken).ConfigureAwait(false);
        }

        if (appearedWindow is null)
        {
            lock (claimLock)
            {
                result.FailedItems.Add($"Таймаут ожидания окна: {entry.SummaryLabel}");
            }
            _logger.Warn($"Таймаут ожидания окна ({timeoutMs} мс): {entry.SummaryLabel}");
            return;
        }

        MonitorInfo? targetMonitor = WindowRectMath.ResolveTargetMonitor(entry, monitors);
        if (targetMonitor is null)
        {
            return;
        }

        WindowRect targetRect = WindowRectMath.AdaptRectToMonitor(entry, targetMonitor);
        WindowMoveStatus status = await _windowManipulator.MoveWindowAsync(
            appearedWindow.Hwnd,
            targetRect,
            targetMonitor,
            entry.WindowState,
            cancellationToken).ConfigureAwait(false);

        // Повторная проверка спустя 250 мс: защита от Electron/IDE, восстанавливающих свои прошлые координаты.
        if (status == WindowMoveStatus.Success && entry.WindowState == SavedWindowState.Normal)
        {
            await Task.Delay(ElectronSettleDelayMs, cancellationToken).ConfigureAwait(false);
            var refreshed = _windowEnumerator.GetOpenWindows(includeMinimized: false)
                .FirstOrDefault(w => w.Hwnd == appearedWindow.Hwnd);
            if (refreshed is not null &&
                (Math.Abs(refreshed.VisibleBounds.Left - targetRect.Left) > 4 ||
                 Math.Abs(refreshed.VisibleBounds.Top - targetRect.Top) > 4 ||
                 Math.Abs(refreshed.VisibleBounds.Width - targetRect.Width) > 4 ||
                 Math.Abs(refreshed.VisibleBounds.Height - targetRect.Height) > 4))
            {
                await _windowManipulator.MoveWindowAsync(
                    appearedWindow.Hwnd,
                    targetRect,
                    targetMonitor,
                    entry.WindowState,
                    cancellationToken).ConfigureAwait(false);
            }
        }

        lock (claimLock)
        {
            switch (status)
            {
                case WindowMoveStatus.Success:
                    result.LaunchedCount++;
                    break;
                case WindowMoveStatus.AccessDenied:
                    result.SkippedElevatedCount++;
                    result.SkippedElevatedTitles.Add(entry.SummaryLabel);
                    break;
                case WindowMoveStatus.Hung:
                    result.SkippedHungCount++;
                    result.SkippedHungTitles.Add(entry.SummaryLabel);
                    break;
                default:
                    result.FailedItems.Add($"Ошибка размещения после запуска: {entry.SummaryLabel}");
                    break;
            }
        }
    }

    private bool TryStartProcess(WindowSnapshot entry, out string? error)
    {
        error = null;
        try
        {
            if (entry.IsUwp)
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = $"shell:AppsFolder\\{entry.AppUserModelId}",
                    UseShellExecute = true
                });
                return true;
            }

            if (!string.IsNullOrWhiteSpace(entry.ExplorerPath) &&
                (string.Equals(entry.ClassName, "CabinetWClass", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(entry.ProcessName, "explorer", StringComparison.OrdinalIgnoreCase)))
            {
                string cleanPath = entry.ExplorerPath.Replace("\"", string.Empty).Trim();
                if (cleanPath.Length > 3 && !cleanPath.StartsWith("::", StringComparison.Ordinal))
                {
                    cleanPath = cleanPath.TrimEnd('\\', '/');
                }

                string arguments = cleanPath.StartsWith("::", StringComparison.Ordinal)
                    ? $"shell:{cleanPath}"
                    : $"\"{cleanPath}\"";

                _logger.Info($"Запуск Проводника: explorer.exe {arguments} (ExplorerPath='{entry.ExplorerPath}').");

                Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = arguments,
                    UseShellExecute = true
                });
                return true;
            }

            if (string.IsNullOrWhiteSpace(entry.ProcessPath) || !File.Exists(entry.ProcessPath))
            {
                error = $"Файл не найден: {entry.ProcessPath}";
                return false;
            }

            var startInfo = new ProcessStartInfo
            {
                FileName = entry.ProcessPath,
                UseShellExecute = true
            };

            if (WindowTitleAnalyzer.IsBrowserProcess(entry.ProcessName))
            {
                startInfo.Arguments = WindowTitleAnalyzer.BuildBrowserLaunchArguments(
                    entry.ProcessName,
                    entry.ProcessProfile,
                    entry.IsPrivateWindow);
            }
            else if (!string.IsNullOrWhiteSpace(entry.ProcessProfile))
            {
                startInfo.Arguments = entry.ProcessProfile;
            }

            Process.Start(startInfo);
            return true;
        }
        catch (Exception ex)
        {
            _logger.Error($"Ошибка запуска {entry.SummaryLabel}", ex);
            error = $"Ошибка запуска {entry.ProcessName}: {ex.Message}";
            return false;
        }
    }
}
