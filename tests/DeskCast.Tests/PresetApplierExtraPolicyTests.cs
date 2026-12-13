using DeskCast.Core.Models;
using DeskCast.Core.Services;
using DeskCast.Core.Services.Interfaces;
using Xunit;

namespace DeskCast.Tests;

public sealed class PresetApplierExtraPolicyTests
{
    private sealed class StubMonitorService : IMonitorService
    {
        private readonly IReadOnlyList<MonitorInfo> _monitors =
        [
            new MonitorInfo
            {
                DeviceId = "MON1",
                DeviceName = @"\\.\DISPLAY1",
                Bounds = new WindowRect(0, 0, 1920, 1080),
                WorkArea = new WindowRect(0, 0, 1920, 1040),
                IsPrimary = true
            }
        ];

        public IReadOnlyList<MonitorInfo> GetMonitors() => _monitors;
        public WindowRect GetVirtualScreenBounds() => _monitors[0].Bounds;
        public MonitorInfo? GetMonitorForWindow(nint hwnd) => _monitors[0];
        public MonitorInfo? GetMonitorAtPoint(int x, int y) => _monitors[0];
        public void InvalidateCache() { }
    }

    private sealed class StubWindowEnumerator : IWindowEnumerator
    {
        private readonly IReadOnlyList<OpenWindowInfo> _windows;

        public List<bool> IncludeMinimizedCalls { get; } = [];

        public StubWindowEnumerator(IReadOnlyList<OpenWindowInfo> windows) => _windows = windows;

        public IReadOnlyList<OpenWindowInfo> GetOpenWindows(bool includeMinimized = false)
        {
            IncludeMinimizedCalls.Add(includeMinimized);
            return includeMinimized
                ? _windows
                : _windows.Where(w => !w.IsMinimized).ToList();
        }

        public Preset CapturePreset(string name) => new() { Name = name };
    }

    private sealed class RecordingWindowManipulator : IWindowManipulator
    {
        private readonly HashSet<nint> _hungHandles;

        public List<nint> MinimizedHandles { get; } = [];
        public List<nint> ClosedHandles { get; } = [];
        public List<nint> MovedHandles { get; } = [];
        public List<nint> ZOrderApplied { get; } = [];
        public nint LastAnchorTopHwnd { get; private set; }

        public RecordingWindowManipulator(params nint[] hungHandles)
        {
            _hungHandles = [.. hungHandles];
        }

        public Task<WindowMoveStatus> MoveWindowAsync(
            nint hwnd,
            WindowRect targetVisibleBounds,
            MonitorInfo targetMonitor,
            SavedWindowState targetState,
            CancellationToken cancellationToken = default)
        {
            MovedHandles.Add(hwnd);
            return Task.FromResult(WindowMoveStatus.Success);
        }

        public WindowMoveStatus MinimizeWindow(nint hwnd)
        {
            if (_hungHandles.Contains(hwnd)) return WindowMoveStatus.Hung;
            MinimizedHandles.Add(hwnd);
            return WindowMoveStatus.Success;
        }

        public WindowMoveStatus CloseWindow(nint hwnd)
        {
            if (_hungHandles.Contains(hwnd)) return WindowMoveStatus.Hung;
            ClosedHandles.Add(hwnd);
            return WindowMoveStatus.Success;
        }

        public void ApplyZOrder(IReadOnlyList<nint> orderedTopToBottom, nint anchorTopHwnd = 0)
        {
            ZOrderApplied.Clear();
            ZOrderApplied.AddRange(orderedTopToBottom);
            LastAnchorTopHwnd = anchorTopHwnd;
        }
    }

    private sealed class StubStorageService : IStorageService
    {
        public string DataDirectory => string.Empty;
        public event Action<AppSettings>? SettingsChanged { add { } remove { } }
        public PresetsFile LoadPresets() => new();
        public void SavePresets(PresetsFile file) { }
        public AppSettings LoadSettings() => new();
        public void SaveSettings(AppSettings settings) { }
        public AppSettings UpdateSettings(Action<AppSettings> mutate)
        {
            var settings = new AppSettings();
            mutate(settings);
            return settings;
        }
        public Task ExportPresetsAsync(string filePath, IEnumerable<Preset> presets) => Task.CompletedTask;
        public Task<IReadOnlyList<Preset>> ImportPresetsAsync(string filePath) =>
            Task.FromResult<IReadOnlyList<Preset>>([]);
    }

