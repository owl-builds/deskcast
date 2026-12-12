using System.Windows;
using System.Windows.Threading;
using DeskCast.Core.Models;
using DeskCast.Core.Native;
using DeskCast.Core.Services.Interfaces;
using DeskCast.Views;

namespace DeskCast.Core.Services;

/// <summary>
/// Сервис отображения неактивируемой кнопки переноса активного окна на другой монитор.
/// </summary>
public sealed class TitleButtonService : ITitleButtonService
{
    private readonly IStorageService _storageService;
    private readonly IMonitorService _monitorService;
    private readonly IWindowManipulator _windowManipulator;
    private readonly IWindowEventMonitorService _eventMonitor;
    private readonly TitleButtonWindow _buttonWindow;
    private readonly IAppLogger _logger;
    private readonly DispatcherTimer _delayedRefreshTimer;
    private readonly int _currentPid = Environment.ProcessId;

    private bool _initialized;
    private bool _disposed;
    private bool _hooksAcquired;
    private bool _isEnabled;
    private bool _isSuspended;
    private bool _isMoveSizeActive;
    private List<string> _excludedProcesses = [];

    private nint _trackedHwnd;
    private string _trackedProcessName = string.Empty;
    private string _lastDebugSignature = string.Empty;

    // Кэш найденного отступа кнопки по (hwnd, width, isMaximized) для исключения лишних WM_NCHITTEST при перемещении.
    private nint _cachedHwnd;
    private int _cachedWindowWidth;
    private bool _cachedIsMaximized;
    private int? _cachedRightOffsetPx;
    private int _cachedTopOffsetPx;
    private int _cachedBtnWidth;
    private int _cachedBtnHeight;

    public event Action? ExcludedProcessesChanged;

