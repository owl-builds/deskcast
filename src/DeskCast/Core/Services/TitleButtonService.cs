using DeskCast.Core.Models;
using DeskCast.Core.Services.Interfaces;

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
    private readonly ITitleButtonView _buttonWindow;
    private readonly IUiDispatcher _uiDispatcher;
    private readonly IWindowInputProbe _inputProbe;
    private readonly ISmartSnapService? _smartSnapService;
    private readonly IThemeService? _themeService;
    private readonly IAppLogger _logger;
    private readonly IUiTimer _delayedRefreshTimer;

    private bool _initialized;
    private bool _disposed;
    private bool _hooksAcquired;
    private bool _isEnabled;
    private bool _isSuspended;
    private bool _isMoveSizeActive;
    private bool _isMenuActive;
    private int _transferInProgress;
    private List<string> _excludedProcesses = [];

    private nint _trackedHwnd;
    private string _trackedProcessName = string.Empty;
    private string _lastDebugSignature = string.Empty;

    // Кэш найденного отступа кнопки и яркости заголовка по (hwnd, width, isMaximized).
    private nint _cachedHwnd;
    private int _cachedWindowWidth;
    private bool _cachedIsMaximized;
    private int? _cachedRightOffsetPx;
    private int _cachedTopOffsetPx;
    private int _cachedBtnWidth;
    private int _cachedBtnHeight;
    private bool? _cachedIsLightBackground;

    public event Action? ExcludedProcessesChanged;

    public TitleButtonService(
        IStorageService storageService,
        IMonitorService monitorService,
        IWindowManipulator windowManipulator,
        IWindowEventMonitorService eventMonitor,
        ITitleButtonView buttonWindow,
        IUiDispatcher uiDispatcher,
        IAppLogger logger,
        IWindowInputProbe? inputProbe = null,
        ISmartSnapService? smartSnapService = null,
        IThemeService? themeService = null)
    {
        _storageService = storageService;
        _monitorService = monitorService;
        _windowManipulator = windowManipulator;
        _eventMonitor = eventMonitor;
        _buttonWindow = buttonWindow;
        _uiDispatcher = uiDispatcher;
        _logger = logger;
        _inputProbe = inputProbe ?? NativeWindowInputProbe.Instance;
        _smartSnapService = smartSnapService;
        _themeService = themeService;

        _delayedRefreshTimer = _uiDispatcher.CreateTimer(TimeSpan.FromMilliseconds(100), OnDelayedRefreshTick);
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
        _eventMonitor.MenuStarted += OnMenuStarted;
        _eventMonitor.MenuEnded += OnMenuEnded;
        _eventMonitor.MoveSizeStarted += OnMoveSizeStarted;
        _eventMonitor.MoveSizeEnded += OnMoveSizeEnded;
        _eventMonitor.WindowLocationChanged += OnWindowLocationChanged;
        _eventMonitor.WindowMinimized += OnWindowMinimized;
        _eventMonitor.WindowRestored += OnWindowRestored;
        _eventMonitor.WindowDestroyed += OnWindowDestroyed;
        _eventMonitor.WindowCloakChanged += OnWindowCloakChanged;

        if (_smartSnapService is not null)
        {
            _smartSnapService.SnapApplied += OnSmartSnapApplied;
        }

        if (_themeService is not null)
        {
            _themeService.ThemeChanged += OnThemeChanged;
        }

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

        _uiDispatcher.BeginInvoke(() =>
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
        _uiDispatcher.BeginInvoke(() =>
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
        _uiDispatcher.BeginInvoke(() =>
        {
            _isMenuActive = false;
            InvalidatePlacementCache();
            RefreshForForegroundWindow();
            ScheduleDelayedRefresh();
        });
    }

    private void OnMenuStarted()
    {
        _isMenuActive = true;
        _uiDispatcher.BeginInvoke(HideAndReset);
    }

    private void OnMenuEnded()
    {
        _isMenuActive = false;
        _uiDispatcher.BeginInvoke(() =>
        {
            RefreshForForegroundWindow();
            ScheduleDelayedRefresh();
        });
    }

    private void OnMoveSizeStarted(nint hwnd)
    {
        _isMoveSizeActive = true;
        _uiDispatcher.BeginInvoke(HideAndReset);
    }

    private void OnMoveSizeEnded(nint hwnd)
    {
        _isMoveSizeActive = false;
        _uiDispatcher.BeginInvoke(() =>
        {
            InvalidatePlacementCache();
            RefreshForForegroundWindow();
            ScheduleDelayedRefresh();
        });
    }

    private void OnSmartSnapApplied(nint hwnd)
    {
        _uiDispatcher.BeginInvoke(() =>
        {
            _isMoveSizeActive = false;
            _isMenuActive = false;
            InvalidatePlacementCache();
            RefreshForForegroundWindow();
            ScheduleDelayedRefresh();
        });
    }

    private void OnThemeChanged(bool isDark)
    {
        _uiDispatcher.BeginInvoke(() =>
        {
            _cachedIsLightBackground = null;
            RefreshForForegroundWindow();
        });
    }

    private void OnWindowLocationChanged(nint hwnd)
    {
        if (!_isEnabled || _isSuspended || _isMoveSizeActive)
        {
            return;
        }

        if (_trackedHwnd != nint.Zero && hwnd == _trackedHwnd)
        {
            _uiDispatcher.BeginInvoke(RefreshForForegroundWindow);
        }
    }

    private void OnWindowMinimized(nint hwnd)
    {
        if (_trackedHwnd == hwnd)
        {
            _uiDispatcher.BeginInvoke(HideAndReset);
        }
    }

    private void OnWindowRestored(nint hwnd)
    {
        _uiDispatcher.BeginInvoke(() =>
        {
            InvalidatePlacementCache();
            RefreshForForegroundWindow();
        });
    }

    private void OnWindowDestroyed(nint hwnd)
    {
        if (_trackedHwnd == hwnd)
        {
            _uiDispatcher.BeginInvoke(() =>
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
            _uiDispatcher.BeginInvoke(HideAndReset);
        }
        else if (!isCloaked)
        {
            _uiDispatcher.BeginInvoke(RefreshForForegroundWindow);
        }
    }

    private void OnDelayedRefreshTick()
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
        if (_disposed || !_isEnabled || _isSuspended || _isMoveSizeActive || _isMenuActive)
        {
            string reason = _disposed ? "disposed" : !_isEnabled ? "disabled" : _isSuspended ? "suspended" : _isMoveSizeActive ? "movesize" : "menu";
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

        nint targetHwnd = _inputProbe.GetForegroundRootWindow();
        if (targetHwnd == nint.Zero || targetHwnd == _buttonWindow.Handle || !_inputProbe.IsWindow(targetHwnd))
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

        if (!_inputProbe.TryGetBounds(targetHwnd, out WindowRect rawBounds, out WindowRect visibleBounds))
        {
            LogDebugOnce($"hide:nobounds:{targetHwnd}", $"Кнопка переноса скрыта (нет границ для 0x{targetHwnd:X}).");
            HideAndReset();
            return;
        }

        WindowStyleFlags styleFlags = _inputProbe.GetWindowStyleFlags(targetHwnd);
        (uint pid, string processName, bool isElevated) = _inputProbe.GetProcessInfo(targetHwnd);
        string className = _inputProbe.GetClassName(targetHwnd);

        var ctx = new TitleButtonWindowContext
        {
            IsFeatureEnabled = _isEnabled,
            IsSuspended = _isSuspended,
            MonitorCount = monitors.Count,
            IsMoveSizeActive = _isMoveSizeActive,
            IsNotificationStateBlocking = _inputProbe.IsNotificationStateBlocking(),
            IsOwnProcess = pid == _inputProbe.CurrentProcessId,
            IsVisible = styleFlags.IsVisible,
            IsMinimized = styleFlags.IsMinimized,
            IsCloaked = styleFlags.IsCloaked,
            IsToolWindow = styleFlags.IsToolWindow,
            IsNoActivate = styleFlags.IsNoActivate,
            HasOwnerWithoutAppWindow = styleFlags.HasOwnerWithoutAppWindow,
            HasCaption = styleFlags.HasCaption,
            HasThickFrame = styleFlags.HasThickFrame,
            IsMaximized = styleFlags.IsMaximized,
            IsTargetElevated = isElevated,
            IsCurrentProcessElevated = _inputProbe.IsCurrentProcessElevated,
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
            styleFlags.IsMaximized,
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

        bool isLightBackground = ResolveTitleBarLightness(targetHwnd, visibleBounds, buttonRect);

        _trackedHwnd = targetHwnd;
        _trackedProcessName = processName;
        _eventMonitor.TrackedLocationHwnd = targetHwnd;

        LogDebugOnce(
            $"show:{targetHwnd}:{buttonRect.Left},{buttonRect.Top}:{usedFallback}:{isLightBackground}",
            $"Кнопка переноса показана для 0x{targetHwnd:X} ({processName}) в ({buttonRect.Left},{buttonRect.Top} {buttonRect.Width}x{buttonRect.Height}), fallback={usedFallback}, lightBg={isLightBackground}.");

        _buttonWindow.PositionOverTarget(buttonRect, targetHwnd, processName, isLightBackground);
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

        WindowRect? captionBounds = _inputProbe.TryGetCaptionButtonBounds(targetHwnd);
        WindowRect? found = TitleButtonPositioner.FindCaptionButtonPlacement(
            rawBounds,
            visibleBounds,
            captionBounds,
            isMaximized,
            scaleFactor,
            (x, y) => _inputProbe.QueryHitTest(targetHwnd, x, y, timeoutMs: 30),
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

    private bool ResolveTitleBarLightness(nint targetHwnd, WindowRect visibleBounds, WindowRect buttonRect)
    {
        if (_cachedHwnd == targetHwnd && _cachedIsLightBackground.HasValue)
        {
            return _cachedIsLightBackground.Value;
        }

        // Замеряем точку на 3 px левее левого края кнопки по её вертикальному центру, чтобы не считать саму кнопку.
        int sampleX = Math.Max(visibleBounds.Left + 2, buttonRect.Left - 3);
        int sampleY = buttonRect.Top + buttonRect.Height / 2;

        bool isLight = _inputProbe.TrySampleScreenLuminance(sampleX, sampleY, out double relativeLuminance)
            ? relativeLuminance >= 0.55
            : !(_themeService?.IsDarkThemeActive ?? true);

        _cachedIsLightBackground = isLight;
        return isLight;
    }

    private void InvalidatePlacementCache()
    {
        _cachedHwnd = nint.Zero;
        _cachedWindowWidth = 0;
        _cachedRightOffsetPx = null;
        _cachedIsLightBackground = null;
    }

    private async void OnTransferRequested()
    {
        if (_disposed || Interlocked.Exchange(ref _transferInProgress, 1) != 0)
        {
            return;
        }

        nint targetHwnd = _trackedHwnd;
        try
        {
            if (targetHwnd == nint.Zero || !_inputProbe.IsWindow(targetHwnd))
            {
                HideAndReset();
                return;
            }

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

            bool isMaximized = _inputProbe.IsZoomed(targetHwnd);
            WindowRect targetBounds;
            SavedWindowState targetState;

            if (isMaximized)
            {
                targetBounds = targetMonitor.WorkArea.IsEmpty ? targetMonitor.Bounds : targetMonitor.WorkArea;
                targetState = SavedWindowState.Maximized;
            }
            else
            {
                if (!_inputProbe.TryGetBounds(targetHwnd, out _, out WindowRect currentVisible))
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

            _uiDispatcher.BeginInvoke(() =>
            {
                InvalidatePlacementCache();
                RefreshForForegroundWindow();
            });
        }
        catch (Exception ex)
        {
            _logger.Error($"Ошибка переноса окна 0x{targetHwnd:X} на другой монитор", ex);
        }
        finally
        {
            Interlocked.Exchange(ref _transferInProgress, 0);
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
        bool added = false;
        AppSettings updated = _storageService.UpdateSettings(s =>
        {
            s.TitleButtonExcludedProcesses ??= [];
            if (!TitleButtonVisibilityRules.IsProcessExcluded(normalized, s.TitleButtonExcludedProcesses))
            {
                s.TitleButtonExcludedProcesses.Add(normalized);
                added = true;
            }
        });

        if (added)
        {
            _logger.Info($"Программа '{normalized}' добавлена в исключения кнопки переноса.");
        }

        ReloadSettings(updated);
        ExcludedProcessesChanged?.Invoke();
    }

    private void HideAndReset()
    {
        _trackedHwnd = nint.Zero;
        _trackedProcessName = string.Empty;
        _eventMonitor.TrackedLocationHwnd = nint.Zero;
        _buttonWindow.HideButton();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _delayedRefreshTimer.Dispose();
        _eventMonitor.TrackedLocationHwnd = nint.Zero;

        if (_initialized)
        {
            _buttonWindow.TransferRequested -= OnTransferRequested;
            _buttonWindow.ExcludeCurrentProcessRequested -= OnExcludeCurrentProcessRequested;

            _eventMonitor.ForegroundChanged -= OnForegroundChanged;
            _eventMonitor.MenuStarted -= OnMenuStarted;
            _eventMonitor.MenuEnded -= OnMenuEnded;
            _eventMonitor.MoveSizeStarted -= OnMoveSizeStarted;
            _eventMonitor.MoveSizeEnded -= OnMoveSizeEnded;
            _eventMonitor.WindowLocationChanged -= OnWindowLocationChanged;
            _eventMonitor.WindowMinimized -= OnWindowMinimized;
            _eventMonitor.WindowRestored -= OnWindowRestored;
            _eventMonitor.WindowDestroyed -= OnWindowDestroyed;
            _eventMonitor.WindowCloakChanged -= OnWindowCloakChanged;

            if (_smartSnapService is not null)
            {
                _smartSnapService.SnapApplied -= OnSmartSnapApplied;
            }

            if (_themeService is not null)
            {
                _themeService.ThemeChanged -= OnThemeChanged;
            }
        }

        if (_hooksAcquired)
        {
            _eventMonitor.Release();
            _hooksAcquired = false;
        }

        _uiDispatcher.BeginInvoke(() =>
        {
            if (_buttonWindow.Handle != nint.Zero)
            {
                _eventMonitor.UnregisterIgnoredWindow(_buttonWindow.Handle);
            }

            _buttonWindow.ForceClose();
        });
    }
}
