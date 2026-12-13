using DeskCast.Core.Models;
using DeskCast.Core.Native;
using DeskCast.Core.Services.Interfaces;
using Microsoft.Extensions.DependencyInjection;

namespace DeskCast.Core.Services;

/// <summary>
/// Модуль привязки окон к краям экрана и сетке зон при перетаскивании.
/// </summary>
public sealed class SmartSnapService : ISmartSnapService
{
    public const int SharedEdgeHoldDelayMs = 180;
    private const int LButtonReleaseGraceMs = 150;
    private const int DefaultSettlePollMs = 25;
    private const int MaxSettleWaitMs = 260;

    private enum OverlayRenderMode
    {
        Hidden,
        EdgePreview,
        ShiftGrid
    }

    private readonly record struct OverlayRenderState(
        OverlayRenderMode Mode,
        string MonitorDeviceName,
        SnapZoneKind? ActiveZoneKind,
        bool ModifierPressed)
    {
        public static OverlayRenderState Hidden { get; } = new(OverlayRenderMode.Hidden, string.Empty, null, false);
    }

    private readonly IStorageService _storageService;
    private readonly IMonitorService _monitorService;
    private readonly IWindowManipulator _windowManipulator;
    private readonly IWindowEventMonitorService _eventMonitor;
    private readonly ISnapOverlayView _overlayWindow;
    private readonly IUiDispatcher _uiDispatcher;
    private readonly IWindowInputProbe _inputProbe;
    private readonly IAppLogger _logger;
    private readonly IUiTimer _dragTimer;
    private readonly Func<DateTime> _utcNowProvider;
    private readonly int _settlePollDelayMs;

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
    private OverlayRenderState _lastOverlayState = OverlayRenderState.Hidden;
    private string _cachedShiftTilesMonitorKey = string.Empty;
    private IReadOnlyList<SnapGridTile>? _cachedShiftTiles;
    private CancellationTokenSource? _previewCts;
    private readonly object _previewSync = new();

    public event Action<nint>? SnapApplied;

    [ActivatorUtilitiesConstructor]
    public SmartSnapService(
        IStorageService storageService,
        IMonitorService monitorService,
        IWindowManipulator windowManipulator,
        IWindowEventMonitorService eventMonitor,
        ISnapOverlayView overlayWindow,
        IUiDispatcher uiDispatcher,
        IAppLogger logger,
        IWindowInputProbe? inputProbe = null)
        : this(
            storageService,
            monitorService,
            windowManipulator,
            eventMonitor,
            overlayWindow,
            uiDispatcher,
            logger,
            inputProbe,
            utcNowProvider: null,
            settlePollDelayMs: DefaultSettlePollMs)
    {
    }

    public SmartSnapService(
        IStorageService storageService,
        IMonitorService monitorService,
        IWindowManipulator windowManipulator,
        IWindowEventMonitorService eventMonitor,
        ISnapOverlayView overlayWindow,
        IUiDispatcher uiDispatcher,
        IAppLogger logger,
        IWindowInputProbe? inputProbe,
        Func<DateTime>? utcNowProvider,
        int settlePollDelayMs = DefaultSettlePollMs)
    {
        _storageService = storageService;
        _monitorService = monitorService;
        _windowManipulator = windowManipulator;
        _eventMonitor = eventMonitor;
        _overlayWindow = overlayWindow;
        _uiDispatcher = uiDispatcher;
        _logger = logger;
        _inputProbe = inputProbe ?? NativeWindowInputProbe.Instance;
        _utcNowProvider = utcNowProvider ?? (() => DateTime.UtcNow);
        _settlePollDelayMs = Math.Clamp(settlePollDelayMs, 1, 100);

        _dragTimer = _uiDispatcher.CreateRenderTicker(OnDragTimerTick);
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
        _lastOverlayState = OverlayRenderState.Hidden;
        _cachedShiftTiles = null;
        _cachedShiftTilesMonitorKey = string.Empty;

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
        _uiDispatcher.BeginInvoke(() => HandleMoveSizeStarted(hwnd));
    }

    private void OnMoveSizeEnded(nint hwnd)
    {
        _uiDispatcher.BeginInvoke(() => HandleMoveSizeEnded(hwnd));
    }

