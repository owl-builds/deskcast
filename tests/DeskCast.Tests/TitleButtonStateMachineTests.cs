using DeskCast.Core.Models;
using DeskCast.Core.Services;
using DeskCast.Core.Services.Interfaces;
using Xunit;

namespace DeskCast.Tests;

public sealed class TitleButtonStateMachineTests
{
    private static MonitorInfo CreateMonitor(string id, string device, int left, int width, int height, bool primary) =>
        new()
        {
            DeviceId = id,
            DeviceName = device,
            FriendlyName = device,
            Bounds = new WindowRect(left, 0, width, height),
            WorkArea = new WindowRect(left, 0, width, height - 40),
            DpiX = 96,
            DpiY = 96,
            ScaleFactor = 1.0,
            Orientation = MonitorOrientation.Landscape,
            IsPrimary = primary
        };

    [Fact]
    public void Refresh_SingleMonitor_HidesButtonAndSkipsHitTests()
    {
        var mon1 = CreateMonitor("M1", @"\\.\DISPLAY1", 0, 1920, 1080, primary: true);
        using var harness = new TitleButtonHarness([mon1]);

        Assert.Equal(0, harness.Probe.HitTestCalls);
        Assert.Equal(0, harness.View.PositionCalls);
        Assert.True(harness.View.HideCalls > 0);
        Assert.Equal(nint.Zero, harness.Events.TrackedLocationHwnd);
    }

    [Fact]
    public void Refresh_SameWindowSameWidth_UsesPlacementCacheWithoutHitTests()
    {
        var mon1 = CreateMonitor("M1", @"\\.\DISPLAY1", 0, 1920, 1080, primary: true);
        var mon2 = CreateMonitor("M2", @"\\.\DISPLAY2", 1920, 1920, 1080, primary: false);
        using var harness = new TitleButtonHarness([mon1, mon2]);

        Assert.Equal(1, harness.View.PositionCalls);
        Assert.Equal((nint)0x2001, harness.Events.TrackedLocationHwnd);
        int hitTestsAfterInitial = harness.Probe.HitTestCalls;
        Assert.True(hitTestsAfterInitial > 0);

        // Перемещаем окно без изменения ширины — должен сработать кэш позиции без новых WM_NCHITTEST.
        harness.Probe.RawBounds = new WindowRect(300, 150, 1000, 700);
        harness.Probe.VisibleBounds = new WindowRect(307, 150, 986, 693);
        harness.Events.RaiseLocationChanged(0x2001);

        Assert.Equal(hitTestsAfterInitial, harness.Probe.HitTestCalls);
        Assert.Equal(2, harness.View.PositionCalls);
    }

    [Fact]
    public void FindCaptionButtonPlacement_RespectsMax20ProbesBudget_On4KWindow_AndStopsOnHang()
    {
        var raw4k = new WindowRect(0, 0, 3840, 2100);
        var visible4k = new WindowRect(7, 0, 3826, 2093);
        var captionBounds = new WindowRect(3680, 0, 140, 32);

        // 1. Вся панель занята HTCLIENT (1): на 4K-окне должно быть не более 20 зондов (а не ~400).
        int probes = 0;
        WindowRect? fallbackRect = TitleButtonPositioner.FindCaptionButtonPlacement(
            raw4k,
            visible4k,
            captionBounds,
            isMaximized: false,
            scaleFactor: 1.0,
            hitTestProvider: (_, _) =>
            {
                probes++;
                return 1;
            },
            out bool usedFallback);

        Assert.True(usedFallback);
        Assert.NotNull(fallbackRect);
        Assert.InRange(probes, 1, TitleButtonPositioner.MaxHitTestProbes);

        // 2. При int.MinValue (зависшее окно / таймаут WM_NCHITTEST) — немедленный выход на 1-м зонде.
        int hangProbes = 0;
        WindowRect? hangRect = TitleButtonPositioner.FindCaptionButtonPlacement(
            raw4k,
            visible4k,
            captionBounds,
            isMaximized: false,
            scaleFactor: 1.0,
            hitTestProvider: (_, _) =>
            {
                hangProbes++;
                return int.MinValue;
            },
            out bool hangFallback);

        Assert.True(hangFallback);
        Assert.NotNull(hangRect);
        Assert.Equal(1, hangProbes);
    }

