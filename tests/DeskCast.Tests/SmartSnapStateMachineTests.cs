using DeskCast.Core.Models;
using DeskCast.Core.Services;
using DeskCast.Core.Services.Interfaces;
using Xunit;

namespace DeskCast.Tests;

public sealed class SmartSnapStateMachineTests
{
    private const int VkLButton = 0x01;
    private const int VkShift = 0x10;
    private const int HtCaption = 2;
    private const int HtClient = 1;
    private const int HtRight = 11;
    private const int HtBottomRight = 17;

    private static MonitorInfo CreateMonitor(string id, string device, int left, int top, int width, int height, bool isPrimary = false) =>
        new()
        {
            DeviceId = id,
            DeviceName = device,
            FriendlyName = device,
            Bounds = new WindowRect(left, top, width, height),
            WorkArea = new WindowRect(left, top, width, height - 40),
            DpiX = 96,
            DpiY = 96,
            ScaleFactor = 1.0,
            Orientation = height > width ? MonitorOrientation.Portrait : MonitorOrientation.Landscape,
            IsPrimary = isPrimary
        };

    [Fact]
    public void MoveSizeStart_ResizeBorderHitTest_DoesNotStartDragSession()
    {
        var mon = CreateMonitor("M1", @"\\.\DISPLAY1", 0, 0, 1920, 1080, isPrimary: true);
        var harness = new SmartSnapHarness([mon]);
        harness.Probe.CursorX = 1000;
        harness.Probe.CursorY = 500;
        harness.Probe.HitTestResult = HtBottomRight;

        harness.Events.RaiseMoveSizeStarted(0x1001);

        Assert.False(harness.Dispatcher.LastTimer!.IsRunning);
        Assert.Equal(0, harness.Overlay.ShowEdgeCalls);
        Assert.Equal(0, harness.Overlay.ShowShiftCalls);

        // Также проверяем HTRIGHT.
        harness.Probe.HitTestResult = HtRight;
        harness.Events.RaiseMoveSizeStarted(0x1001);
        Assert.False(harness.Dispatcher.LastTimer.IsRunning);
    }

    [Fact]
    public void MoveSizeStart_ExcludedSystemClass_DoesNotStartDragSession()
    {
        var mon = CreateMonitor("M1", @"\\.\DISPLAY1", 0, 0, 1920, 1080, isPrimary: true);
        var harness = new SmartSnapHarness([mon]);
        harness.Probe.ClassName = "Shell_TrayWnd";

        harness.Events.RaiseMoveSizeStarted(0x1001);

        Assert.False(harness.Dispatcher.LastTimer!.IsRunning);
    }

    [Fact]
    public void DragTick_TwoConsecutiveResizeGeometryChanges_CancelsSession()
    {
        var mon = CreateMonitor("M1", @"\\.\DISPLAY1", 0, 0, 1920, 1080, isPrimary: true);
        var harness = new SmartSnapHarness([mon]);
        harness.Probe.HitTestResult = HtClient; // Не подтверждённый HTCAPTION (типично для Electron/Chromium).
        harness.Probe.RawBounds = new WindowRect(100, 100, 800, 600);
        harness.Probe.CursorX = 500;
        harness.Probe.CursorY = 500;

        harness.Events.RaiseMoveSizeStarted(0x1001);
        Assert.True(harness.Dispatcher.LastTimer!.IsRunning);

        // 1-й тик ресайза (левая граница неподвижна, ширина выросла).
        harness.Probe.RawBounds = new WindowRect(100, 100, 820, 600);
        harness.Dispatcher.LastTimer.FireTick();
        Assert.True(harness.Dispatcher.LastTimer.IsRunning);

        // 2-й тик ресайза подряд — сессия должна отмениться.
        harness.Probe.RawBounds = new WindowRect(100, 100, 845, 600);
        harness.Dispatcher.LastTimer.FireTick();
        Assert.False(harness.Dispatcher.LastTimer.IsRunning);
        Assert.True(harness.Overlay.HideCalls > 0);
    }

