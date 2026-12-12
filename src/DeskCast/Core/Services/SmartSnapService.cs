using System.Windows;
using System.Windows.Threading;
using DeskCast.Core.Models;
using DeskCast.Core.Native;
using DeskCast.Core.Services.Interfaces;
using DeskCast.Views;

namespace DeskCast.Core.Services;

/// <summary>
/// Модуль привязки окон к краям экрана и сетке зон при перетаскивании.
/// </summary>
public sealed class SmartSnapService : ISmartSnapService
{
    private static readonly HashSet<string> ExcludedClassNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman",
        "WorkerW",
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
        "Windows.UI.Core.CoreWindow",
        "MultitaskingViewFrame",
        "ForegroundStaging",
        "ApplicationManager_DesktopShellWindow",
        "#32768"
    };

    private readonly IStorageService _storageService;
    private readonly IMonitorService _monitorService;
    private readonly IWindowManipulator _windowManipulator;
    private readonly IWindowEventMonitorService _eventMonitor;
    private readonly SnapOverlayWindow _overlayWindow;
    private readonly IAppLogger _logger;
    private readonly DispatcherTimer _dragTimer;
    private readonly int _currentPid = Environment.ProcessId;

    private bool _initialized;
    private bool _disposed;
    private bool _hooksAcquired;
    private bool _smartSnapEnabled;
    private bool _edgeEnabled;
    private bool _shiftGridEnabled;
    private SnapGridModifierKey _gridModifier = SnapGridModifierKey.Shift;
    private SnapGridOptions _gridOptions = new();
    private string _gridColorHex = AppSettings.AutoGridColorValue;
    private double _gridOpacity = 0.35;

    private nint _dragHwnd;
    private WindowRect _prevRawBounds = new();
    private bool _confirmedCaptionDrag;
    private int _consecutiveResizeTicks;
    private IReadOnlyList<MonitorInfo> _cachedMonitors = Array.Empty<MonitorInfo>();
    private MonitorInfo? _activeMonitor;
    private SnapZoneDefinition? _activeZone;
    private SnapZoneKind? _pendingBoundaryZone;
    private DateTime _pendingBoundarySinceUtc;
    private DateTime? _lbuttonReleasedAtUtc;

    public SmartSnapService(
        IStorageService storageService,
        IMonitorService monitorService,
        IWindowManipulator windowManipulator,
        IWindowEventMonitorService eventMonitor,
        SnapOverlayWindow overlayWindow,
        IAppLogger logger)
    {
        _storageService = storageService;
        _monitorService = monitorService;
        _windowManipulator = windowManipulator;
        _eventMonitor = eventMonitor;
        _overlayWindow = overlayWindow;
        _logger = logger;

        _dragTimer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(16)
        };
        _dragTimer.Tick += OnDragTimerTick;
    }

    public void Initialize()
    {
        if (_initialized || _disposed)
        {
            return;
        }

        _initialized = true;
        _eventMonitor.MoveSizeStarted += OnMoveSizeStarted;
        _eventMonitor.MoveSizeEnded += OnMoveSizeEnded;
        _eventMonitor.WindowDestroyed += OnWindowDestroyed;

        AppSettings settings = _storageService.LoadSettings();
        ReloadSettings(settings);
    }

    public void ReloadSettings(AppSettings settings)
    {
        if (_disposed)
        {
            return;
        }

        _smartSnapEnabled = settings.SmartSnapEnabled;
        _edgeEnabled = settings.SmartSnapEdgeEnabled;
        _shiftGridEnabled = settings.SmartSnapShiftGridEnabled;
        _gridModifier = settings.SmartSnapGridModifier;
        _gridOptions = settings.CreateSnapGridOptions();
        _gridColorHex = string.IsNullOrWhiteSpace(settings.SmartSnapGridColorHex)
            ? AppSettings.AutoGridColorValue
            : settings.SmartSnapGridColorHex.Trim();
        _gridOpacity = Math.Clamp(settings.SmartSnapGridOpacity, 0.15, 0.85);

        bool needHooks = _smartSnapEnabled && (_edgeEnabled || _shiftGridEnabled);
        if (needHooks && !_hooksAcquired)
        {
            _eventMonitor.Acquire();
            _hooksAcquired = true;
        }
        else if (!needHooks && _hooksAcquired)
        {
            CancelDragSession();
            _eventMonitor.Release();
            _hooksAcquired = false;
        }
    }

    private void OnMoveSizeStarted(nint hwnd)
    {
        RunOnUiThread(() => HandleMoveSizeStarted(hwnd));
    }

    private void OnMoveSizeEnded(nint hwnd)
    {
        RunOnUiThread(() => HandleMoveSizeEnded(hwnd));
    }

    private void OnWindowDestroyed(nint hwnd)
    {
        if (_dragHwnd == hwnd)
        {
            RunOnUiThread(CancelDragSession);
        }
    }

    private void HandleMoveSizeStarted(nint hwnd)
    {
        if (_disposed || !_smartSnapEnabled || (!_edgeEnabled && !_shiftGridEnabled))
        {
            return;
        }

        if (hwnd == nint.Zero || hwnd == _overlayWindow.Handle || !NativeMethods.IsWindow(hwnd))
        {
            return;
        }

        (uint pid, _, bool isElevated) = WindowInspector.GetProcessInfo(hwnd);
        if (pid == 0 || pid == _currentPid || (isElevated && !WindowInspector.IsCurrentProcessElevated))
        {
            return;
        }

        string className = WindowInspector.GetClassName(hwnd);
        if (string.IsNullOrWhiteSpace(className) || ExcludedClassNames.Contains(className))
        {
            return;
        }

        if (!NativeMethods.GetCursorPos(out POINT cursor))
        {
            return;
        }

        // Отсекаем сессию ТОЛЬКО если курсор попал строго в рамку изменения размера (HTLEFT..HTBOTTOMRIGHT).
        // HTCLIENT и HTCAPTION (частый случай для Electron/Chromium) никогда не отсекаем.
        int startHit = WindowInspector.QueryHitTest(hwnd, cursor.X, cursor.Y, timeoutMs: 50);
        if (WindowInspector.IsResizeHitCode(startHit))
        {
            return;
        }

        if (!WindowInspector.TryGetBounds(hwnd, out WindowRect rawBounds, out _))
        {
            return;
        }

        CancelDragSession();

        _cachedMonitors = _monitorService.GetMonitors();
        if (_cachedMonitors.Count == 0)
        {
            return;
        }

        _dragHwnd = hwnd;
        _prevRawBounds = rawBounds;
        _confirmedCaptionDrag = startHit == NativeConstants.HTCAPTION;
        _consecutiveResizeTicks = 0;
        _activeZone = null;
        _activeMonitor = null;
        _pendingBoundaryZone = null;
        _lbuttonReleasedAtUtc = null;
        _dragTimer.Start();
    }

    private void OnDragTimerTick(object? sender, EventArgs e)
    {
        if (_disposed || _dragHwnd == nint.Zero || !NativeMethods.IsWindow(_dragHwnd))
        {
            CancelDragSession();
            return;
        }

        // Страховка по состоянию левой кнопки мыши: если отпущена > 150 мс назад без MoveSizeEnded (Esc / закрытие).
        bool lbuttonDown = (NativeMethods.GetAsyncKeyState(NativeConstants.VK_LBUTTON) & 0x8000) != 0;
        if (!lbuttonDown)
        {
            _lbuttonReleasedAtUtc ??= DateTime.UtcNow;
            if ((DateTime.UtcNow - _lbuttonReleasedAtUtc.Value).TotalMilliseconds >= 150)
            {
                CancelDragSession();
                return;
            }
        }
        else
        {
            _lbuttonReleasedAtUtc = null;
        }

        if (WindowInspector.TryGetBounds(_dragHwnd, out WindowRect currentRaw, out _))
        {
            if (!_confirmedCaptionDrag && SnapZoneCalculator.IsResizeGeometryChange(_prevRawBounds, currentRaw))
            {
                _consecutiveResizeTicks++;
                if (_consecutiveResizeTicks >= 2)
                {
                    CancelDragSession();
                    return;
                }
            }
            else
            {
                _consecutiveResizeTicks = 0;
            }

            _prevRawBounds = currentRaw;
        }

        if (!NativeMethods.GetCursorPos(out POINT cursor))
        {
            return;
        }

        MonitorInfo? monitor = FindMonitorForCursor(cursor.X, cursor.Y);
        if (monitor is null)
        {
            _activeZone = null;
            _activeMonitor = null;
            _overlayWindow.HideOverlay();
            return;
        }

        bool modifierDown = IsGridModifierPressed();
        if (modifierDown && _shiftGridEnabled)
        {
            _pendingBoundaryZone = null;
            IReadOnlyList<SnapGridTile> tiles = SnapZoneCalculator.GetShiftGridTiles(monitor, _gridOptions);
            SnapGridTile? hovered = SnapZoneCalculator.HitTestShiftGrid(cursor.X, cursor.Y, monitor, _gridOptions);
            _activeMonitor = monitor;
            _activeZone = hovered?.TargetZone;

            _overlayWindow.ShowShiftGrid(monitor, tiles, hovered, _gridColorHex, _gridOpacity, GetGridModifierLabel());
            if (_overlayWindow.Handle != nint.Zero)
            {
                _eventMonitor.RegisterIgnoredWindow(_overlayWindow.Handle);
            }
            return;
        }

        if (!_edgeEnabled)
        {
            _activeZone = null;
            _activeMonitor = null;
            _overlayWindow.HideOverlay();
            return;
        }

        SnapZoneDefinition? edgeZone = SnapZoneCalculator.HitTestEdgeZone(cursor.X, cursor.Y, monitor);
        if (edgeZone is null)
        {
            _pendingBoundaryZone = null;
            _activeZone = null;
            _activeMonitor = null;
            _overlayWindow.HideOverlay();
            return;
        }

        if (IsNearSharedMonitorEdge(cursor.X, cursor.Y, monitor))
        {
            if (_pendingBoundaryZone != edgeZone.Kind)
            {
                _pendingBoundaryZone = edgeZone.Kind;
                _pendingBoundarySinceUtc = DateTime.UtcNow;
                return;
            }

            if ((DateTime.UtcNow - _pendingBoundarySinceUtc).TotalMilliseconds < 40)
            {
                return;
            }
        }
        else
        {
            _pendingBoundaryZone = null;
        }

        _activeMonitor = monitor;
        _activeZone = edgeZone;
        _overlayWindow.ShowEdgePreview(monitor, edgeZone, _gridColorHex, _gridOpacity);
        if (_overlayWindow.Handle != nint.Zero)
        {
            _eventMonitor.RegisterIgnoredWindow(_overlayWindow.Handle);
        }
    }

    private bool IsGridModifierPressed()
    {
        int vk = _gridModifier switch
        {
            SnapGridModifierKey.Control => NativeConstants.VK_CONTROL,
            SnapGridModifierKey.Alt => NativeConstants.VK_MENU,
            _ => NativeConstants.VK_SHIFT
        };

        return (NativeMethods.GetAsyncKeyState(vk) & 0x8000) != 0;
    }

    private string GetGridModifierLabel()
    {
        return _gridModifier switch
        {
            SnapGridModifierKey.Control => "Ctrl",
            SnapGridModifierKey.Alt => "Alt",
            _ => "Shift"
        };
    }

    private void HandleMoveSizeEnded(nint hwnd)
    {
        if (_dragHwnd == nint.Zero || hwnd != _dragHwnd)
        {
            return;
        }

        nint targetHwnd = _dragHwnd;
        SnapZoneDefinition? zone = _activeZone;
        MonitorInfo? monitor = _activeMonitor;

        CancelDragSession();

        if (zone is null || monitor is null || !NativeMethods.IsWindow(targetHwnd))
        {
            return;
        }

        _ = ApplySnapAfterDragAsync(targetHwnd, zone, monitor);
    }

    private async Task ApplySnapAfterDragAsync(nint hwnd, SnapZoneDefinition zone, MonitorInfo monitor)
    {
        try
        {
            // Пауза 90 мс позволяет штатному Windows 11 Snap завершить возможный перехват у верхнего края.
            await Task.Delay(90).ConfigureAwait(false);
            if (_disposed || !NativeMethods.IsWindow(hwnd))
            {
                return;
            }

            SavedWindowState targetState = zone.Kind == SnapZoneKind.FullWorkArea
                ? SavedWindowState.Maximized
                : SavedWindowState.Normal;

            WindowMoveStatus status = await _windowManipulator
                .MoveWindowAsync(hwnd, zone.Bounds, monitor, targetState)
                .ConfigureAwait(false);

            if (status != WindowMoveStatus.Success)
            {
                _logger.Warn($"Привязка окна 0x{hwnd:X} к зоне «{zone.DisplayName}» завершилась со статусом {status}.");
            }
        }
        catch (Exception ex)
        {
            _logger.Error($"Ошибка привязки окна 0x{hwnd:X} к зоне «{zone.DisplayName}»", ex);
        }
    }

    private MonitorInfo? FindMonitorForCursor(int x, int y)
    {
        foreach (MonitorInfo monitor in _cachedMonitors)
        {
            if (x >= monitor.Bounds.Left && x < monitor.Bounds.Right &&
                y >= monitor.Bounds.Top && y < monitor.Bounds.Bottom)
            {
                return monitor;
            }
        }

        return _monitorService.GetMonitorAtPoint(x, y);
    }

    private bool IsNearSharedMonitorEdge(int cursorX, int cursorY, MonitorInfo current)
    {
        if (_cachedMonitors.Count < 2)
        {
            return false;
        }

        int threshold = SnapZoneCalculator.GetEdgeThresholdPx(current.ScaleFactor);
        bool nearLeft = cursorX <= current.Bounds.Left + threshold;
        bool nearRight = cursorX >= current.Bounds.Right - threshold;
        bool nearTop = cursorY <= current.Bounds.Top + threshold;
        bool nearBottom = cursorY >= current.Bounds.Bottom - threshold;

        foreach (MonitorInfo other in _cachedMonitors)
        {
            if (string.Equals(other.DeviceName, current.DeviceName, StringComparison.OrdinalIgnoreCase) &&
                other.Bounds.Left == current.Bounds.Left &&
                other.Bounds.Top == current.Bounds.Top)
            {
                continue;
            }

            if (nearLeft && Math.Abs(other.Bounds.Right - current.Bounds.Left) <= 4) return true;
            if (nearRight && Math.Abs(other.Bounds.Left - current.Bounds.Right) <= 4) return true;
            if (nearTop && Math.Abs(other.Bounds.Bottom - current.Bounds.Top) <= 4) return true;
            if (nearBottom && Math.Abs(other.Bounds.Top - current.Bounds.Bottom) <= 4) return true;
        }

        return false;
    }

    private void CancelDragSession()
    {
        _dragTimer.Stop();
        _dragHwnd = nint.Zero;
        _confirmedCaptionDrag = false;
        _consecutiveResizeTicks = 0;
        _activeZone = null;
        _activeMonitor = null;
        _pendingBoundaryZone = null;
        _lbuttonReleasedAtUtc = null;
        _overlayWindow.HideOverlay();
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
        _dragTimer.Stop();
        _dragTimer.Tick -= OnDragTimerTick;

        if (_initialized)
        {
            _eventMonitor.MoveSizeStarted -= OnMoveSizeStarted;
            _eventMonitor.MoveSizeEnded -= OnMoveSizeEnded;
            _eventMonitor.WindowDestroyed -= OnWindowDestroyed;
        }

        if (_hooksAcquired)
        {
            _eventMonitor.Release();
            _hooksAcquired = false;
        }

        RunOnUiThread(() =>
        {
            if (_overlayWindow.Handle != nint.Zero)
            {
                _eventMonitor.UnregisterIgnoredWindow(_overlayWindow.Handle);
            }

            _overlayWindow.ForceClose();
        });
    }
}