    private void OnWindowDestroyed(nint hwnd)
    {
        if (_dragHwnd == hwnd)
        {
            _uiDispatcher.BeginInvoke(CancelDragSession);
        }
    }

    private void HandleMoveSizeStarted(nint hwnd)
    {
        if (_disposed || !_smartSnapEnabled || (!_edgeEnabled && !_shiftGridEnabled))
        {
            return;
        }

        if (hwnd == nint.Zero || hwnd == _overlayWindow.Handle || !_inputProbe.IsWindow(hwnd))
        {
            return;
        }

        (uint pid, _, bool isElevated) = _inputProbe.GetProcessInfo(hwnd);
        if (pid == 0 || pid == _inputProbe.CurrentProcessId || (isElevated && !_inputProbe.IsCurrentProcessElevated))
        {
            return;
        }

        string className = _inputProbe.GetClassName(hwnd);
        if (SystemWindowFilter.IsExcludedClass(className))
        {
            return;
        }

        if (!_inputProbe.TryGetCursorPos(out int cursorX, out int cursorY))
        {
            return;
        }

        // Отсекаем сессию ТОЛЬКО если курсор попал строго в рамку изменения размера (HTLEFT..HTBOTTOMRIGHT).
        // HTCLIENT и HTCAPTION (частый случай для Electron/Chromium) никогда не отсекаем.
        int startHit = _inputProbe.QueryHitTest(hwnd, cursorX, cursorY, timeoutMs: 50);
        if (WindowInspector.IsResizeHitCode(startHit))
        {
            return;
        }

        if (!_inputProbe.TryGetBounds(hwnd, out WindowRect rawBounds, out _))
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
        _lastOverlayState = OverlayRenderState.Hidden;
        _dragTimer.Start();
    }