    [Fact]
    public void DragTick_LeftButtonReleasedWithoutMoveSizeEnd_CancelsAfter150Ms()
    {
        var mon = CreateMonitor("M1", @"\\.\DISPLAY1", 0, 0, 1920, 1080, isPrimary: true);
        var harness = new SmartSnapHarness([mon]);
        harness.Probe.CursorX = 500;
        harness.Probe.CursorY = 500;

        harness.Events.RaiseMoveSizeStarted(0x1001);
        Assert.True(harness.Dispatcher.LastTimer!.IsRunning);

        // Отпускаем ЛКМ без MoveSizeEnded (например, отмена через Esc).
        harness.Probe.KeysDown.Remove(VkLButton);
        harness.Dispatcher.LastTimer.FireTick();
        Assert.True(harness.Dispatcher.LastTimer.IsRunning);

        harness.AdvanceTimeMs(100);
        harness.Dispatcher.LastTimer.FireTick();
        Assert.True(harness.Dispatcher.LastTimer.IsRunning);

        harness.AdvanceTimeMs(60); // Суммарно 160 мс >= 150 мс.
        harness.Dispatcher.LastTimer.FireTick();
        Assert.False(harness.Dispatcher.LastTimer.IsRunning);
    }

    [Fact]
    public void DragTick_CursorMovesWithinSameShiftTile_RedrawsOverlayOnlyOnce()
    {
        var mon = CreateMonitor("M1", @"\\.\DISPLAY1", 0, 0, 1920, 1080, isPrimary: true);
        var harness = new SmartSnapHarness([mon]);
        var tiles = SnapZoneCalculator.GetShiftGridTiles(mon, new SnapGridOptions());
        SnapGridTile targetTile = tiles.First(t => t.TargetZone.Kind == SnapZoneKind.LeftHalf);

        harness.Probe.KeysDown.Add(VkShift);
        harness.Probe.CursorX = targetTile.TileBounds.Left + 20;
        harness.Probe.CursorY = targetTile.TileBounds.Top + 20;

        harness.Events.RaiseMoveSizeStarted(0x1001);

        // 10 тиков движения курсора внутри одной и той же плитки = ровно 1 вызов ShowShiftGrid (оптимизация A-12).
        for (int i = 0; i < 10; i++)
        {
            harness.Probe.CursorX = targetTile.TileBounds.Left + 20 + i * 2;
            harness.Probe.CursorY = targetTile.TileBounds.Top + 20 + i * 2;
            harness.Dispatcher.LastTimer!.FireTick();
        }

        Assert.Equal(1, harness.Overlay.ShowShiftCalls);
        Assert.Equal(SnapZoneKind.LeftHalf, harness.Overlay.LastHoveredTile?.TargetZone.Kind);

        // Переходим в другую плитку — ровно 1 дополнительный вызов перерисовки.
        SnapGridTile rightTile = tiles.First(t => t.TargetZone.Kind == SnapZoneKind.RightHalf);
        harness.Probe.CursorX = rightTile.TileBounds.Left + 20;
        harness.Probe.CursorY = rightTile.TileBounds.Top + 20;
        harness.Dispatcher.LastTimer!.FireTick();

        Assert.Equal(2, harness.Overlay.ShowShiftCalls);
        Assert.Equal(SnapZoneKind.RightHalf, harness.Overlay.LastHoveredTile?.TargetZone.Kind);
    }

