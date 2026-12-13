using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DeskCast.Core.Models;
using DeskCast.Core.Services;
using DeskCast.Core.Services.Interfaces;
using DeskCast.ViewModels;
using Xunit;

namespace DeskCast.Tests;

public sealed class ViewModelLifecycleAndBindingTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(
        Path.GetTempPath(),
        "DeskCast_VmLifecycle_" + Guid.NewGuid().ToString("N"));

    private readonly ImageSource _dummyIcon;

    public ViewModelLifecycleAndBindingTests()
    {
        Directory.CreateDirectory(_tempDir);
        var bmp = BitmapSource.Create(
            1,
            1,
            96,
            96,
            PixelFormats.Bgra32,
            null,
            new byte[] { 0, 0, 0, 255 },
            4);
        bmp.Freeze();
        _dummyIcon = bmp;
    }

    [Fact]
    public void PresetEditorViewModel_Dispose_UnsubscribesFromPresetActions()
    {
        var action = new PresetAction
        {
            Id = Guid.NewGuid(),
            IsEnabled = true,
            Kind = PresetActionKind.OpenUrl,
            Target = "https://github.com"
        };
        var preset = new Preset
        {
            Id = Guid.NewGuid(),
            Name = "Работа",
            Actions = [action]
        };

        int saveCalls = 0;
        var iconService = new StubIconService(_dummyIcon);

        PresetEditorViewModel? activeEditor = null;
        for (int i = 0; i < 10; i++)
        {
            activeEditor?.Dispose();
            activeEditor = new PresetEditorViewModel(
                preset,
                iconService,
                _ => { saveCalls++; return true; },
                (_, _) => false);
        }

        action.IsEnabled = false;
        activeEditor?.Dispose();

        // После 10 пересозданий редактора изменение действия должно вызвать Save ровно 1 раз.
        Assert.Equal(1, saveCalls);
    }

    [Fact]
    public void PresetEditorViewModel_Dispose_UnsubscribesFromWindowItems()
    {
        var preset = new Preset
        {
            Id = Guid.NewGuid(),
            Name = "Окна",
            Windows =
            [
                new WindowSnapshot
                {
                    Id = Guid.NewGuid(),
                    ProcessName = "notepad",
                    Title = "Блокнот",
                    IsEnabled = true,
                    VisibleBounds = new WindowRect(0, 0, 800, 600)
                }
            ]
        };

        int saveCalls = 0;
        var editor = new PresetEditorViewModel(
            preset,
            new StubIconService(_dummyIcon),
            _ => { saveCalls++; return true; },
            (_, _) => false);

        WindowSnapshotItemViewModel item = editor.Windows[0];
        editor.Dispose();

        item.IsEnabled = false;

        Assert.Equal(0, saveCalls);
    }

    [Fact]
    public async Task PresetEditorViewModel_RapidNameTyping_DebouncesSave()
    {
        var preset = new Preset { Id = Guid.NewGuid(), Name = "Старт" };
        int saveCalls = 0;

        using var editor = new PresetEditorViewModel(
            preset,
            new StubIconService(_dummyIcon),
            _ => { saveCalls++; return true; },
            (_, _) => false,
            nameSaveDebounceDelay: TimeSpan.FromMilliseconds(90));

        for (int i = 0; i < 10; i++)
        {
            editor.Name = $"Пресет {i}";
            await Task.Delay(5);
        }

        // Пока идёт быстрый ввод, запись на диск ещё не выполнялась.
        Assert.Equal(0, saveCalls);

        await Task.Delay(200);

        Assert.Equal(1, saveCalls);
        Assert.Equal("Пресет 9", preset.Name);
    }

    [Fact]
    public void PresetEditorViewModel_NormalizeNameOnBlur_FlushesPendingSaveImmediately()
    {
        var preset = new Preset { Id = Guid.NewGuid(), Name = "Старт" };
        int saveCalls = 0;

        using var editor = new PresetEditorViewModel(
            preset,
            new StubIconService(_dummyIcon),
            _ => { saveCalls++; return true; },
            (_, _) => false,
            nameSaveDebounceDelay: TimeSpan.FromSeconds(5));

        editor.Name = "  Новое имя  ";
        Assert.Equal(0, saveCalls);

        editor.NormalizeNameOnBlur();

        Assert.Equal(1, saveCalls);
        Assert.Equal("Новое имя", editor.Name);
        Assert.Equal("Новое имя", preset.Name);
    }

    [Fact]
    public void PresetEditorViewModel_Dispose_FlushesPendingNameSaveBeforeUnsubscribing()
    {
        var preset = new Preset { Id = Guid.NewGuid(), Name = "Старт" };
        int saveCalls = 0;

        var editor = new PresetEditorViewModel(
            preset,
            new StubIconService(_dummyIcon),
            _ => { saveCalls++; return true; },
            (_, _) => false,
            nameSaveDebounceDelay: TimeSpan.FromSeconds(5));

        editor.Name = "Несохранённый ввод";
        Assert.Equal(0, saveCalls);

        editor.Dispose();

        Assert.Equal(1, saveCalls);
        Assert.Equal("Несохранённый ввод", preset.Name);
    }

    [Fact]
    public void PresetEditorViewModel_MetadataChange_DoesNotReRegisterHotkey_WhileHotkeyChangeDoes()
    {
        var preset = new Preset { Id = Guid.NewGuid(), Name = "Код" };
        int metadataSaves = 0;
        int hotkeyRegistrations = 0;

        using var editor = new PresetEditorViewModel(
            preset,
            new StubIconService(_dummyIcon),
            _ => { metadataSaves++; return true; },
            (_, _) => false,
            onHotkeySaved: _ => hotkeyRegistrations++,
            nameSaveDebounceDelay: TimeSpan.Zero);

        editor.Name = "Разработка";
        editor.ExtraWindowsPolicy = ExtraWindowsPolicy.Minimize;

        Assert.Equal(2, metadataSaves);
        Assert.Equal(0, hotkeyRegistrations);

        editor.Hotkey = new HotkeyBinding
        {
            Modifiers = HotkeyModifiers.Control | HotkeyModifiers.Alt,
            VirtualKey = 0x31,
            DisplayText = "Ctrl+Alt+1"
        };

        Assert.Equal(3, metadataSaves);
        Assert.Equal(1, hotkeyRegistrations);
    }

    [Fact]
    public void MainViewModel_SwitchingSelectedPreset_DisposesPreviousEditor()
    {
        var logger = new AppLogger(_tempDir);
        var storage = new StorageService(logger, _tempDir);
        var sharedAction = new PresetAction
        {
            Id = Guid.NewGuid(),
            IsEnabled = true,
            Kind = PresetActionKind.OpenUrl,
            Target = "https://example.com"
        };
        var presetA = new Preset { Id = Guid.NewGuid(), Name = "A", Actions = [sharedAction] };
        var presetB = new Preset { Id = Guid.NewGuid(), Name = "B" };
        storage.SavePresets(new PresetsFile { Presets = [presetA, presetB] });

        var countingStorage = new CountingStorageService(storage);
        using var mainVm = CreateMainViewModel(countingStorage, logger);

        // Многократно переключаем выбранный пресет туда и обратно.
        for (int i = 0; i < 8; i++)
        {
            mainVm.SelectedPreset = presetB;
            mainVm.SelectedPreset = presetA;
        }

        int savesBefore = countingStorage.SavePresetsCalls;
        sharedAction.IsEnabled = false;
        int savesAfter = countingStorage.SavePresetsCalls;

        // Если старые PresetEditorViewModel корректно отписались, запись выполнится ровно 1 раз.
        Assert.Equal(1, savesAfter - savesBefore);
    }

    [Fact]
    public void SettingsViewModel_TogglingSetting_DoesNotOverwriteConcurrentExternalSettingUpdates()
    {
        var logger = new AppLogger(_tempDir);
        var storage = new StorageService(logger, _tempDir);
        using var mainVm = CreateMainViewModel(storage, logger);
        using var settingsVm = new SettingsViewModel(
            storage,
            new StubAutostartService(),
            mainVm,
            new StubSmartSnapService(),
            new StubTitleButtonService(),
            new StubDisplayChangeMonitorService(),
            new StubUpdateService());

        // Внешние сервисы (MainViewModel, UpdateService, TitleButtonService) меняют настройки после создания SettingsViewModel.
        Guid appliedPresetId = Guid.NewGuid();
        storage.UpdateSettings(s =>
        {
            s.LastAppliedPresetId = appliedPresetId;
            s.SkippedUpdateVersion = "1.2.5";
            s.UpdateCheckETag = "\"etag-fresh\"";
            s.TitleButtonExcludedProcesses.Add("discord");
        });

        // Пользователь переключает тумблер на странице настроек — старый кэш не должен затереть чужие поля (A-01).
        settingsVm.SmartSnapEnabled = true;

        AppSettings persisted = new StorageService(logger, _tempDir).LoadSettings();
        Assert.True(persisted.SmartSnapEnabled);
        Assert.Equal(appliedPresetId, persisted.LastAppliedPresetId);
        Assert.Equal("1.2.5", persisted.SkippedUpdateVersion);
        Assert.Equal("\"etag-fresh\"", persisted.UpdateCheckETag);
        Assert.Contains("discord", persisted.TitleButtonExcludedProcesses);
    }

    [Fact]
    public void SettingsViewModel_QuickSwitcherHotkeyConflictWithPreset_SetsErrorAndDoesNotSave()
    {
        var logger = new AppLogger(_tempDir);
        var storage = new StorageService(logger, _tempDir);
        var conflictHotkey = new HotkeyBinding
        {
            Modifiers = HotkeyModifiers.Control | HotkeyModifiers.Alt,
            VirtualKey = 0x31,
            DisplayText = "Ctrl+Alt+1"
        };
        storage.SavePresets(new PresetsFile
        {
            Presets = [new Preset { Id = Guid.NewGuid(), Name = "Конфликт", Hotkey = conflictHotkey.Clone() }]
        });

        using var mainVm = CreateMainViewModel(storage, logger);
        using var settingsVm = new SettingsViewModel(
            storage,
            new StubAutostartService(),
            mainVm,
            new StubSmartSnapService(),
            new StubTitleButtonService(),
            new StubDisplayChangeMonitorService(),
            new StubUpdateService());

        settingsVm.QuickSwitcherHotkey = conflictHotkey.Clone();

        Assert.False(string.IsNullOrWhiteSpace(settingsVm.QuickSwitcherHotkeyError));
        Assert.Equal("Alt+~", storage.LoadSettings().QuickSwitcherHotkey?.DisplayText);
    }

    [Fact]
    public void MainViewModel_DeletePreset_UndoRestoresPresetAndReRegistersHotkey()
    {
        var logger = new AppLogger(_tempDir);
        var storage = new StorageService(logger, _tempDir);
        var hotkeyService = new StubHotkeyService();

        var hotkey1 = new HotkeyBinding
        {
            Modifiers = HotkeyModifiers.Control | HotkeyModifiers.Alt,
            VirtualKey = 0x31,
            DisplayText = "Ctrl+Alt+1"
        };
        var preset1 = new Preset { Id = Guid.NewGuid(), Name = "Первый", Hotkey = hotkey1 };
        var preset2 = new Preset { Id = Guid.NewGuid(), Name = "Второй" };
        storage.SavePresets(new PresetsFile { Presets = [preset1, preset2] });

        using var mainVm = CreateMainViewModel(storage, logger, hotkeyService);
        mainVm.InitializeHotkeys();
        Preset loadedPreset1 = mainVm.Presets[0];
        mainVm.SelectedPreset = loadedPreset1;

        Assert.True(hotkeyService.RegisteredHotkeys.ContainsKey($"preset:{loadedPreset1.Id}"));

        mainVm.DeleteSelectedPresetCommand.Execute(null);

        Assert.Single(mainVm.Presets);
        Assert.True(mainVm.CanUndoDelete);
        Assert.False(hotkeyService.RegisteredHotkeys.ContainsKey($"preset:{loadedPreset1.Id}"));

        mainVm.UndoDeletePresetCommand.Execute(null);

        Assert.Equal(2, mainVm.Presets.Count);
        Assert.Equal(loadedPreset1.Id, mainVm.Presets[0].Id);
        Assert.False(mainVm.CanUndoDelete);
        Assert.True(hotkeyService.RegisteredHotkeys.ContainsKey($"preset:{loadedPreset1.Id}"));
        Assert.Equal(2, storage.LoadPresets().Presets.Count);
    }

    [Fact]
    public void MainViewModel_MovePreset_UpdatesOrderAndPersistsToStorage()
    {
        var logger = new AppLogger(_tempDir);
        var storage = new StorageService(logger, _tempDir);
        var presetA = new Preset { Id = Guid.NewGuid(), Name = "A" };
        var presetB = new Preset { Id = Guid.NewGuid(), Name = "B" };
        var presetC = new Preset { Id = Guid.NewGuid(), Name = "C" };
        storage.SavePresets(new PresetsFile { Presets = [presetA, presetB, presetC] });

        using var mainVm = CreateMainViewModel(storage, logger);

        bool moved = mainVm.MovePreset(2, 0);

        Assert.True(moved);
        Assert.Equal(["C", "A", "B"], mainVm.Presets.Select(p => p.Name).ToArray());
        Assert.Equal(["C", "A", "B"], mainVm.FilteredPresets.Select(p => p.Name).ToArray());
        Assert.Equal(["C", "A", "B"], storage.LoadPresets().Presets.Select(p => p.Name).ToArray());
    }

    [Fact]
    public void MainViewModel_SearchQuery_FiltersPresetsCaseInsensitive()
    {
        var logger = new AppLogger(_tempDir);
        var storage = new StorageService(logger, _tempDir);
        var presetWork = new Preset { Id = Guid.NewGuid(), Name = "Работа и код" };
        var presetGames = new Preset { Id = Guid.NewGuid(), Name = "Игры" };
        storage.SavePresets(new PresetsFile { Presets = [presetWork, presetGames] });

        using var mainVm = CreateMainViewModel(storage, logger);

        Assert.Equal(2, mainVm.FilteredPresets.Count);

        mainVm.SearchQuery = "КОД";

        Assert.Single(mainVm.FilteredPresets);
        Assert.Equal("Работа и код", mainVm.FilteredPresets[0].Name);
        Assert.False(mainVm.CanDragDropPresets);

        mainVm.ClearSearchCommand.Execute(null);

        Assert.Equal(2, mainVm.FilteredPresets.Count);
        Assert.True(mainVm.CanDragDropPresets);
    }

    [Fact]
    public void QuickSwitcherViewModel_SearchQuery_FiltersByNameAndProcessCaseInsensitive()
    {
        var switcherVm = new QuickSwitcherViewModel(new StubIconService(_dummyIcon));
        var presetWork = new Preset
        {
            Id = Guid.NewGuid(),
            Name = "Разработка",
            Windows = [new WindowSnapshot { ProcessName = "Code" }]
        };
        var presetMedia = new Preset
        {
            Id = Guid.NewGuid(),
            Name = "Медиа",
            Windows = [new WindowSnapshot { ProcessName = "Spotify" }]
        };

        switcherVm.Refresh([presetWork, presetMedia], []);
        Assert.Equal(2, switcherVm.Items.Count);

        switcherVm.SearchQuery = "spot";
        Assert.Single(switcherVm.Items);
        Assert.Equal("Медиа", switcherVm.Items[0].Preset.Name);

        switcherVm.SearchQuery = "РАЗРАБ";
        Assert.Single(switcherVm.Items);
        Assert.Equal("Разработка", switcherVm.Items[0].Preset.Name);
    }

    private MainViewModel CreateMainViewModel(
        IStorageService storage,
        IAppLogger logger,
        IHotkeyService? hotkeyService = null) =>
        new(
            storage,
            new StubWindowEnumerator(),
            new StubPresetApplier(),
            hotkeyService ?? new StubHotkeyService(),
            new StubMonitorService(),
            new StubTitleButtonService(),
            new StubAudioDeviceService(),
            new StubDisplayChangeMonitorService(),
            new StubIconService(_dummyIcon),
            logger);

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    private sealed class StubIconService : IIconService
    {
        private readonly ImageSource _icon;
        public StubIconService(ImageSource icon) => _icon = icon;
        public ImageSource GetIcon(string? processPath, string? appUserModelId = null) => _icon;
        public ImageSource GetIcon(WindowSnapshot snapshot) => _icon;
        public ImageSource GetDefaultIcon() => _icon;
    }

    private sealed class CountingStorageService : IStorageService
    {
        private readonly StorageService _inner;
        public int SavePresetsCalls { get; private set; }

        public CountingStorageService(StorageService inner) => _inner = inner;
        public string DataDirectory => _inner.DataDirectory;

        public event Action<AppSettings>? SettingsChanged
        {
            add => _inner.SettingsChanged += value;
            remove => _inner.SettingsChanged -= value;
        }

        public PresetsFile LoadPresets() => _inner.LoadPresets();
        public void SavePresets(PresetsFile file)
        {
            SavePresetsCalls++;
            _inner.SavePresets(file);
        }

        public AppSettings LoadSettings() => _inner.LoadSettings();
        public void SaveSettings(AppSettings settings) => _inner.SaveSettings(settings);
        public AppSettings UpdateSettings(Action<AppSettings> mutate) => _inner.UpdateSettings(mutate);
        public Task ExportPresetsAsync(string filePath, IEnumerable<Preset> presets) => _inner.ExportPresetsAsync(filePath, presets);
        public Task<IReadOnlyList<Preset>> ImportPresetsAsync(string filePath) => _inner.ImportPresetsAsync(filePath);
    }

    private sealed class StubAutostartService : IAutostartService
    {
        private bool _enabled;
        public bool IsEnabled() => _enabled;
        public void SetEnabled(bool enabled) => _enabled = enabled;
    }

    private sealed class StubSmartSnapService : ISmartSnapService
    {
        public event Action<nint>? SnapApplied { add { } remove { } }
        public void Initialize() { }
        public void ReloadSettings(AppSettings settings) { }
        public Task ShowGridPreviewAsync(TimeSpan duration, CancellationToken ct = default) => Task.CompletedTask;
        public void Dispose() { }
    }

    private sealed class StubTitleButtonService : ITitleButtonService
    {
        public event Action? ExcludedProcessesChanged { add { } remove { } }
        public void Initialize() { }
        public void ReloadSettings(AppSettings settings) { }
        public void SetSuspended(bool suspended) { }
        public void Dispose() { }
    }

    private sealed class StubDisplayChangeMonitorService : IDisplayChangeMonitorService
    {
        public event Action? DisplayTopologyChanged { add { } remove { } }
        public event Action? DisplayConfigurationSettled { add { } remove { } }
        public void Initialize() { }
        public void ReloadSettings(AppSettings settings) { }
        public void Dispose() { }
    }

    private sealed class StubUpdateService : IUpdateService
    {
        public string CurrentVersion => "1.1.0";
        public UpdateInfo? AvailableUpdate => null;
        public bool HasVisibleUpdate => false;
        public bool IsChecking => false;
        public event Action? AvailableUpdateChanged { add { } remove { } }
        public event Action<UpdateInfo>? TrayNotificationRequested { add { } remove { } }
        public void StartScheduler() { }
        public void ReloadSettings(AppSettings settings) { }
        public Task<UpdateCheckResult> CheckForUpdatesAsync(bool isManual, CancellationToken ct = default) =>
            Task.FromResult(new UpdateCheckResult(UpdateCheckStatus.UpToDate));
        public UpdateInstallBlockReason GetInstallBlockReason(string? processPath = null) => UpdateInstallBlockReason.None;
        public Task<UpdateInstallResult> DownloadAndInstallAsync(
            UpdateInfo update,
            bool restartMinimized,
            IProgress<UpdateDownloadProgress>? progress = null,
            Func<Task>? prepareForExitAsync = null,
            CancellationToken ct = default) =>
            Task.FromResult(new UpdateInstallResult(true));
        public void SkipVersion(string version) { }
        public void MarkVersionNotified(string version) { }
        public void Dispose() { }
    }

    private sealed class StubWindowEnumerator : IWindowEnumerator
    {
        public IReadOnlyList<OpenWindowInfo> GetOpenWindows(bool includeMinimized = true) => [];
        public Preset CapturePreset(string presetName) => new() { Name = presetName };
    }

    private sealed class StubPresetApplier : IPresetApplier
    {
        public Task<PresetApplyResult> ApplyAsync(
            Preset preset,
            CancellationToken ct = default,
            nint anchorTopHwnd = default,
            IProgress<(int Done, int Total)>? progress = null,
            bool launchMissingApps = true) =>
            Task.FromResult(new PresetApplyResult());
    }

    private sealed class StubHotkeyService : IHotkeyService
    {
        public Dictionary<string, HotkeyBinding> RegisteredHotkeys { get; } = [];
        public event Action<string>? HotkeyPressed { add { } remove { } }
        public void Initialize() { }
        public bool Register(string actionId, HotkeyBinding binding, out string? errorMessage)
        {
            RegisteredHotkeys[actionId] = binding.Clone();
            errorMessage = null;
            return true;
        }
        public void Unregister(string actionId) => RegisteredHotkeys.Remove(actionId);
        public void UnregisterAll() => RegisteredHotkeys.Clear();
        public void Dispose() { }
    }

    private sealed class StubMonitorService : IMonitorService
    {
        public IReadOnlyList<MonitorInfo> GetMonitors() => [];
        public WindowRect GetVirtualScreenBounds() => new(0, 0, 1920, 1080);
        public MonitorInfo? GetMonitorForWindow(nint hwnd) => null;
        public MonitorInfo? GetMonitorAtPoint(int x, int y) => null;
        public void InvalidateCache() { }
    }

    private sealed class StubAudioDeviceService : IAudioDeviceService
    {
        public IReadOnlyList<AudioDeviceInfo> GetPlaybackDevices() => [];
        public bool TrySetDefaultPlaybackDevice(string deviceId, out string? errorMessage)
        {
            errorMessage = null;
            return true;
        }
    }
}
