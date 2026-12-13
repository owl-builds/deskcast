using System.Diagnostics;
using System.IO;
using DeskCast.Core.Models;
using DeskCast.Core.Services.Interfaces;
using Microsoft.Extensions.DependencyInjection;

namespace DeskCast.Core.Services;

/// <summary>
/// Применение пресета: перемещение открытых окон, запуск отсутствующих (Win32 и UWP)
/// с единым циклом поллинга и потокобезопасным захватом новых HWND без гонок.
/// </summary>
public sealed class PresetApplier : IPresetApplier
{
    private const int DefaultPollIntervalMs = 150;
    private const int DefaultElectronSettleDelayMs = 250;

    private readonly IMonitorService _monitorService;
    private readonly IWindowEnumerator _windowEnumerator;
    private readonly IWindowMatcher _windowMatcher;
    private readonly IWindowManipulator _windowManipulator;
    private readonly IStorageService _storageService;
    private readonly IAppLogger _logger;
    private readonly IAudioDeviceService? _audioDeviceService;
    private readonly IPresetActionRunner? _actionRunner;
    private readonly Func<WindowSnapshot, (bool Started, string? Error)>? _processStarter;
    private readonly int _pollIntervalMs;
    private readonly int _electronSettleDelayMs;

    [ActivatorUtilitiesConstructor]
    public PresetApplier(
        IMonitorService monitorService,
        IWindowEnumerator windowEnumerator,
        IWindowMatcher windowMatcher,
        IWindowManipulator windowManipulator,
        IStorageService storageService,
        IAppLogger logger,
        IAudioDeviceService? audioDeviceService = null,
        IPresetActionRunner? actionRunner = null)
        : this(
            monitorService,
            windowEnumerator,
            windowMatcher,
            windowManipulator,
            storageService,
            logger,
            audioDeviceService,
            actionRunner,
            processStarter: null,
            pollIntervalMs: DefaultPollIntervalMs,
            electronSettleDelayMs: DefaultElectronSettleDelayMs)
    {
    }

    public PresetApplier(
        IMonitorService monitorService,
        IWindowEnumerator windowEnumerator,
        IWindowMatcher windowMatcher,
        IWindowManipulator windowManipulator,
        IStorageService storageService,
        IAppLogger logger,
        IAudioDeviceService? audioDeviceService,
        IPresetActionRunner? actionRunner,
        Func<WindowSnapshot, (bool Started, string? Error)>? processStarter,
        int pollIntervalMs = DefaultPollIntervalMs,
        int electronSettleDelayMs = DefaultElectronSettleDelayMs)
    {
        _monitorService = monitorService;
        _windowEnumerator = windowEnumerator;
        _windowMatcher = windowMatcher;
        _windowManipulator = windowManipulator;
        _storageService = storageService;
        _logger = logger;
        _audioDeviceService = audioDeviceService;
        _actionRunner = actionRunner;
        _processStarter = processStarter;
        _pollIntervalMs = Math.Clamp(pollIntervalMs, 1, 1000);
        _electronSettleDelayMs = Math.Clamp(electronSettleDelayMs, 0, 2000);
    }

    public Task<PresetApplyResult> ApplyAsync(
        Preset preset,
        CancellationToken cancellationToken = default,
        nint anchorTopHwnd = 0,
        IProgress<(int Done, int Total)>? progress = null,
        bool launchMissingApps = true)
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
                progress,
                launchMissingApps,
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
        IProgress<(int Done, int Total)>? progress,
        bool launchMissingApps,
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

        int totalCount = activeEntries.Count;
        int doneCount = 0;
        progress?.Report((0, totalCount));