    [Fact]
    public void DragTick_SharedMonitorEdge_Requires180MsHoldDelay_AndChecksOrthogonalAxis()
    {
        // L-образная конфигурация:
        // M1 (основной) [0..1920, 0..1080]
        // M2 (справа, смещён вниз) [1920..3000, 500..1580] -> общий стык по X=1920 есть только при Y в [500..1080).
        var m1 = CreateMonitor("M1", @"\\.\DISPLAY1", 0, 0, 1920, 1080, isPrimary: true);
        var m2 = CreateMonitor("M2", @"\\.\DISPLAY2", 1920, 500, 1080, 1080, isPrimary: false);
        var harness = new SmartSnapHarness([m1, m2]);

        // 1. Курсор на правом крае M1 в зоне перекрытия с M2 по Y (Y=600) — требуется задержка 180 мс.
        harness.Probe.CursorX = 1915;
        harness.Probe.CursorY = 600;
        harness.Events.RaiseMoveSizeStarted(0x1001);

        harness.Dispatcher.LastTimer!.FireTick();
        Assert.Equal(0, harness.Overlay.ShowEdgeCalls);

        harness.AdvanceTimeMs(120);
        harness.Dispatcher.LastTimer.FireTick();
        Assert.Equal(0, harness.Overlay.ShowEdgeCalls);

        harness.AdvanceTimeMs(70); // Итого 190 мс >= 180 мс.
        harness.Dispatcher.LastTimer.FireTick();
        Assert.Equal(1, harness.Overlay.ShowEdgeCalls);
        Assert.Equal(SnapZoneKind.RightHalf, harness.Overlay.LastEdgeZone?.Kind);

        // Сброс: уводим курсор в центр экрана.
        harness.Probe.CursorX = 960;
        harness.Probe.CursorY = 540;
        harness.Dispatcher.LastTimer.FireTick();

        // 2. Курсор на правом крае M1 при Y=100 (M2 начинается только с Y=500 -> нет перекрытия по ортогональной оси!).
        // Зона должна сработать мгновенно без 180 мс задержки.
        harness.Probe.CursorX = 1915;
        harness.Probe.CursorY = 100;
        harness.Dispatcher.LastTimer.FireTick();

        Assert.Equal(2, harness.Overlay.ShowEdgeCalls);
        Assert.Equal(SnapZoneKind.TopRightQuarter, harness.Overlay.LastEdgeZone?.Kind);
    }

    [Fact]
    public void DragTick_SwitchBetweenEdgeAndShiftGrid_UpdatesOverlayCleanly()
    {
        var mon = CreateMonitor("M1", @"\\.\DISPLAY1", 0, 0, 1920, 1080, isPrimary: true);
        var harness = new SmartSnapHarness([mon]);

        // Старт у левого края без Shift -> EdgePreview.
        harness.Probe.CursorX = 5;
        harness.Probe.CursorY = 500;
        harness.Events.RaiseMoveSizeStarted(0x1001);
        harness.Dispatcher.LastTimer!.FireTick();

        Assert.Equal(1, harness.Overlay.ShowEdgeCalls);
        Assert.Equal(0, harness.Overlay.ShowShiftCalls);

        // Зажимаем Shift -> переключение в ShiftGrid.
        harness.Probe.KeysDown.Add(VkShift);
        harness.Dispatcher.LastTimer.FireTick();
        Assert.Equal(1, harness.Overlay.ShowShiftCalls);

        // Отпускаем Shift у правого края -> возврат в EdgePreview.
        harness.Probe.KeysDown.Remove(VkShift);
        harness.Probe.CursorX = 1915;
        harness.Probe.CursorY = 500;
        harness.Dispatcher.LastTimer.FireTick();

        Assert.Equal(2, harness.Overlay.ShowEdgeCalls);
        Assert.Equal(SnapZoneKind.RightHalf, harness.Overlay.LastEdgeZone?.Kind);
    }

    [Fact]
    public async Task MoveSizeEnd_WithActiveZone_CallsMoveWindowWithExpectedState_AndRestoresWin11MaximizedWindow()
    {
        var mon = CreateMonitor("M1", @"\\.\DISPLAY1", 0, 0, 1920, 1080, isPrimary: true);
        var harness = new SmartSnapHarness([mon]);

        // 1. Зона FullWorkArea -> SavedWindowState.Maximized.
        harness.Probe.CursorX = 960;
        harness.Probe.CursorY = 4;
        harness.Events.RaiseMoveSizeStarted(0x1001);
        harness.Dispatcher.LastTimer!.FireTick();
        harness.Events.RaiseMoveSizeEnded(0x1001);

        var firstMove = await harness.Manipulator.WaitForMoveAsync();
        Assert.Equal((nint)0x1001, firstMove.Hwnd);
        Assert.Equal(SavedWindowState.Maximized, firstMove.State);

        // 2. Зона LeftHalf -> SavedWindowState.Normal; имитируем, что Win11 Aero Snap успел максимизировать окно.
        harness.Manipulator.ResetWaiter();
        harness.Probe.IsZoomedValue = true;
        harness.Probe.CursorX = 4;
        harness.Probe.CursorY = 500;
        harness.Events.RaiseMoveSizeStarted(0x1002);
        harness.Dispatcher.LastTimer.FireTick();
        harness.Events.RaiseMoveSizeEnded(0x1002);

        var secondMove = await harness.Manipulator.WaitForMoveAsync();
        Assert.Equal((nint)0x1002, secondMove.Hwnd);
        Assert.Equal(SavedWindowState.Normal, secondMove.State);
        Assert.Contains((nint)0x1002, harness.Probe.RestoredHandles);
    }

