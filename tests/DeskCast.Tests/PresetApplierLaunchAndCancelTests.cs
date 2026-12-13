using DeskCast.Core.Models;
using DeskCast.Core.Services;
using DeskCast.Core.Services.Interfaces;
using Xunit;

namespace DeskCast.Tests;

public sealed class PresetApplierLaunchAndCancelTests
{
    private static MonitorInfo PrimaryMonitor =>
        new()
        {
            DeviceId = "MON1",
            DeviceName = @"\\.\DISPLAY1",
            Bounds = new WindowRect(0, 0, 1920, 1080),
            WorkArea = new WindowRect(0, 0, 1920, 1040),
            IsPrimary = true
        };

    [Fact]
    public async Task ApplyAsync_CancellationRequestedDuringPolling_StopsCleanly()
    {
        var enumerator = new ScriptedWindowEnumerator(_ => []);
        var applier = new PresetApplier(
            new StubMonitorService([PrimaryMonitor]),
            enumerator,
            new WindowMatcher(),
            new RecordingManipulator(),
            new StubStorageService(launchTimeoutMs: 5000),
            new NullLogger(),
            audioDeviceService: null,
            actionRunner: null,
            processStarter: _ => (true, null),
            pollIntervalMs: 10,
            electronSettleDelayMs: 0);

        var preset = new Preset
        {
            Name = "CancelTest",
            Windows =
            [
                new WindowSnapshot
                {
                    Id = Guid.NewGuid(),
                    IsEnabled = true,
                    ProcessName = "notepad",
                    ProcessPath = @"C:\Windows\notepad.exe",
                    MonitorDeviceId = "MON1",
                    VisibleBounds = new WindowRect(0, 0, 800, 600)
                }
            ]
        };

        using var cts = new CancellationTokenSource(50);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => applier.ApplyAsync(preset, cts.Token));
    }

    [Fact]
    public async Task ApplyAsync_MultipleMissingApps_UsesSingleSharedPollingLoop_AndSkipsExplorerPaths()
    {
        // На 1-м вызове (initial match) окон нет; на 2-м и 3-м тике (единый поллинг) ещё пусто;
        // на 4-м тике появляются все 3 приложения одновременно.
        var enumerator = new ScriptedWindowEnumerator(callIndex =>
        {
            if (callIndex < 4)
            {
                return [];
            }

            return
            [
                new OpenWindowInfo { Hwnd = 0xA1, ProcessName = "app1", ProcessPath = @"C:\Apps\app1.exe", Title = "App 1" },
                new OpenWindowInfo { Hwnd = 0xA2, ProcessName = "app2", ProcessPath = @"C:\Apps\app2.exe", Title = "App 2" },
                new OpenWindowInfo { Hwnd = 0xA3, ProcessName = "app3", ProcessPath = @"C:\Apps\app3.exe", Title = "App 3" }
            ];
        });

        var startedApps = new List<string>();
        var manipulator = new RecordingManipulator();
        var applier = new PresetApplier(
            new StubMonitorService([PrimaryMonitor]),
            enumerator,
            new WindowMatcher(),
            manipulator,
            new StubStorageService(launchTimeoutMs: 3000),
            new NullLogger(),
            audioDeviceService: null,
            actionRunner: null,
            processStarter: entry =>
            {
                startedApps.Add(entry.ProcessName);
                return (true, null);
            },
            pollIntervalMs: 5,
            electronSettleDelayMs: 0);

        var preset = new Preset
        {
            Name = "SharedPollTest",
            Windows =
            [
                new WindowSnapshot { Id = Guid.NewGuid(), IsEnabled = true, ProcessName = "app1", ProcessPath = @"C:\Apps\app1.exe", MonitorDeviceId = "MON1", VisibleBounds = new WindowRect(0, 0, 600, 500) },
                new WindowSnapshot { Id = Guid.NewGuid(), IsEnabled = true, ProcessName = "app2", ProcessPath = @"C:\Apps\app2.exe", MonitorDeviceId = "MON1", VisibleBounds = new WindowRect(600, 0, 600, 500) },
                new WindowSnapshot { Id = Guid.NewGuid(), IsEnabled = true, ProcessName = "app3", ProcessPath = @"C:\Apps\app3.exe", MonitorDeviceId = "MON1", VisibleBounds = new WindowRect(1200, 0, 600, 500) }
            ]
        };

        var reportedProgress = new List<(int Done, int Total)>();
        var syncProgress = new SynchronousProgress<(int Done, int Total)>(p => reportedProgress.Add(p));

        PresetApplyResult result = await applier.ApplyAsync(preset, CancellationToken.None, progress: syncProgress);

        Assert.Equal(3, startedApps.Count);
        Assert.Equal(3, result.LaunchedCount);
        Assert.Equal(3, manipulator.MovedHandles.Count);
        // 1 вызов initial match + ровно 3 тика единого цикла поллинга = 4 вызова (а не 3 * 3 = 9+ при N независимых циклах).
        Assert.Equal(4, enumerator.CallCount);
        // Среди ожидаемых нет Проводника -> resolveExplorerPaths всегда false (IShellWindows не вызывается).
        Assert.All(enumerator.ResolveExplorerFlags, flag => Assert.False(flag));
        Assert.Equal((3, 3), reportedProgress[^1]);
    }

    [Fact]
    public async Task ApplyAsync_TwoIdenticalBrowserWindows_ClaimsDistinctHandlesWithoutCollision()
    {
        var enumerator = new ScriptedWindowEnumerator(callIndex =>
        {
            if (callIndex == 1)
            {
                return [];
            }

            return
            [
                new OpenWindowInfo { Hwnd = 0xB101, ProcessName = "chrome", ProcessPath = @"C:\Apps\chrome.exe", Title = "Google Chrome", IsPrivateWindow = false },
                new OpenWindowInfo { Hwnd = 0xB102, ProcessName = "chrome", ProcessPath = @"C:\Apps\chrome.exe", Title = "Google Chrome", IsPrivateWindow = false }
            ];
        });

        var manipulator = new RecordingManipulator();
        var applier = new PresetApplier(
            new StubMonitorService([PrimaryMonitor]),
            enumerator,
            new WindowMatcher(),
            manipulator,
            new StubStorageService(launchTimeoutMs: 2000),
            new NullLogger(),
            audioDeviceService: null,
            actionRunner: null,
            processStarter: _ => (true, null),
            pollIntervalMs: 5,
            electronSettleDelayMs: 0);

        var preset = new Preset
        {
            Name = "DualBrowserTest",
            Windows =
            [
                new WindowSnapshot { Id = Guid.NewGuid(), IsEnabled = true, ProcessName = "chrome", ProcessPath = @"C:\Apps\chrome.exe", Title = "Вкладка 1", MonitorDeviceId = "MON1", VisibleBounds = new WindowRect(0, 0, 960, 1040) },
                new WindowSnapshot { Id = Guid.NewGuid(), IsEnabled = true, ProcessName = "chrome", ProcessPath = @"C:\Apps\chrome.exe", Title = "Вкладка 2", MonitorDeviceId = "MON1", VisibleBounds = new WindowRect(960, 0, 960, 1040) }
            ]
        };

        PresetApplyResult result = await applier.ApplyAsync(preset);

        Assert.Equal(2, result.LaunchedCount);
        Assert.Equal(2, manipulator.MovedHandles.Distinct().Count());
        Assert.Contains((nint)0xB101, manipulator.MovedHandles);
        Assert.Contains((nint)0xB102, manipulator.MovedHandles);
    }

    [Fact]
    public async Task ApplyAsync_NoActiveMonitors_ReturnsClearFailureWithoutCrash()
    {
        var applier = new PresetApplier(
            new StubMonitorService([]),
            new ScriptedWindowEnumerator(_ => []),
            new WindowMatcher(),
            new RecordingManipulator(),
            new StubStorageService(),
            new NullLogger());

        var preset = new Preset
        {
            Name = "NoMonitors",
            Windows =
            [
                new WindowSnapshot { Id = Guid.NewGuid(), IsEnabled = true, ProcessName = "notepad", ProcessPath = @"C:\Windows\notepad.exe" }
            ]
        };

        PresetApplyResult result = await applier.ApplyAsync(preset);

        Assert.Equal(0, result.AppliedCount);
        Assert.Equal(0, result.LaunchedCount);
        Assert.Single(result.FailedItems);
        Assert.Contains("мониторов", result.FailedItems[0], StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ApplyAsync_LaunchMissingAppsFalse_SkipsLaunchingClosedApplications()
    {
        int launchAttempts = 0;
        var openWindows = new List<OpenWindowInfo>
        {
            new() { Hwnd = 0xC1, ProcessName = "code", ProcessPath = @"C:\Apps\Code.exe", Title = "VS Code" }
        };

        var manipulator = new RecordingManipulator();
        var applier = new PresetApplier(
            new StubMonitorService([PrimaryMonitor]),
            new ScriptedWindowEnumerator(_ => openWindows),
            new WindowMatcher(),
            manipulator,
            new StubStorageService(),
            new NullLogger(),
            audioDeviceService: null,
            actionRunner: null,
            processStarter: _ =>
            {
                launchAttempts++;
                return (true, null);
            },
            pollIntervalMs: 5,
            electronSettleDelayMs: 0);

        var preset = new Preset
        {
            Name = "DisplayRestoreOnlyOpen",
            Windows =
            [
                new WindowSnapshot { Id = Guid.NewGuid(), IsEnabled = true, ProcessName = "code", ProcessPath = @"C:\Apps\Code.exe", MonitorDeviceId = "MON1", VisibleBounds = new WindowRect(0, 0, 960, 1040) },
                new WindowSnapshot { Id = Guid.NewGuid(), IsEnabled = true, ProcessName = "closedapp", ProcessPath = @"C:\Apps\closed.exe", MonitorDeviceId = "MON1", VisibleBounds = new WindowRect(960, 0, 960, 1040) }
            ]
        };

        PresetApplyResult result = await applier.ApplyAsync(preset, CancellationToken.None, launchMissingApps: false);

        Assert.Equal(1, result.AppliedCount);
        Assert.Equal(0, result.LaunchedCount);
        Assert.Equal(0, launchAttempts);
        Assert.Empty(result.FailedItems);
    }

    private sealed class SynchronousProgress<T>(Action<T> onReport) : IProgress<T>
    {
        public void Report(T value) => onReport(value);
    }

    private sealed class ScriptedWindowEnumerator(Func<int, IReadOnlyList<OpenWindowInfo>> provider) : IWindowEnumerator
    {
        private int _calls;

        public int CallCount => _calls;
        public List<bool> ResolveExplorerFlags { get; } = [];

        public IReadOnlyList<OpenWindowInfo> GetOpenWindows(bool includeMinimized = false) =>
            GetOpenWindows(includeMinimized, resolveExplorerPaths: true);

        public IReadOnlyList<OpenWindowInfo> GetOpenWindows(bool includeMinimized, bool resolveExplorerPaths)
        {
            int idx = Interlocked.Increment(ref _calls);
            lock (ResolveExplorerFlags)
            {
                ResolveExplorerFlags.Add(resolveExplorerPaths);
            }

            return provider(idx);
        }

        public Preset CapturePreset(string name) => new() { Name = name };
    }

    private sealed class StubMonitorService(IReadOnlyList<MonitorInfo> monitors) : IMonitorService
    {
        public IReadOnlyList<MonitorInfo> GetMonitors() => monitors;
        public WindowRect GetVirtualScreenBounds() => monitors.Count > 0 ? monitors[0].Bounds : new WindowRect(0, 0, 1920, 1080);
        public MonitorInfo? GetMonitorForWindow(nint hwnd) => monitors.FirstOrDefault();
        public MonitorInfo? GetMonitorAtPoint(int x, int y) => monitors.FirstOrDefault();
        public void InvalidateCache() { }
    }

    private sealed class RecordingManipulator : IWindowManipulator
    {
        private readonly object _sync = new();
        public List<nint> MovedHandles { get; } = [];

        public Task<WindowMoveStatus> MoveWindowAsync(nint hwnd, WindowRect targetVisibleBounds, MonitorInfo targetMonitor, SavedWindowState targetState, CancellationToken cancellationToken = default)
        {
            lock (_sync)
            {
                MovedHandles.Add(hwnd);
            }

            return Task.FromResult(WindowMoveStatus.Success);
        }

        public WindowMoveStatus MinimizeWindow(nint hwnd) => WindowMoveStatus.Success;
        public WindowMoveStatus CloseWindow(nint hwnd) => WindowMoveStatus.Success;
        public void ApplyZOrder(IReadOnlyList<nint> orderedTopToBottom, nint anchorTopHwnd = 0) { }
    }

    private sealed class StubStorageService(int launchTimeoutMs = 10000) : IStorageService
    {
        public string DataDirectory => string.Empty;
        public event Action<AppSettings>? SettingsChanged { add { } remove { } }
        public PresetsFile LoadPresets() => new();
        public void SavePresets(PresetsFile file) { }
        public AppSettings LoadSettings() => new() { LaunchTimeoutMs = launchTimeoutMs };
        public void SaveSettings(AppSettings settings) { }
        public AppSettings UpdateSettings(Action<AppSettings> mutate)
        {
            var settings = LoadSettings();
            mutate(settings);
            return settings;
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