        // При сопоставлении учитываем и свёрнутые открытые окна.
        bool presetHasExplorer = activeEntries.Any(IsExplorerEntry);
        var openWindows = _windowEnumerator.GetOpenWindows(includeMinimized: true, resolveExplorerPaths: presetHasExplorer);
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
                    ReportProgress(progress, ref doneCount, totalCount);
                    continue;
                }

                await MoveMatchedWindowAsync(existingWindow.Hwnd, entry, monitors, result, cancellationToken).ConfigureAwait(false);
                lock (claimLock)
                {
                    zOrderEntries.Add((entry.ZOrder, i, existingWindow.Hwnd));
                }

                ReportProgress(progress, ref doneCount, totalCount);
            }
            else
            {
                pendingLaunchEntries.Add((entry, i));
            }
        }

        if (pendingLaunchEntries.Count > 0)
        {
            if (launchMissingApps)
            {
                int timeoutMs = Math.Clamp(_storageService.LoadSettings().LaunchTimeoutMs, 2000, 60000);
                await LaunchAndPlacePendingAsync(
                    pendingLaunchEntries,
                    monitors,
                    claimedHandles,
                    claimLock,
                    zOrderEntries,
                    timeoutMs,
                    result,
                    progress,
                    () => ReportProgress(progress, ref doneCount, totalCount),
                    cancellationToken).ConfigureAwait(false);
            }
            else
            {
                _logger.Info($"Автовосстановление: пропущен запуск {pendingLaunchEntries.Count} закрытых приложений.");
                for (int i = 0; i < pendingLaunchEntries.Count; i++)
                {
                    ReportProgress(progress, ref doneCount, totalCount);
                }
            }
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

        var remainingOpen = _windowEnumerator.GetOpenWindows(includeMinimized: false, resolveExplorerPaths: false);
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

    /// <summary>
    /// Запускает отсутствующие приложения и ожидает появления их окон в едином цикле поллинга,
    /// исключая многократный вызов GetOpenWindows и лишний обход IShellWindows.
    /// </summary>
    private async Task LaunchAndPlacePendingAsync(
        IReadOnlyList<(WindowSnapshot Entry, int Index)> pendingEntries,
        IReadOnlyList<MonitorInfo> monitors,
        HashSet<nint> claimedHandles,
        object claimLock,
        List<(int ZOrder, int Index, nint Hwnd)> zOrderEntries,
        int timeoutMs,
        PresetApplyResult result,
        IProgress<(int Done, int Total)>? progress,
        Action markItemDone,
        CancellationToken cancellationToken)
    {
        var waiting = new List<(WindowSnapshot Entry, int Index)>(pendingEntries.Count);

        foreach ((WindowSnapshot entry, int index) in pendingEntries)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!StartProcess(entry, out string? startError))
            {
                lock (claimLock)
                {
                    result.FailedItems.Add(startError ?? $"Не удалось запустить: {entry.SummaryLabel}");
                }

                markItemDone();
                continue;
            }

            waiting.Add((entry, index));
        }

        if (waiting.Count == 0)
        {
            return;
        }

        var placementTasks = new List<Task>(waiting.Count);
        var sw = Stopwatch.StartNew();

        while (waiting.Count > 0 && sw.ElapsedMilliseconds < timeoutMs)
        {
            cancellationToken.ThrowIfCancellationRequested();

            bool needExplorerPaths = waiting.Any(item => IsExplorerEntry(item.Entry));
            var currentWindows = _windowEnumerator.GetOpenWindows(
                includeMinimized: false,
                resolveExplorerPaths: needExplorerPaths);

            var claimedOnThisTick = new List<(WindowSnapshot Entry, int Index, OpenWindowInfo Window)>();

            lock (claimLock)
            {
                for (int wIdx = waiting.Count - 1; wIdx >= 0; wIdx--)
                {
                    (WindowSnapshot entry, int entryIndex) = waiting[wIdx];
                    OpenWindowInfo? appeared = FindMatchingCandidate(entry, currentWindows, claimedHandles);
                    if (appeared is null)
                    {
                        continue;
                    }

                    claimedHandles.Add(appeared.Hwnd);
                    result.MatchedHandles.Add(appeared.Hwnd);
                    zOrderEntries.Add((entry.ZOrder, entryIndex, appeared.Hwnd));
                    waiting.RemoveAt(wIdx);
                    claimedOnThisTick.Add((entry, entryIndex, appeared));
                }
            }

            foreach ((WindowSnapshot entry, _, OpenWindowInfo appeared) in claimedOnThisTick)
            {
                placementTasks.Add(PlaceLaunchedWindowAsync(
                    entry,
                    appeared,
                    monitors,
                    claimLock,
                    result,
                    markItemDone,
                    cancellationToken));
            }

            if (waiting.Count == 0)
            {
                break;
            }

            await Task.Delay(_pollIntervalMs, cancellationToken).ConfigureAwait(false);
        }

        if (waiting.Count > 0)
        {
            foreach ((WindowSnapshot entry, _) in waiting)
            {
                lock (claimLock)
                {
                    result.FailedItems.Add($"Таймаут ожидания окна: {entry.SummaryLabel}");
                }

                _logger.Warn($"Таймаут ожидания окна ({timeoutMs} мс): {entry.SummaryLabel}");
                markItemDone();
            }
        }

        if (placementTasks.Count > 0)
        {
            await Task.WhenAll(placementTasks).ConfigureAwait(false);
        }

        _ = progress;
    }

    private async Task PlaceLaunchedWindowAsync(
        WindowSnapshot entry,
        OpenWindowInfo appearedWindow,
        IReadOnlyList<MonitorInfo> monitors,
        object claimLock,
        PresetApplyResult result,
        Action markItemDone,
        CancellationToken cancellationToken)
    {
        try
        {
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

            // Повторная проверка спустя ElectronSettleDelayMs: защита от Electron/IDE, восстанавливающих свои прошлые координаты.
            if (status == WindowMoveStatus.Success && entry.WindowState == SavedWindowState.Normal && _electronSettleDelayMs > 0)
            {
                await Task.Delay(_electronSettleDelayMs, cancellationToken).ConfigureAwait(false);
                var refreshed = _windowEnumerator
                    .GetOpenWindows(includeMinimized: false, resolveExplorerPaths: false)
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
        finally
        {
            markItemDone();
        }
    }

    private static OpenWindowInfo? FindMatchingCandidate(
        WindowSnapshot entry,
        IReadOnlyList<OpenWindowInfo> currentWindows,
        HashSet<nint> claimedHandles)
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
            OpenWindowInfo? byExplorerPath = candidates.FirstOrDefault(w =>
                !string.IsNullOrWhiteSpace(w.ExplorerPath) &&
                string.Equals(
                    WindowMatcher.NormalizeExplorerPath(w.ExplorerPath),
                    expectedPath,
                    StringComparison.OrdinalIgnoreCase));
            if (byExplorerPath is not null)
            {
                return byExplorerPath;
            }
        }

        return candidates.FirstOrDefault();
    }

    private static bool IsExplorerEntry(WindowSnapshot entry)
    {
        return !string.IsNullOrWhiteSpace(entry.ExplorerPath) ||
               string.Equals(entry.ClassName, "CabinetWClass", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(entry.ProcessName, "explorer", StringComparison.OrdinalIgnoreCase);
    }

    private static void ReportProgress(IProgress<(int Done, int Total)>? progress, ref int doneCount, int totalCount)
    {
        int current = Interlocked.Increment(ref doneCount);
        progress?.Report((Math.Min(current, totalCount), totalCount));
    }

    private bool StartProcess(WindowSnapshot entry, out string? error)
    {
        if (_processStarter is not null)
        {
            (bool started, string? customError) = _processStarter(entry);
            error = customError;
            return started;
        }

        return TryStartProcess(entry, out error);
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