    [Fact]
    public void WindowDestroyedDuringDrag_CancelsSessionAndHidesOverlay()
    {
        var mon = CreateMonitor("M1", @"\\.\DISPLAY1", 0, 0, 1920, 1080, isPrimary: true);
        var harness = new SmartSnapHarness([mon]);
        harness.Probe.CursorX = 5;
        harness.Probe.CursorY = 500;

        harness.Events.RaiseMoveSizeStarted(0x1001);
        harness.Dispatcher.LastTimer!.FireTick();
        Assert.True(harness.Dispatcher.LastTimer.IsRunning);
        int hidesBefore = harness.Overlay.HideCalls;

        harness.Events.RaiseWindowDestroyed(0x1001);

        Assert.False(harness.Dispatcher.LastTimer.IsRunning);
        Assert.True(harness.Overlay.HideCalls > hidesBefore);
    }

    private sealed class SmartSnapHarness : IDisposable
    {
        private DateTime _now = new(2026, 12, 13, 12, 0, 0, DateTimeKind.Utc);

        public FakeMonitorService Monitors { get; }
        public FakeWindowEventMonitor Events { get; } = new();
        public FakeSnapOverlayView Overlay { get; } = new();
        public FakeUiDispatcher Dispatcher { get; } = new();
        public FakeWindowInputProbe Probe { get; } = new();
        public RecordingWindowManipulator Manipulator { get; } = new();
        public SmartSnapService Service { get; }

        public SmartSnapHarness(IReadOnlyList<MonitorInfo> monitors)
        {
            Monitors = new FakeMonitorService(monitors);
            var settings = new AppSettings
            {
                SmartSnapEnabled = true,
                SmartSnapEdgeEnabled = true,
                SmartSnapShiftGridEnabled = true,
                SmartSnapGridModifier = SnapGridModifierKey.Shift
            };
            var storage = new FakeStorageService(settings);
            Service = new SmartSnapService(
                storage,
                Monitors,
                Manipulator,
                Events,
                Overlay,
                Dispatcher,
                new NullLogger(),
                Probe,
                utcNowProvider: () => _now,
                settlePollDelayMs: 1);
            Service.Initialize();
        }

        public void AdvanceTimeMs(int ms) => _now = _now.AddMilliseconds(ms);

        public void Dispose() => Service.Dispose();
    }

    private sealed class FakeSnapOverlayView : ISnapOverlayView
    {
        public nint Handle => 0x9999;
        public int ShowEdgeCalls { get; private set; }
        public int ShowShiftCalls { get; private set; }
        public int HideCalls { get; private set; }
        public SnapZoneDefinition? LastEdgeZone { get; private set; }
        public SnapGridTile? LastHoveredTile { get; private set; }

        public void ShowEdgePreview(MonitorInfo monitor, SnapZoneDefinition zone, string accentColorHex = "AUTO", double fillOpacity = 0.35)
        {
            ShowEdgeCalls++;
            LastEdgeZone = zone;
        }

        public void ShowShiftGrid(MonitorInfo monitor, IReadOnlyList<SnapGridTile> tiles, SnapGridTile? hoveredTile, string accentColorHex = "AUTO", double fillOpacity = 0.35, string modifierKeyLabel = "Shift")
        {
            ShowShiftCalls++;
            LastHoveredTile = hoveredTile;
        }