    public TitleButtonService(
        IStorageService storageService,
        IMonitorService monitorService,
        IWindowManipulator windowManipulator,
        IWindowEventMonitorService eventMonitor,
        TitleButtonWindow buttonWindow,
        IAppLogger logger)
    {
        _storageService = storageService;
        _monitorService = monitorService;
        _windowManipulator = windowManipulator;
        _eventMonitor = eventMonitor;
        _buttonWindow = buttonWindow;
        _logger = logger;

        _delayedRefreshTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(80)
        };
        _delayedRefreshTimer.Tick += OnDelayedRefreshTick;
    }

    public void Initialize()
    {
        if (_initialized || _disposed)
        {
            return;
        }

        _initialized = true;
        _buttonWindow.TransferRequested += OnTransferRequested;
        _buttonWindow.ExcludeCurrentProcessRequested += OnExcludeCurrentProcessRequested;

        _eventMonitor.ForegroundChanged += OnForegroundChanged;
        _eventMonitor.MoveSizeStarted += OnMoveSizeStarted;
        _eventMonitor.MoveSizeEnded += OnMoveSizeEnded;
        _eventMonitor.WindowLocationChanged += OnWindowLocationChanged;
        _eventMonitor.WindowMinimized += OnWindowMinimized;
        _eventMonitor.WindowRestored += OnWindowRestored;
        _eventMonitor.WindowDestroyed += OnWindowDestroyed;
        _eventMonitor.WindowCloakChanged += OnWindowCloakChanged;

        AppSettings settings = _storageService.LoadSettings();
        ReloadSettings(settings);
    }

    public void ReloadSettings(AppSettings settings)
    {
        if (_disposed)
        {
            return;
        }

        _isEnabled = settings.TitleButtonEnabled;
        _excludedProcesses = settings.TitleButtonExcludedProcesses?
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(TitleButtonVisibilityRules.NormalizeProcessName)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList() ?? [];

        InvalidatePlacementCache();

        if (_isEnabled && !_hooksAcquired)
        {
            _eventMonitor.Acquire();
            _hooksAcquired = true;
        }
        else if (!_isEnabled && _hooksAcquired)
        {
            _eventMonitor.Release();
            _hooksAcquired = false;
        }

        RunOnUiThread(() =>
        {
            RefreshForForegroundWindow();
            if (_isEnabled)
            {
                ScheduleDelayedRefresh();
            }
        });
    }

    public void SetSuspended(bool suspended)
    {
        _isSuspended = suspended;
        RunOnUiThread(() =>
        {
            if (suspended)
            {
                HideAndReset();
            }
            else
            {
                InvalidatePlacementCache();
                RefreshForForegroundWindow();
            }
        });
    }

    private void OnForegroundChanged(nint hwnd)
    {
        RunOnUiThread(() =>
        {
            InvalidatePlacementCache();
            RefreshForForegroundWindow();
            ScheduleDelayedRefresh();
        });
    }

    private void OnMoveSizeStarted(nint hwnd)
    {
        _isMoveSizeActive = true;
        RunOnUiThread(HideAndReset);
    }

    private void OnMoveSizeEnded(nint hwnd)
    {
        _isMoveSizeActive = false;
        RunOnUiThread(RefreshForForegroundWindow);
    }

    private void OnWindowLocationChanged(nint hwnd)
    {
        if (!_isEnabled || _isSuspended || _isMoveSizeActive)
        {
            return;
        }

        if (_trackedHwnd != nint.Zero && hwnd == _trackedHwnd)
        {
            RunOnUiThread(RefreshForForegroundWindow);
        }
    }

    private void OnWindowMinimized(nint hwnd)
    {
        if (_trackedHwnd == hwnd)
        {
            RunOnUiThread(HideAndReset);
        }
    }

    private void OnWindowRestored(nint hwnd)
    {
        RunOnUiThread(() =>
        {
            InvalidatePlacementCache();
            RefreshForForegroundWindow();
        });
    }

    private void OnWindowDestroyed(nint hwnd)
    {
        if (_trackedHwnd == hwnd)
        {
            RunOnUiThread(() =>
            {
                InvalidatePlacementCache();
                HideAndReset();
            });
        }
    }

    private void OnWindowCloakChanged(nint hwnd, bool isCloaked)
    {
        if (isCloaked && _trackedHwnd == hwnd)
        {
            RunOnUiThread(HideAndReset);
        }
        else if (!isCloaked)
        {
            RunOnUiThread(RefreshForForegroundWindow);
        }
    }

    private void OnDelayedRefreshTick(object? sender, EventArgs e)
    {
        _delayedRefreshTimer.Stop();
        InvalidatePlacementCache();
        RefreshForForegroundWindow();
    }

    private void ScheduleDelayedRefresh()
    {
        _delayedRefreshTimer.Stop();
        _delayedRefreshTimer.Start();
    }

    private void RefreshForForegroundWindow()
    {
        if (_disposed || !_isEnabled || _isSuspended || _isMoveSizeActive)
        {
            string reason = _disposed ? "disposed" : !_isEnabled ? "disabled" : _isSuspended ? "suspended" : "movesize";
            LogDebugOnce($"hide:{reason}", $"Кнопка переноса скрыта ({reason}).");
            HideAndReset();
            return;
        }

        IReadOnlyList<MonitorInfo> monitors = _monitorService.GetMonitors();
        if (monitors.Count < 2)
        {
            LogDebugOnce("hide:monitors<2", $"Кнопка переноса скрыта (monitors={monitors.Count}).");
            HideAndReset();
            return;
        }

        nint fgHwnd = NativeMethods.GetForegroundWindow();
        if (fgHwnd == nint.Zero || fgHwnd == _buttonWindow.Handle)
        {
            LogDebugOnce($"hide:fg:{fgHwnd}", $"Кнопка переноса скрыта (fg=0x{fgHwnd:X}).");
            HideAndReset();
            return;
        }

        nint rootHwnd = NativeMethods.GetAncestor(fgHwnd, NativeConstants.GA_ROOT);
        nint targetHwnd = rootHwnd != nint.Zero ? rootHwnd : fgHwnd;

        if (!NativeMethods.IsWindow(targetHwnd) || targetHwnd == _buttonWindow.Handle)
        {
            LogDebugOnce($"hide:invalid:{targetHwnd}", $"Кнопка переноса скрыта (invalid target=0x{targetHwnd:X}).");
            HideAndReset();
            return;
        }

        MonitorInfo? monitor = _monitorService.GetMonitorForWindow(targetHwnd);
        if (monitor is null)
        {
            LogDebugOnce($"hide:nomonitor:{targetHwnd}", $"Кнопка переноса скрыта (нет монитора для 0x{targetHwnd:X}).");
            HideAndReset();
            return;
        }

        if (!WindowInspector.TryGetBounds(targetHwnd, out WindowRect rawBounds, out WindowRect visibleBounds))
        {
            LogDebugOnce($"hide:nobounds:{targetHwnd}", $"Кнопка переноса скрыта (нет границ для 0x{targetHwnd:X}).");
            HideAndReset();
            return;
        }

        long style = NativeMethods.GetWindowLongPtrW(targetHwnd, NativeConstants.GWL_STYLE).ToInt64();
        long exStyle = NativeMethods.GetWindowLongPtrW(targetHwnd, NativeConstants.GWL_EXSTYLE).ToInt64();

        bool isAppWindow = (exStyle & NativeConstants.WS_EX_APPWINDOW) != 0;
        bool isToolWindow = (exStyle & NativeConstants.WS_EX_TOOLWINDOW) != 0;
        bool isNoActivate = (exStyle & NativeConstants.WS_EX_NOACTIVATE) != 0;
        bool hasOwnerWithoutApp = NativeMethods.GetWindow(targetHwnd, NativeConstants.GW_OWNER) != nint.Zero && !isAppWindow;

        (uint pid, string processName, bool isElevated) = WindowInspector.GetProcessInfo(targetHwnd);
        string className = WindowInspector.GetClassName(targetHwnd);
        bool isMaximized = NativeMethods.IsZoomed(targetHwnd);

        var ctx = new TitleButtonWindowContext
        {
            IsFeatureEnabled = _isEnabled,
            IsSuspended = _isSuspended,
            MonitorCount = monitors.Count,
            IsMoveSizeActive = _isMoveSizeActive,
            IsNotificationStateBlocking = WindowInspector.IsNotificationStateBlocking(),
            IsOwnProcess = pid == _currentPid,
            IsVisible = NativeMethods.IsWindowVisible(targetHwnd),
            IsMinimized = NativeMethods.IsIconic(targetHwnd),
            IsCloaked = WindowInspector.IsCloaked(targetHwnd),
            IsToolWindow = isToolWindow && !isAppWindow,
            IsNoActivate = isNoActivate,
            HasOwnerWithoutAppWindow = hasOwnerWithoutApp,
            HasCaption = (style & NativeConstants.WS_CAPTION) == NativeConstants.WS_CAPTION,
            HasThickFrame = (style & NativeConstants.WS_THICKFRAME) != 0,
            IsMaximized = isMaximized,
            IsTargetElevated = isElevated,
            IsCurrentProcessElevated = WindowInspector.IsCurrentProcessElevated,
            ClassName = className,
            ProcessName = processName,
            RawBounds = rawBounds,
            VisibleBounds = visibleBounds,
            MonitorBounds = monitor.Bounds,
            MonitorWorkArea = monitor.WorkArea,
            ScaleFactor = monitor.ScaleFactor,
            ExcludedProcesses = _excludedProcesses
        };

        if (!TitleButtonVisibilityRules.TryEvaluate(ctx, out string hideReason))
        {
            LogDebugOnce(
                $"hide:{targetHwnd}:{processName}:{hideReason}",
                $"Кнопка переноса скрыта для 0x{targetHwnd:X} ({processName}/{className}): {hideReason}.");
            HideAndReset();
            return;
        }

        WindowRect? buttonRect = ResolveButtonRectWithCache(
            targetHwnd,
            rawBounds,
            visibleBounds,
            isMaximized,
            monitor.ScaleFactor,
            out bool usedFallback);

        if (buttonRect is null)
        {
            LogDebugOnce(
                $"hide:{targetHwnd}:{processName}:no_rect",
                $"Кнопка переноса скрыта для 0x{targetHwnd:X} ({processName}): не удалось рассчитать прямоугольник.");
            HideAndReset();
            return;
        }

        _trackedHwnd = targetHwnd;
        _trackedProcessName = processName;

        LogDebugOnce(
            $"show:{targetHwnd}:{buttonRect.Left},{buttonRect.Top}:{usedFallback}",
            $"Кнопка переноса показана для 0x{targetHwnd:X} ({processName}) в ({buttonRect.Left},{buttonRect.Top} {buttonRect.Width}x{buttonRect.Height}), fallback={usedFallback}.");

        _buttonWindow.PositionOverTarget(buttonRect, targetHwnd, processName);
        if (_buttonWindow.Handle != nint.Zero)
        {
            _eventMonitor.RegisterIgnoredWindow(_buttonWindow.Handle);
        }
    }

    private WindowRect? ResolveButtonRectWithCache(
        nint targetHwnd,
        WindowRect rawBounds,
        WindowRect visibleBounds,
        bool isMaximized,
        double scaleFactor,
        out bool usedFallback)
    {
        usedFallback = false;

        if (_cachedHwnd == targetHwnd &&
            _cachedWindowWidth == visibleBounds.Width &&
            _cachedIsMaximized == isMaximized &&
            _cachedRightOffsetPx is not null)
        {
            return new WindowRect(
                visibleBounds.Right - _cachedRightOffsetPx.Value,
                visibleBounds.Top + _cachedTopOffsetPx,
                _cachedBtnWidth,
                _cachedBtnHeight);
        }

        WindowRect? captionBounds = WindowInspector.TryGetCaptionButtonBounds(targetHwnd);
        WindowRect? found = TitleButtonPositioner.FindCaptionButtonPlacement(
            rawBounds,
            visibleBounds,
            captionBounds,
            isMaximized,
            scaleFactor,
            (x, y) => WindowInspector.QueryHitTest(targetHwnd, x, y, timeoutMs: 30),
            out usedFallback);

        if (found is null)
        {
            InvalidatePlacementCache();
            return null;
        }

        _cachedHwnd = targetHwnd;
        _cachedWindowWidth = visibleBounds.Width;
        _cachedIsMaximized = isMaximized;
        _cachedRightOffsetPx = visibleBounds.Right - found.Left;
        _cachedTopOffsetPx = found.Top - visibleBounds.Top;
        _cachedBtnWidth = found.Width;
        _cachedBtnHeight = found.Height;
        return found;
    }

    private void LogDebugOnce(string signature, string message)
    {
        if (string.Equals(_lastDebugSignature, signature, StringComparison.Ordinal))
        {
            return;
        }

        _lastDebugSignature = signature;
        _logger.Debug(message);
    }

    private void InvalidatePlacementCache()
    {
        _cachedHwnd = nint.Zero;
        _cachedWindowWidth = 0;
        _cachedRightOffsetPx = null;
    }

    private async void OnTransferRequested()
    {
        nint targetHwnd = _trackedHwnd;
        if (targetHwnd == nint.Zero || !NativeMethods.IsWindow(targetHwnd))
        {
            HideAndReset();
            return;
        }

        try
        {
            IReadOnlyList<MonitorInfo> monitors = _monitorService.GetMonitors();
            MonitorInfo? sourceMonitor = _monitorService.GetMonitorForWindow(targetHwnd);
            if (sourceMonitor is null)
            {
                return;
            }

            MonitorInfo? targetMonitor = WindowRectMath.GetNextMonitor(sourceMonitor, monitors);
            if (targetMonitor is null)
            {
                return;
            }

            bool isMaximized = NativeMethods.IsZoomed(targetHwnd);
            WindowRect targetBounds;
            SavedWindowState targetState;

            if (isMaximized)
            {
                targetBounds = targetMonitor.WorkArea.IsEmpty ? targetMonitor.Bounds : targetMonitor.WorkArea;
                targetState = SavedWindowState.Maximized;
            }
            else
            {
                if (!WindowInspector.TryGetBounds(targetHwnd, out _, out WindowRect currentVisible))
                {
                    return;
                }

                targetBounds = WindowRectMath.AdaptWindowForTargetMonitor(currentVisible, sourceMonitor, targetMonitor);
                targetState = SavedWindowState.Normal;
            }

            WindowMoveStatus status = await _windowManipulator
                .MoveWindowAsync(targetHwnd, targetBounds, targetMonitor, targetState)
                .ConfigureAwait(false);

            if (status != WindowMoveStatus.Success)
            {
                _logger.Warn($"Перенос окна 0x{targetHwnd:X} на монитор «{targetMonitor.FriendlyName}» завершился со статусом {status}.");
            }

            RunOnUiThread(() =>
            {
                InvalidatePlacementCache();
                RefreshForForegroundWindow();
            });
        }
        catch (Exception ex)
        {
            _logger.Error($"Ошибка переноса окна 0x{targetHwnd:X} на другой монитор", ex);
        }
    }

    private void OnExcludeCurrentProcessRequested()
    {
        if (string.IsNullOrWhiteSpace(_trackedProcessName))
        {
            HideAndReset();
            return;
        }

        string normalized = TitleButtonVisibilityRules.NormalizeProcessName(_trackedProcessName);
        AppSettings settings = _storageService.LoadSettings();
        settings.TitleButtonExcludedProcesses ??= [];

        if (!TitleButtonVisibilityRules.IsProcessExcluded(normalized, settings.TitleButtonExcludedProcesses))
        {
            settings.TitleButtonExcludedProcesses.Add(normalized);
            _storageService.SaveSettings(settings);
            _logger.Info($"Программа '{normalized}' добавлена в исключения кнопки переноса.");
        }

        ReloadSettings(settings);
        ExcludedProcessesChanged?.Invoke();
    }

    private void HideAndReset()
    {
        _trackedHwnd = nint.Zero;
        _trackedProcessName = string.Empty;
        _buttonWindow.HideButton();
    }

    private static void RunOnUiThread(Action action)
    {
        Dispatcher? dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            action();
            return;
        }

        dispatcher.BeginInvoke(action);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _delayedRefreshTimer.Stop();
        _delayedRefreshTimer.Tick -= OnDelayedRefreshTick;

        if (_initialized)
        {
            _buttonWindow.TransferRequested -= OnTransferRequested;
            _buttonWindow.ExcludeCurrentProcessRequested -= OnExcludeCurrentProcessRequested;

            _eventMonitor.ForegroundChanged -= OnForegroundChanged;
            _eventMonitor.MoveSizeStarted -= OnMoveSizeStarted;
            _eventMonitor.MoveSizeEnded -= OnMoveSizeEnded;
            _eventMonitor.WindowLocationChanged -= OnWindowLocationChanged;
            _eventMonitor.WindowMinimized -= OnWindowMinimized;
            _eventMonitor.WindowRestored -= OnWindowRestored;
            _eventMonitor.WindowDestroyed -= OnWindowDestroyed;
            _eventMonitor.WindowCloakChanged -= OnWindowCloakChanged;
        }

        if (_hooksAcquired)
        {
            _eventMonitor.Release();
            _hooksAcquired = false;
        }

        RunOnUiThread(() =>
        {
            if (_buttonWindow.Handle != nint.Zero)
            {
                _eventMonitor.UnregisterIgnoredWindow(_buttonWindow.Handle);
            }

            _buttonWindow.ForceClose();
        });
    }
}