    [Fact]
    public async Task TransferRequested_DoubleClickWhileInProgress_IgnoresSecondClick()
    {
        var mon1 = CreateMonitor("M1", @"\\.\DISPLAY1", 0, 1920, 1080, primary: true);
        var mon2 = CreateMonitor("M2", @"\\.\DISPLAY2", 1920, 1920, 1080, primary: false);
        using var harness = new TitleButtonHarness([mon1, mon2]);

        var gate = new TaskCompletionSource<WindowMoveStatus>(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Manipulator.NextMoveTask = gate.Task;

        // Быстрый двойной клик по кнопке переноса.
        harness.View.RaiseTransferRequested();
        harness.View.RaiseTransferRequested();

        Assert.Equal(1, harness.Manipulator.MoveCalls);

        gate.SetResult(WindowMoveStatus.Success);
        await Task.Delay(30);

        // После завершения переноса следующий клик снова разрешён.
        harness.Manipulator.NextMoveTask = Task.FromResult(WindowMoveStatus.Success);
        harness.View.RaiseTransferRequested();
        Assert.Equal(2, harness.Manipulator.MoveCalls);
    }

    [Fact]
    public void SetSuspendedTrue_HidesButton_AndSetSuspendedFalse_RestoresButton()
    {
        var mon1 = CreateMonitor("M1", @"\\.\DISPLAY1", 0, 1920, 1080, primary: true);
        var mon2 = CreateMonitor("M2", @"\\.\DISPLAY2", 1920, 1920, 1080, primary: false);
        using var harness = new TitleButtonHarness([mon1, mon2]);

        Assert.Equal(1, harness.View.PositionCalls);
        int hidesBefore = harness.View.HideCalls;

        harness.Service.SetSuspended(true);
        Assert.True(harness.View.HideCalls > hidesBefore);
        Assert.Equal(nint.Zero, harness.Events.TrackedLocationHwnd);

        harness.Service.SetSuspended(false);
        Assert.Equal(2, harness.View.PositionCalls);
        Assert.Equal((nint)0x2001, harness.Events.TrackedLocationHwnd);
    }

    [Fact]
    public void ExcludeCurrentProcess_UpdatesSettingsHidesButtonAndFiresEvent()
    {
        var mon1 = CreateMonitor("M1", @"\\.\DISPLAY1", 0, 1920, 1080, primary: true);
        var mon2 = CreateMonitor("M2", @"\\.\DISPLAY2", 1920, 1920, 1080, primary: false);
        using var harness = new TitleButtonHarness([mon1, mon2]);

        int eventCount = 0;
        harness.Service.ExcludedProcessesChanged += () => eventCount++;
        int hidesBefore = harness.View.HideCalls;

        harness.View.RaiseExcludeCurrentProcessRequested();

        Assert.Equal(1, eventCount);
        Assert.Contains("chrome", harness.Storage.LoadSettings().TitleButtonExcludedProcesses, StringComparer.OrdinalIgnoreCase);
        Assert.True(harness.View.HideCalls > hidesBefore);
        Assert.Equal(nint.Zero, harness.Events.TrackedLocationHwnd);
    }

    [Fact]
    public void SmartSnapApplied_RestoresAndRefreshesButtonAfterDragSnap()
    {
        var mon1 = CreateMonitor("M1", @"\\.\DISPLAY1", 0, 1920, 1080, primary: true);
        var mon2 = CreateMonitor("M2", @"\\.\DISPLAY2", 1920, 1920, 1080, primary: false);
        using var harness = new TitleButtonHarness([mon1, mon2]);

        Assert.Equal(1, harness.View.PositionCalls);

        harness.Events.RaiseMoveSizeStarted(0x2001);
        Assert.Equal(nint.Zero, harness.Events.TrackedLocationHwnd);

        harness.Events.RaiseMoveSizeEnded(0x2001);
        int positionsAfterMoveEnd = harness.View.PositionCalls;

        // Асинхронная привязка Smart Snap завершилась после MoveSizeEnded — кнопка должна пересчитаться и показаться.
        harness.Probe.RawBounds = new WindowRect(0, 0, 960, 1040);
        harness.Probe.VisibleBounds = new WindowRect(7, 0, 946, 1033);
        harness.SnapService.RaiseSnapApplied(0x2001);

        Assert.True(harness.View.PositionCalls > positionsAfterMoveEnd);
        Assert.Equal((nint)0x2001, harness.Events.TrackedLocationHwnd);
    }

    [Fact]
    public void AdaptiveContrast_SamplesLightAndDarkTitleBar_AndFallsBackWhenUnavailable()
    {
        var mon1 = CreateMonitor("M1", @"\\.\DISPLAY1", 0, 1920, 1080, primary: true);
        var mon2 = CreateMonitor("M2", @"\\.\DISPLAY2", 1920, 1920, 1080, primary: false);
        using var harness = new TitleButtonHarness([mon1, mon2], initialSampledLuminance: 0.90);

        Assert.True(harness.View.LastIsLightBackground);

        // Тёмный заголовок (яркость 0.15 < 0.55) на другом окне.
        harness.Probe.SampledLuminance = 0.15;
        harness.Probe.ForegroundHwnd = 0x2002;
        harness.Events.RaiseForegroundChanged(0x2002);
        Assert.False(harness.View.LastIsLightBackground);

        // Если BitBlt недоступен — fallback на противоположную от тёмной темы (false при IsDarkThemeActive=true).
        harness.Probe.CanSampleLuminance = false;
        harness.Probe.ForegroundHwnd = 0x2003;
        harness.Events.RaiseForegroundChanged(0x2003);
        Assert.False(harness.View.LastIsLightBackground);
    }

    [Fact]
    public void FindCaptionButtonPlacement_CompactStepFindsNarrowFreeSpaceOnWideExplorerWindow()
    {
        var raw = new WindowRect(0, 0, 1920, 1040);
        var visible = new WindowRect(7, 0, 1906, 1033);
        var captionBounds = new WindowRect(1760, 0, 140, 32);

        // Имитация Проводника Win10 с контекстной вкладкой «Управление»: узкий свободный участок HTCAPTION 55 px
        // прямо левее кнопок управления [1695..1750], а левее — кнопки/вкладки (HTCLIENT = 1).
        WindowRect? rect = TitleButtonPositioner.FindCaptionButtonPlacement(
            raw,
            visible,
            captionBounds,
            isMaximized: false,
            scaleFactor: 1.0,
            hitTestProvider: (x, _) => (x >= 1695 && x <= 1755) ? 2 : 1,
            out bool usedFallback);

        Assert.False(usedFallback);
        Assert.NotNull(rect);
        Assert.InRange(rect!.Left, 1695, 1755 - rect.Width);
    }

    private sealed class TitleButtonHarness : IDisposable
    {
        public FakeStorageService Storage { get; }
        public FakeMonitorService Monitors { get; }
        public FakeWindowManipulator Manipulator { get; } = new();
        public FakeWindowEventMonitor Events { get; } = new();
        public FakeTitleButtonView View { get; } = new();
        public FakeUiDispatcher Dispatcher { get; } = new();
        public FakeWindowInputProbe Probe { get; } = new();
        public FakeSmartSnapService SnapService { get; } = new();
        public TitleButtonService Service { get; }

        public TitleButtonHarness(IReadOnlyList<MonitorInfo> monitors, double initialSampledLuminance = 0.15)
        {
            Monitors = new FakeMonitorService(monitors);
            Storage = new FakeStorageService(new AppSettings { TitleButtonEnabled = true });
            Probe.SampledLuminance = initialSampledLuminance;
            Service = new TitleButtonService(
                Storage,
                Monitors,
                Manipulator,
                Events,
                View,
                Dispatcher,
                new NullLogger(),
                Probe,
                SnapService);
            Service.Initialize();
        }

        public void Dispose() => Service.Dispose();
    }

    private sealed class FakeTitleButtonView : ITitleButtonView
    {
        public nint Handle => 0x8888;
        public event Action? TransferRequested;
        public event Action? ExcludeCurrentProcessRequested;

        public int PositionCalls { get; private set; }
        public int HideCalls { get; private set; }
        public WindowRect? LastRect { get; private set; }
        public bool LastIsLightBackground { get; private set; }

        public void PositionOverTarget(WindowRect rectPx, nint targetHwnd, string processName, bool isLightBackground = false)
        {
            PositionCalls++;
            LastRect = rectPx;
            LastIsLightBackground = isLightBackground;
        }

        public void HideButton() => HideCalls++;
        public void ForceClose() { }

        public void RaiseTransferRequested() => TransferRequested?.Invoke();
        public void RaiseExcludeCurrentProcessRequested() => ExcludeCurrentProcessRequested?.Invoke();
    }

    private sealed class FakeWindowInputProbe : IWindowInputProbe
    {
        public bool IsCurrentProcessElevated => false;
        public int CurrentProcessId => 42;
        public nint ForegroundHwnd { get; set; } = 0x2001;
        public WindowRect RawBounds { get; set; } = new(100, 100, 1000, 700);
        public WindowRect VisibleBounds { get; set; } = new(107, 100, 986, 693);
        public int HitTestCalls { get; private set; }
        public bool CanSampleLuminance { get; set; } = true;
        public double SampledLuminance { get; set; } = 0.15;

        public bool IsWindow(nint hwnd) => hwnd != nint.Zero;
        public bool IsZoomed(nint hwnd) => false;
        public void RestoreWindow(nint hwnd) { }
        public nint GetForegroundRootWindow() => ForegroundHwnd;
        public (uint ProcessId, string ProcessName, bool IsElevated) GetProcessInfo(nint hwnd) => (777, "chrome", false);
        public string GetClassName(nint hwnd) => "Chrome_WidgetWin_1";
        public bool TryGetBounds(nint hwnd, out WindowRect rawBounds, out WindowRect visibleBounds)
        {
            rawBounds = RawBounds.Clone();
            visibleBounds = VisibleBounds.Clone();
            return true;
        }
        public WindowStyleFlags GetWindowStyleFlags(nint hwnd) => new(true, false, false, false, false, false, false, true, true);
        public bool IsNotificationStateBlocking() => false;
        public WindowRect? TryGetCaptionButtonBounds(nint hwnd) => new(845, 1, 138, 30);
        public int QueryHitTest(nint hwnd, int screenX, int screenY, uint timeoutMs = 30)
        {
            HitTestCalls++;
            return 2; // HTCAPTION
        }
        public bool TryGetCursorPos(out int x, out int y) { x = 0; y = 0; return true; }
        public bool IsKeyDown(int virtualKey) => false;
        public bool TrySampleScreenLuminance(int screenX, int screenY, out double relativeLuminance)
        {
            relativeLuminance = SampledLuminance;
            return CanSampleLuminance;
        }
    }

    private sealed class FakeWindowManipulator : IWindowManipulator
    {
        public int MoveCalls { get; private set; }
        public Task<WindowMoveStatus> NextMoveTask { get; set; } = Task.FromResult(WindowMoveStatus.Success);

        public Task<WindowMoveStatus> MoveWindowAsync(nint hwnd, WindowRect targetVisibleBounds, MonitorInfo targetMonitor, SavedWindowState targetState, CancellationToken cancellationToken = default)
        {
            MoveCalls++;
            return NextMoveTask;
        }

        public WindowMoveStatus MinimizeWindow(nint hwnd) => WindowMoveStatus.Success;
        public WindowMoveStatus CloseWindow(nint hwnd) => WindowMoveStatus.Success;
        public void ApplyZOrder(IReadOnlyList<nint> orderedTopToBottom, nint anchorTopHwnd = 0) { }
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

        public void RaiseLocationChanged(nint hwnd) => WindowLocationChanged?.Invoke(hwnd);
        public void RaiseForegroundChanged(nint hwnd) => ForegroundChanged?.Invoke(hwnd);
        public void RaiseMoveSizeStarted(nint hwnd) => MoveSizeStarted?.Invoke(hwnd);
        public void RaiseMoveSizeEnded(nint hwnd) => MoveSizeEnded?.Invoke(hwnd);

        internal void UnusedEventsHook()
        {
            MenuStarted?.Invoke();
            MenuEnded?.Invoke();
            WindowMinimized?.Invoke(0);
            WindowRestored?.Invoke(0);
            WindowDestroyed?.Invoke(0);
            WindowCloakChanged?.Invoke(0, false);
        }
    }

    private sealed class FakeSmartSnapService : ISmartSnapService
    {
        public event Action<nint>? SnapApplied;
        public void Initialize() { }
        public void ReloadSettings(AppSettings settings) { }
        public Task ShowGridPreviewAsync(TimeSpan duration, CancellationToken ct = default) => Task.CompletedTask;
        public void Dispose() { }
        public void RaiseSnapApplied(nint hwnd) => SnapApplied?.Invoke(hwnd);
    }

    private sealed class FakeMonitorService(IReadOnlyList<MonitorInfo> monitors) : IMonitorService
    {
        public IReadOnlyList<MonitorInfo> GetMonitors() => monitors;
        public WindowRect GetVirtualScreenBounds() => monitors[0].Bounds;
        public MonitorInfo? GetMonitorForWindow(nint hwnd) => monitors.FirstOrDefault();
        public MonitorInfo? GetMonitorAtPoint(int x, int y) => monitors.FirstOrDefault();
        public void InvalidateCache() { }
    }

    private sealed class FakeUiDispatcher : IUiDispatcher
    {
        public bool CheckAccess() => true;
        public void Invoke(Action action) => action();
        public void BeginInvoke(Action action) => action();
        public void BeginInvokeRender(Action action) => action();
        public IUiTimer CreateTimer(TimeSpan interval, Action onTick, bool highPriority = false) => new NoopTimer(interval);
        public IUiTimer CreateRenderTicker(Action onTick) => new NoopTimer(TimeSpan.FromMilliseconds(16));

        private sealed class NoopTimer(TimeSpan interval) : IUiTimer
        {
            public TimeSpan Interval { get; set; } = interval;
            public void Start() { }
            public void Stop() { }
            public void Dispose() { }
        }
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