    private void OnDragTimerTick()
    {
        if (_disposed || _dragHwnd == nint.Zero || !_inputProbe.IsWindow(_dragHwnd))
        {
            CancelDragSession();
            return;
        }

        DateTime nowUtc = _utcNowProvider();

        // Страховка по состоянию левой кнопки мыши: если отпущена > 150 мс назад без MoveSizeEnded (Esc / закрытие).
        bool lbuttonDown = _inputProbe.IsKeyDown(NativeConstants.VK_LBUTTON);
        if (!lbuttonDown)
        {
            _lbuttonReleasedAtUtc ??= nowUtc;
            if ((nowUtc - _lbuttonReleasedAtUtc.Value).TotalMilliseconds >= LButtonReleaseGraceMs)
            {
                CancelDragSession();
                return;
            }
        }
        else
        {
            _lbuttonReleasedAtUtc = null;
        }

        if (_inputProbe.TryGetBounds(_dragHwnd, out WindowRect currentRaw, out _))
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

        if (!_inputProbe.TryGetCursorPos(out int cursorX, out int cursorY))
        {
            return;
        }

        MonitorInfo? monitor = FindMonitorForCursor(cursorX, cursorY);
        if (monitor is null)
        {
            _activeZone = null;
            _activeMonitor = null;
            HideOverlayIfVisible();
            return;
        }

        bool modifierDown = IsGridModifierPressed();
        if (modifierDown && _shiftGridEnabled)
        {
            _pendingBoundaryZone = null;
            string monitorKey = $"{monitor.DeviceName}|{monitor.WorkArea.Left},{monitor.WorkArea.Top},{monitor.WorkArea.Width}x{monitor.WorkArea.Height}";
            if (_cachedShiftTiles is null || !string.Equals(_cachedShiftTilesMonitorKey, monitorKey, StringComparison.Ordinal))
            {
                _cachedShiftTiles = SnapZoneCalculator.GetShiftGridTiles(monitor, _gridOptions);
                _cachedShiftTilesMonitorKey = monitorKey;
            }

            IReadOnlyList<SnapGridTile> tiles = _cachedShiftTiles;
            SnapGridTile? hovered = SnapZoneCalculator.HitTestShiftGrid(cursorX, cursorY, tiles);
            _activeMonitor = monitor;
            _activeZone = hovered?.TargetZone;

            var nextState = new OverlayRenderState(
                OverlayRenderMode.ShiftGrid,
                monitor.DeviceName,
                hovered?.TargetZone.Kind,
                ModifierPressed: true);

            if (nextState != _lastOverlayState)
            {
                _overlayWindow.ShowShiftGrid(monitor, tiles, hovered, _gridColorHex, _gridOpacity, GetGridModifierLabel());
                _lastOverlayState = nextState;
                if (_overlayWindow.Handle != nint.Zero)
                {
                    _eventMonitor.RegisterIgnoredWindow(_overlayWindow.Handle);
                }
            }

            return;
        }

        if (!_edgeEnabled)
        {
            _activeZone = null;
            _activeMonitor = null;
            HideOverlayIfVisible();
            return;
        }

        SnapZoneDefinition? edgeZone = SnapZoneCalculator.HitTestEdgeZone(cursorX, cursorY, monitor);
        if (edgeZone is null)
        {
            _pendingBoundaryZone = null;
            _activeZone = null;
            _activeMonitor = null;
            HideOverlayIfVisible();
            return;
        }

        if (IsNearSharedMonitorEdge(cursorX, cursorY, monitor))
        {
            if (_pendingBoundaryZone != edgeZone.Kind)
            {
                _pendingBoundaryZone = edgeZone.Kind;
                _pendingBoundarySinceUtc = nowUtc;
                return;
            }

            if ((nowUtc - _pendingBoundarySinceUtc).TotalMilliseconds < SharedEdgeHoldDelayMs)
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

        var nextEdgeState = new OverlayRenderState(
            OverlayRenderMode.EdgePreview,
            monitor.DeviceName,
            edgeZone.Kind,
            ModifierPressed: false);

        if (nextEdgeState != _lastOverlayState)
        {
            _overlayWindow.ShowEdgePreview(monitor, edgeZone, _gridColorHex, _gridOpacity);
            _lastOverlayState = nextEdgeState;
            if (_overlayWindow.Handle != nint.Zero)
            {
                _eventMonitor.RegisterIgnoredWindow(_overlayWindow.Handle);
            }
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

        return _inputProbe.IsKeyDown(vk);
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

        if (zone is null || monitor is null || !_inputProbe.IsWindow(targetHwnd))
        {
            return;
        }

        _ = ApplySnapAfterDragAsync(targetHwnd, zone, monitor);
    }

    private async Task ApplySnapAfterDragAsync(nint hwnd, SnapZoneDefinition zone, MonitorInfo monitor)
    {
        try
        {
            SavedWindowState targetState = zone.Kind == SnapZoneKind.FullWorkArea
                ? SavedWindowState.Maximized
                : SavedWindowState.Normal;

            // Адаптивное ожидание завершения возможной анимации Aero Snap / Snap Layouts Win11:
            // поллинг каждые 25 мс до двух одинаковых GetWindowRect (и IsZoomed) подряд, потолок 260 мс.
            WindowRect? lastRect = _inputProbe.TryGetBounds(hwnd, out WindowRect initialRaw, out _) ? initialRaw : null;
            bool lastZoomed = _inputProbe.IsZoomed(hwnd);
            int stableCount = 0;
            int waitedMs = 0;

            while (waitedMs < MaxSettleWaitMs)
            {
                await Task.Delay(_settlePollDelayMs).ConfigureAwait(false);
                waitedMs += _settlePollDelayMs;

                if (_disposed || !_inputProbe.IsWindow(hwnd))
                {
                    return;
                }

                bool currentZoomed = _inputProbe.IsZoomed(hwnd);
                WindowRect? currentRect = _inputProbe.TryGetBounds(hwnd, out WindowRect raw, out _) ? raw : null;

                bool sameRect = lastRect is not null &&
                                currentRect is not null &&
                                lastRect.Left == currentRect.Left &&
                                lastRect.Top == currentRect.Top &&
                                lastRect.Width == currentRect.Width &&
                                lastRect.Height == currentRect.Height;

                if (sameRect && currentZoomed == lastZoomed)
                {
                    stableCount++;
                    if (stableCount >= 2)
                    {
                        break;
                    }
                }
                else
                {
                    stableCount = 0;
                }

                lastRect = currentRect;
                lastZoomed = currentZoomed;
            }

            if (_disposed || !_inputProbe.IsWindow(hwnd))
            {
                return;
            }

            // Если Windows 11 успел максимизировать окно при отпускании у верхнего края, снимаем максимизацию перед позиционированием.
            if (targetState == SavedWindowState.Normal && _inputProbe.IsZoomed(hwnd))
            {
                _inputProbe.RestoreWindow(hwnd);
            }

            WindowMoveStatus status = await _windowManipulator
                .MoveWindowAsync(hwnd, zone.Bounds, monitor, targetState)
                .ConfigureAwait(false);

            if (status != WindowMoveStatus.Success)
            {
                _logger.Warn($"Привязка окна 0x{hwnd:X} к зоне «{zone.DisplayName}» завершилась со статусом {status}.");
            }

            if (!_disposed && _inputProbe.IsWindow(hwnd))
            {
                SnapApplied?.Invoke(hwnd);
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

            bool overlapY = cursorY >= other.Bounds.Top && cursorY < other.Bounds.Bottom;
            bool overlapX = cursorX >= other.Bounds.Left && cursorX < other.Bounds.Right;

            if (nearLeft && Math.Abs(other.Bounds.Right - current.Bounds.Left) <= 4 && overlapY) return true;
            if (nearRight && Math.Abs(other.Bounds.Left - current.Bounds.Right) <= 4 && overlapY) return true;
            if (nearTop && Math.Abs(other.Bounds.Bottom - current.Bounds.Top) <= 4 && overlapX) return true;
            if (nearBottom && Math.Abs(other.Bounds.Top - current.Bounds.Bottom) <= 4 && overlapX) return true;
        }

        return false;
    }

    private void HideOverlayIfVisible()
    {
        if (_lastOverlayState.Mode != OverlayRenderMode.Hidden)
        {
            _lastOverlayState = OverlayRenderState.Hidden;
            _overlayWindow.HideOverlay();
        }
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
        _lastOverlayState = OverlayRenderState.Hidden;
        _cachedShiftTiles = null;
        _cachedShiftTilesMonitorKey = string.Empty;
        _overlayWindow.HideOverlay();
    }

    public async Task ShowGridPreviewAsync(TimeSpan duration, CancellationToken ct = default)
    {
        if (_disposed || _dragHwnd != nint.Zero || duration <= TimeSpan.Zero)
        {
            return;
        }

        MonitorInfo? monitor = null;
        if (_inputProbe.TryGetCursorPos(out int x, out int y))
        {
            monitor = _monitorService.GetMonitorAtPoint(x, y);
        }

        monitor ??= _monitorService.GetMonitors().FirstOrDefault();
        if (monitor is null)
        {
            return;
        }

        IReadOnlyList<SnapGridTile> tiles = SnapZoneCalculator.GetShiftGridTiles(monitor, _gridOptions);
        if (tiles.Count == 0)
        {
            return;
        }

        CancellationTokenSource localCts;
        lock (_previewSync)
        {
            _previewCts?.Cancel();
            _previewCts?.Dispose();
            localCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            _previewCts = localCts;
        }

        _uiDispatcher.BeginInvoke(() =>
        {
            if (_disposed || _dragHwnd != nint.Zero)
            {
                return;
            }

            _overlayWindow.ShowShiftGrid(
                monitor,
                tiles,
                hoveredTile: null,
                _gridColorHex,
                _gridOpacity,
                GetGridModifierLabel());
        });

        try
        {
            await Task.Delay(duration, localCts.Token);
        }
        catch (OperationCanceledException)
        {
            // Отмена или повторный клик — просто закрываем оверлей, если он актуален.
        }
        finally
        {
            bool isCurrent;
            lock (_previewSync)
            {
                isCurrent = ReferenceEquals(_previewCts, localCts);
                if (isCurrent)
                {
                    _previewCts = null;
                }
            }

            localCts.Dispose();

            if (isCurrent && !_disposed && _dragHwnd == nint.Zero)
            {
                _uiDispatcher.BeginInvoke(() =>
                {
                    if (!_disposed && _dragHwnd == nint.Zero)
                    {
                        _overlayWindow.HideOverlay();
                    }
                });
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        lock (_previewSync)
        {
            _previewCts?.Cancel();
            _previewCts?.Dispose();
            _previewCts = null;
        }

        _dragTimer.Dispose();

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

        _uiDispatcher.BeginInvoke(() =>
        {
            if (_overlayWindow.Handle != nint.Zero)
            {
                _eventMonitor.UnregisterIgnoredWindow(_overlayWindow.Handle);
            }

            _overlayWindow.ForceClose();
        });
    }
}