        public void HideOverlay() => HideCalls++;
        public void ForceClose() { }
    }

    private sealed class FakeWindowInputProbe : IWindowInputProbe
    {
        public bool IsCurrentProcessElevated => false;
        public int CurrentProcessId => 42;
        public string ClassName { get; set; } = "Chrome_WidgetWin_1";
        public int HitTestResult { get; set; } = HtCaption;
        public WindowRect RawBounds { get; set; } = new(100, 100, 800, 600);
        public int CursorX { get; set; } = 500;
        public int CursorY { get; set; } = 500;
        public bool IsZoomedValue { get; set; }
        public HashSet<int> KeysDown { get; } = [VkLButton];
        public List<nint> RestoredHandles { get; } = [];

        public bool IsWindow(nint hwnd) => hwnd != nint.Zero;
        public bool IsZoomed(nint hwnd) => IsZoomedValue;
        public void RestoreWindow(nint hwnd)
        {
            RestoredHandles.Add(hwnd);
            IsZoomedValue = false;
        }
        public nint GetForegroundRootWindow() => 0x1001;
        public (uint ProcessId, string ProcessName, bool IsElevated) GetProcessInfo(nint hwnd) => (777, "chrome", false);
        public string GetClassName(nint hwnd) => ClassName;
        public bool TryGetBounds(nint hwnd, out WindowRect rawBounds, out WindowRect visibleBounds)
        {
            rawBounds = RawBounds.Clone();
            visibleBounds = RawBounds.Clone();
            return true;
        }
        public WindowStyleFlags GetWindowStyleFlags(nint hwnd) => new(true, false, IsZoomedValue, false, false, false, false, true, true);
        public bool IsNotificationStateBlocking() => false;
        public WindowRect? TryGetCaptionButtonBounds(nint hwnd) => null;
        public int QueryHitTest(nint hwnd, int screenX, int screenY, uint timeoutMs = 30) => HitTestResult;
        public bool TryGetCursorPos(out int x, out int y)
        {
            x = CursorX;
            y = CursorY;
            return true;
        }
        public bool IsKeyDown(int virtualKey) => KeysDown.Contains(virtualKey);
        public bool TrySampleScreenLuminance(int screenX, int screenY, out double relativeLuminance)
        {
            relativeLuminance = 0.2;
            return true;
        }
    }

    private sealed class FakeUiDispatcher : IUiDispatcher
    {
        public FakeUiTimer? LastTimer { get; private set; }
        public bool CheckAccess() => true;
        public void Invoke(Action action) => action();
        public void BeginInvoke(Action action) => action();
        public void BeginInvokeRender(Action action) => action();
        public IUiTimer CreateTimer(TimeSpan interval, Action onTick, bool highPriority = false)
        {
            LastTimer = new FakeUiTimer(interval, onTick);
            return LastTimer;
        }
        public IUiTimer CreateRenderTicker(Action onTick) => CreateTimer(TimeSpan.FromMilliseconds(16), onTick, highPriority: true);
    }

    private sealed class FakeUiTimer(TimeSpan interval, Action onTick) : IUiTimer
    {
        public TimeSpan Interval { get; set; } = interval;
        public bool IsRunning { get; private set; }
        public void Start() => IsRunning = true;
        public void Stop() => IsRunning = false;
        public void FireTick()
        {
            if (IsRunning)
            {
                onTick();
            }
        }
        public void Dispose() => IsRunning = false;
    }

    private sealed class FakeWindowEventMonitor : IWindowEventMonitorService
    {
        public event Action<nint>? ForegroundChanged;
        public event Action? MenuStarted;
        public event Action? MenuEnded;
        public event Action<nint>? MoveSizeStarted;
        public event Action<nint>? MoveSizeEnded;
        public event Action<nint>? WindowLocationChanged;
        public event Action<nint>? WindowMinimized;
        public event Action<nint>? WindowRestored;
        public event Action<nint>? WindowDestroyed;
        public event Action<nint, bool>? WindowCloakChanged;