    private sealed class StubAudioDeviceService : IAudioDeviceService
    {
        private readonly bool _succeed;
        public List<string> SwitchedDeviceIds { get; } = [];

        public StubAudioDeviceService(bool succeed = true) => _succeed = succeed;

        public IReadOnlyList<AudioDeviceInfo> GetPlaybackDevices() => [];

        public bool TrySetDefaultPlaybackDevice(string deviceId, out string? errorMessage)
        {
            SwitchedDeviceIds.Add(deviceId);
            errorMessage = _succeed ? null : "Устройство не подключено.";
            return _succeed;
        }
    }

    private sealed class StubActionRunner : IPresetActionRunner
    {
        public int CallCount { get; private set; }
        public List<PresetAction> ExecutedActions { get; } = [];

        public PresetActionExecutionReport RunActions(IEnumerable<PresetAction> actions)
        {
            CallCount++;
            var list = actions.ToList();
            ExecutedActions.AddRange(list);
            return new PresetActionExecutionReport(list.Count, []);
        }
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

    private static (Preset Preset, IReadOnlyList<OpenWindowInfo> OpenWindows) BuildScenario(ExtraWindowsPolicy policy)
    {
        var preset = new Preset
        {
            Name = "Test",
            ExtraWindowsPolicy = policy,
            Windows =
            [
                new WindowSnapshot
                {
                    Id = Guid.NewGuid(),
                    IsEnabled = true,
                    ProcessName = "code",
                    ProcessPath = @"C:\Apps\Code.exe",
                    Title = "DeskCast",
                    MonitorDeviceId = "MON1",
                    MonitorWidth = 1920,
                    MonitorHeight = 1080,
                    VisibleBounds = new WindowRect(0, 0, 960, 1040)
                }
            ]
        };

        var openWindows = new List<OpenWindowInfo>
        {
            new()
            {
                Hwnd = 0x101,
                ProcessName = "code",
                ProcessPath = @"C:\Apps\Code.exe",
                Title = "DeskCast"
            },
            new()
            {
                Hwnd = 0x202,
                ProcessName = "notepad",
                ProcessPath = @"C:\Windows\notepad.exe",
                Title = "Лишнее окно"
            },
            new()
            {
                Hwnd = 0x303,
                ProcessName = "regedit",
                ProcessPath = @"C:\Windows\regedit.exe",
                Title = "Редактор реестра",
                IsElevated = true
            },
            new()
            {
                Hwnd = 0x404,
                ProcessName = "hungapp",
                ProcessPath = @"C:\Apps\hung.exe",
                Title = "Зависшее окно"
            }
        };

        return (preset, openWindows);
    }

    [Fact]
    public async Task ApplyAsync_KeepPolicy_DoesNotMinimizeOrCloseExtraWindows()
    {
        var (preset, openWindows) = BuildScenario(ExtraWindowsPolicy.Keep);
        var manipulator = new RecordingWindowManipulator(0x404);
        var applier = new PresetApplier(
            new StubMonitorService(),
            new StubWindowEnumerator(openWindows),
            new WindowMatcher(),
            manipulator,
            new StubStorageService(),
            new NullLogger());

        PresetApplyResult result = await applier.ApplyAsync(preset);

        Assert.Equal(1, result.AppliedCount);
        Assert.Equal(0, result.ExtraMinimizedCount);
        Assert.Equal(0, result.ExtraClosedCount);
        Assert.Empty(manipulator.MinimizedHandles);
        Assert.Empty(manipulator.ClosedHandles);
    }

    [Fact]
    public async Task ApplyAsync_MinimizePolicy_MinimizesOnlyNonMatchedNonElevatedNonHung()
    {
        var (preset, openWindows) = BuildScenario(ExtraWindowsPolicy.Minimize);
        var manipulator = new RecordingWindowManipulator(0x404);
        var applier = new PresetApplier(
            new StubMonitorService(),
            new StubWindowEnumerator(openWindows),
            new WindowMatcher(),
            manipulator,
            new StubStorageService(),
            new NullLogger());

        PresetApplyResult result = await applier.ApplyAsync(preset);

        Assert.Equal(1, result.ExtraMinimizedCount);
        Assert.Equal(1, result.SkippedElevatedCount);
        Assert.Equal(1, result.SkippedHungCount);
        Assert.Single(manipulator.MinimizedHandles, (nint)0x202);
        Assert.Empty(manipulator.ClosedHandles);
    }

    [Fact]
    public async Task ApplyAsync_ClosePolicy_SendsWmCloseOnlyToExtraNormalWindows()
    {
        var (preset, openWindows) = BuildScenario(ExtraWindowsPolicy.Close);
        var manipulator = new RecordingWindowManipulator(0x404);
        var applier = new PresetApplier(
            new StubMonitorService(),
            new StubWindowEnumerator(openWindows),
            new WindowMatcher(),
            manipulator,
            new StubStorageService(),
            new NullLogger());

        PresetApplyResult result = await applier.ApplyAsync(preset);

        Assert.Equal(1, result.ExtraClosedCount);
        Assert.Equal(1, result.SkippedElevatedCount);
        Assert.Equal(1, result.SkippedHungCount);
        Assert.Single(manipulator.ClosedHandles, (nint)0x202);
        Assert.Empty(manipulator.MinimizedHandles);
    }

    [Fact]
    public async Task ApplyAsync_AppliesZOrderFromTopToBottom()
    {
        var topSnapshot = new WindowSnapshot
        {
            Id = Guid.NewGuid(),
            IsEnabled = true,
            ProcessName = "explorer",
            ProcessPath = @"C:\Windows\explorer.exe",
            Title = "Проводник",
            ZOrder = 0,
            MonitorDeviceId = "MON1",
            MonitorWidth = 1920,
            MonitorHeight = 1080,
            VisibleBounds = new WindowRect(100, 100, 600, 500)
        };
        var bottomSnapshot = new WindowSnapshot
        {
            Id = Guid.NewGuid(),
            IsEnabled = true,
            ProcessName = "browser",
            ProcessPath = @"C:\Apps\browser.exe",
            Title = "Яндекс Браузер",
            ZOrder = 2,
            MonitorDeviceId = "MON1",
            MonitorWidth = 1920,
            MonitorHeight = 1080,
            VisibleBounds = new WindowRect(0, 0, 960, 1040)
        };

        var openWindows = new List<OpenWindowInfo>
        {
            new() { Hwnd = 0xB001, ProcessName = "browser", ProcessPath = @"C:\Apps\browser.exe", Title = "Яндекс Браузер" },
            new() { Hwnd = 0xE002, ProcessName = "explorer", ProcessPath = @"C:\Windows\explorer.exe", Title = "Проводник" }
        };

        // В пресете сначала нижнее окно, затем верхнее — ApplyZOrder должен получить [0xE002, 0xB001].
        var preset = new Preset
        {
            Name = "ZOrderTest",
            Windows = [bottomSnapshot, topSnapshot]
        };

        var manipulator = new RecordingWindowManipulator();
        var applier = new PresetApplier(
            new StubMonitorService(),
            new StubWindowEnumerator(openWindows),
            new WindowMatcher(),
            manipulator,
            new StubStorageService(),
            new NullLogger());

        await applier.ApplyAsync(preset, CancellationToken.None, anchorTopHwnd: 0xDEAD);

        Assert.Equal([(nint)0xE002, (nint)0xB001], manipulator.ZOrderApplied);
        Assert.Equal((nint)0xDEAD, manipulator.LastAnchorTopHwnd);
    }