        public nint TrackedLocationHwnd { get; set; }
        public void Acquire() { }
        public void Release() { }
        public void RegisterIgnoredWindow(nint hwnd) { }
        public void UnregisterIgnoredWindow(nint hwnd) { }
        public void Dispose() { }

        public void RaiseMoveSizeStarted(nint hwnd) => MoveSizeStarted?.Invoke(hwnd);
        public void RaiseMoveSizeEnded(nint hwnd) => MoveSizeEnded?.Invoke(hwnd);
        public void RaiseWindowDestroyed(nint hwnd) => WindowDestroyed?.Invoke(hwnd);

        // Подавляем предупреждения о неиспользуемых событиях интерфейса в тесте.
        internal void UnusedEventsHook()
        {
            ForegroundChanged?.Invoke(0);
            MenuStarted?.Invoke();
            MenuEnded?.Invoke();
            WindowLocationChanged?.Invoke(0);
            WindowMinimized?.Invoke(0);
            WindowRestored?.Invoke(0);
            WindowCloakChanged?.Invoke(0, false);
        }
    }

    private sealed class FakeMonitorService(IReadOnlyList<MonitorInfo> monitors) : IMonitorService
    {
        public IReadOnlyList<MonitorInfo> GetMonitors() => monitors;
        public WindowRect GetVirtualScreenBounds() => monitors[0].Bounds;
        public MonitorInfo? GetMonitorForWindow(nint hwnd) => monitors.FirstOrDefault();
        public MonitorInfo? GetMonitorAtPoint(int x, int y) =>
            monitors.FirstOrDefault(m => x >= m.Bounds.Left && x < m.Bounds.Right && y >= m.Bounds.Top && y < m.Bounds.Bottom)
            ?? monitors.FirstOrDefault();
        public void InvalidateCache() { }
    }

    private sealed class RecordingWindowManipulator : IWindowManipulator
    {
        private TaskCompletionSource<(nint Hwnd, WindowRect Bounds, SavedWindowState State)> _tcs =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void ResetWaiter() =>
            _tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<(nint Hwnd, WindowRect Bounds, SavedWindowState State)> WaitForMoveAsync() =>
            _tcs.Task.WaitAsync(TimeSpan.FromSeconds(2));

        public Task<WindowMoveStatus> MoveWindowAsync(nint hwnd, WindowRect targetVisibleBounds, MonitorInfo targetMonitor, SavedWindowState targetState, CancellationToken cancellationToken = default)
        {
            _tcs.TrySetResult((hwnd, targetVisibleBounds, targetState));
            return Task.FromResult(WindowMoveStatus.Success);
        }

        public WindowMoveStatus MinimizeWindow(nint hwnd) => WindowMoveStatus.Success;
        public WindowMoveStatus CloseWindow(nint hwnd) => WindowMoveStatus.Success;
        public void ApplyZOrder(IReadOnlyList<nint> orderedTopToBottom, nint anchorTopHwnd = 0) { }
    }

    private sealed class FakeStorageService(AppSettings settings) : IStorageService
    {
        public string DataDirectory => string.Empty;
        public event Action<AppSettings>? SettingsChanged { add { } remove { } }
        public PresetsFile LoadPresets() => new();
        public void SavePresets(PresetsFile file) { }
        public AppSettings LoadSettings() => settings.Clone();
        public void SaveSettings(AppSettings updated) => settings = updated.Clone();
        public AppSettings UpdateSettings(Action<AppSettings> mutate)
        {
            mutate(settings);
            return settings.Clone();
        }
        public Task ExportPresetsAsync(string filePath, IEnumerable<Preset> presets) => Task.CompletedTask;
        public Task<IReadOnlyList<Preset>> ImportPresetsAsync(string filePath) => Task.FromResult<IReadOnlyList<Preset>>([]);
    }

    private sealed class NullLogger : IAppLogger
    {
        public string LogFilePath => string.Empty;
        public bool VerboseEnabled { get; set; }
        public void Info(string message) { }
        public void Warn(string message) { }
        public void Error(string message, Exception? exception = null) { }
        public void Debug(string message) { }
    }
}