    [Fact]
    public async Task ApplyAsync_RestoresMinimizedExplorerWindow_AndDoesNotTouchMinimizedExtraWindows()
    {
        var explorerEntry = new WindowSnapshot
        {
            Id = Guid.NewGuid(),
            IsEnabled = true,
            ProcessName = "explorer",
            ProcessPath = @"C:\Windows\explorer.exe",
            ClassName = "CabinetWClass",
            Title = "DeskCast — Проводник",
            ExplorerPath = @"D:\Projects\DeskCast",
            ZOrder = 0,
            MonitorDeviceId = "MON1",
            MonitorWidth = 1920,
            MonitorHeight = 1080,
            VisibleBounds = new WindowRect(100, 100, 800, 600)
        };

        var minimizedExplorer = new OpenWindowInfo
        {
            Hwnd = 0xE100,
            ProcessName = "explorer",
            ProcessPath = @"C:\Windows\explorer.exe",
            ClassName = "CabinetWClass",
            Title = "DeskCast — Проводник",
            ExplorerPath = @"D:\Projects\DeskCast",
            IsMinimized = true
        };

        var minimizedExtra = new OpenWindowInfo
        {
            Hwnd = 0xE200,
            ProcessName = "notepad",
            ProcessPath = @"C:\Windows\notepad.exe",
            Title = "Свёрнутый блокнот",
            IsMinimized = true
        };

        var enumerator = new StubWindowEnumerator([minimizedExplorer, minimizedExtra]);
        var manipulator = new RecordingWindowManipulator();
        var applier = new PresetApplier(
            new StubMonitorService(),
            enumerator,
            new WindowMatcher(),
            manipulator,
            new StubStorageService(),
            new NullLogger());

        var preset = new Preset
        {
            Name = "MinimizedTest",
            ExtraWindowsPolicy = ExtraWindowsPolicy.Close,
            Windows = [explorerEntry]
        };

        PresetApplyResult result = await applier.ApplyAsync(preset);

        Assert.Equal(1, result.AppliedCount);
        Assert.Contains((nint)0xE100, manipulator.MovedHandles);
        Assert.Equal(0, result.ExtraClosedCount);
        Assert.Empty(manipulator.ClosedHandles);
        Assert.Equal([true, false], enumerator.IncludeMinimizedCalls);
    }

    [Fact]
    public async Task ApplyAsync_SwitchesAudioAndRunsActions_EvenWithoutWindows()
    {
        var audio = new StubAudioDeviceService(succeed: true);
        var runner = new StubActionRunner();
        var applier = new PresetApplier(
            new StubMonitorService(),
            new StubWindowEnumerator([]),
            new WindowMatcher(),
            new RecordingWindowManipulator(),
            new StubStorageService(),
            new NullLogger(),
            audio,
            runner);

        var preset = new Preset
        {
            Name = "AudioAndLinks",
            AudioOutputDeviceId = "DEV_SPEAKERS",
            AudioOutputDeviceName = "Колонки",
            Actions =
            [
                new PresetAction { IsEnabled = true, Kind = PresetActionKind.OpenUrl, Target = "https://example.com" },
                new PresetAction { IsEnabled = false, Kind = PresetActionKind.RunCommand, Target = "cmd.exe" }
            ]
        };

        PresetApplyResult result = await applier.ApplyAsync(preset);

        Assert.True(result.AudioSwitched);
        Assert.Equal("Колонки", result.AudioDeviceName);
        Assert.Equal(["DEV_SPEAKERS"], audio.SwitchedDeviceIds);
        Assert.Equal(1, result.ActionsExecutedCount);
        Assert.Single(runner.ExecutedActions);
        Assert.Empty(result.FailedItems);
    }

    [Fact]
    public async Task ApplyAsync_DisconnectedAudioDevice_AddsWarningWithoutBreakingWindows()
    {
        var (preset, openWindows) = BuildScenario(ExtraWindowsPolicy.Keep);
        preset.AudioOutputDeviceId = "MISSING_DEV";
        preset.AudioOutputDeviceName = "BT Наушники";

        var audio = new StubAudioDeviceService(succeed: false);
        var applier = new PresetApplier(
            new StubMonitorService(),
            new StubWindowEnumerator(openWindows),
            new WindowMatcher(),
            new RecordingWindowManipulator(),
            new StubStorageService(),
            new NullLogger(),
            audio,
            new StubActionRunner());

        PresetApplyResult result = await applier.ApplyAsync(preset);

        Assert.False(result.AudioSwitched);
        Assert.Equal(1, result.AppliedCount);
        Assert.Single(result.FailedItems);
        Assert.Contains("BT Наушники", result.FailedItems[0]);
    }
}
