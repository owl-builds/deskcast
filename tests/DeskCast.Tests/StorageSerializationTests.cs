using System.IO;
using DeskCast.Core.Models;
using DeskCast.Core.Services;
using Xunit;

namespace DeskCast.Tests;

public sealed class StorageSerializationTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "DeskCast_Tests_" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void SaveAndLoadPresets_PreservesUwpAndMonitorDeviceId()
    {
        var logger = new AppLogger(_tempDir);
        var storage = new StorageService(logger, _tempDir);

        var file = new PresetsFile
        {
            SchemaVersion = 1,
            Presets =
            [
                new Preset
                {
                    Name = "Разработка",
                    Hotkey = new HotkeyBinding
                    {
                        Modifiers = HotkeyModifiers.Control | HotkeyModifiers.Alt,
                        VirtualKey = 49,
                        DisplayText = "Ctrl+Alt+1"
                    },
                    Windows =
                    [
                        new WindowSnapshot
                        {
                            ProcessName = "WindowsTerminal",
                            AppUserModelId = "Microsoft.WindowsTerminal_8wekyb3d8bbwe!App",
                            ExplorerPath = @"D:\Projects\DeskCast",
                            MonitorDeviceId = @"\\?\DISPLAY#DELA0D4#5&1234",
                            MonitorDeviceName = @"\\.\DISPLAY2",
                            MonitorOrientation = MonitorOrientation.Portrait,
                            MonitorWidth = 1080,
                            MonitorHeight = 1920,
                            VisibleBounds = new WindowRect(2560, 0, 1080, 960)
                        }
                    ]
                }
            ]
        };

        storage.SavePresets(file);
        PresetsFile loaded = storage.LoadPresets();

        Assert.Single(loaded.Presets);
        Preset preset = loaded.Presets[0];
        Assert.Equal("Разработка", preset.Name);
        Assert.Equal("Ctrl+Alt+1", preset.Hotkey?.DisplayText);
        Assert.Single(preset.Windows);
        Assert.Equal("Microsoft.WindowsTerminal_8wekyb3d8bbwe!App", preset.Windows[0].AppUserModelId);
        Assert.Equal(@"D:\Projects\DeskCast", preset.Windows[0].ExplorerPath);
        Assert.Equal(@"\\?\DISPLAY#DELA0D4#5&1234", preset.Windows[0].MonitorDeviceId);
        Assert.Equal(MonitorOrientation.Portrait, preset.Windows[0].MonitorOrientation);
    }

    [Theory]
    [InlineData(0, "0 окон")]
    [InlineData(1, "1 окно")]
    [InlineData(2, "2 окна")]
    [InlineData(4, "4 окна")]
    [InlineData(5, "5 окон")]
    [InlineData(11, "11 окон")]
    [InlineData(14, "14 окон")]
    [InlineData(21, "21 окно")]
    [InlineData(22, "22 окна")]
    [InlineData(25, "25 окон")]
    public void FormatWindowsCount_UsesCorrectRussianDeclension(int count, string expected)
    {
        Assert.Equal(expected, Preset.FormatWindowsCount(count));
    }

    [Fact]
    public void LoadSettings_LegacyStage1Json_DefaultsQuickSwitcherToAltTilde()
    {
        var logger = new AppLogger(_tempDir);
        var storage = new StorageService(logger, _tempDir);

        string legacyJson = """
            {
              "schemaVersion": 1,
              "startWithWindows": true,
              "startMinimizedToTray": true,
              "launchTimeoutMs": 10000
            }
            """;
        File.WriteAllText(Path.Combine(_tempDir, "settings.json"), legacyJson);

        AppSettings loaded = storage.LoadSettings();

        Assert.True(loaded.QuickSwitcherEnabled);
        Assert.NotNull(loaded.QuickSwitcherHotkey);
        Assert.Equal("Alt+~", loaded.QuickSwitcherHotkey!.DisplayText);
    }

    [Fact]
    public void LoadSettings_OldDefaultCtrlAltSpace_MigratesToAltTilde()
    {
        var logger = new AppLogger(_tempDir);
        var storage = new StorageService(logger, _tempDir);

        string oldDefaultJson = """
            {
              "schemaVersion": 1,
              "quickSwitcherEnabled": true,
              "quickSwitcherHotkey": {
                "modifiers": "Alt, Control",
                "virtualKey": 32,
                "displayText": "Ctrl+Alt+Space"
              }
            }
            """;
        File.WriteAllText(Path.Combine(_tempDir, "settings.json"), oldDefaultJson);

        AppSettings loaded = storage.LoadSettings();

        Assert.True(loaded.QuickSwitcherEnabled);
        Assert.NotNull(loaded.QuickSwitcherHotkey);
        Assert.Equal("Alt+~", loaded.QuickSwitcherHotkey!.DisplayText);
        Assert.Equal(0xC0, loaded.QuickSwitcherHotkey.VirtualKey);
    }

    [Fact]
    public void SaveAndLoadSettings_DisabledQuickSwitcher_RemainsDisabled()
    {
        var logger = new AppLogger(_tempDir);
        var storage = new StorageService(logger, _tempDir);

        var settings = new AppSettings
        {
            QuickSwitcherEnabled = false,
            QuickSwitcherHotkey = null
        };

        storage.SaveSettings(settings);
        AppSettings loaded = storage.LoadSettings();

        Assert.False(loaded.QuickSwitcherEnabled);
    }

    [Fact]
    public async Task ExportAndImportPresets_RoundTripsStage4Fields_AndRejectsInvalidJson()
    {
        var logger = new AppLogger(_tempDir);
        var storage = new StorageService(logger, _tempDir);

        var preset = new Preset
        {
            Name = "Стрим",
            AudioOutputDeviceId = "{0.0.0.00000000}.{11111111-2222-3333-4444-555555555555}",
            AudioOutputDeviceName = "Наушники HyperX",
            Actions =
            [
                new PresetAction { Kind = PresetActionKind.OpenUrl, Target = "https://twitch.tv" },
                new PresetAction { Kind = PresetActionKind.RunCommand, Target = "obs64.exe", Arguments = "--startreplaybuffer" }
            ]
        };

        string exportPath = Path.Combine(_tempDir, "backup.json");
        await storage.ExportPresetsAsync(exportPath, [preset]);
        IReadOnlyList<Preset> imported = await storage.ImportPresetsAsync(exportPath);

        Assert.Single(imported);
        Assert.Equal("Стрим", imported[0].Name);
        Assert.Equal(preset.AudioOutputDeviceId, imported[0].AudioOutputDeviceId);
        Assert.Equal("Наушники HyperX", imported[0].AudioOutputDeviceName);
        Assert.Equal(2, imported[0].Actions.Count);
        Assert.Equal("https://twitch.tv", imported[0].Actions[0].Target);

        string brokenPath = Path.Combine(_tempDir, "broken.json");
        await File.WriteAllTextAsync(brokenPath, "{ not valid json");
        await Assert.ThrowsAsync<InvalidDataException>(() => storage.ImportPresetsAsync(brokenPath));

        string foreignPath = Path.Combine(_tempDir, "foreign.json");
        await File.WriteAllTextAsync(foreignPath, """{"foo": "bar"}""");
        await Assert.ThrowsAsync<InvalidDataException>(() => storage.ImportPresetsAsync(foreignPath));
    }

    [Fact]
    public void MergeImportedPresets_AssignsNewIds_RenamesDuplicates_AndClearsConflictingHotkeys()
    {
        var existingId = Guid.NewGuid();
        var sharedHotkey = new HotkeyBinding
        {
            Modifiers = HotkeyModifiers.Control | HotkeyModifiers.Alt,
            VirtualKey = 0x31,
            DisplayText = "Ctrl+Alt+1"
        };
        var freeHotkey = new HotkeyBinding
        {
            Modifiers = HotkeyModifiers.Control | HotkeyModifiers.Alt,
            VirtualKey = 0x32,
            DisplayText = "Ctrl+Alt+2"
        };

        var existing = new List<Preset>
        {
            new() { Id = existingId, Name = "Работа", Hotkey = sharedHotkey.Clone() }
        };

        var imported = new List<Preset>
        {
            new() { Id = existingId, Name = "Работа", Hotkey = sharedHotkey.Clone() },
            new() { Id = Guid.NewGuid(), Name = "Отдых", Hotkey = freeHotkey.Clone() }
        };

        IReadOnlyList<Preset> merged = StorageService.MergeImportedPresets(existing, imported);

        Assert.Equal(2, merged.Count);
        Assert.NotEqual(existingId, merged[0].Id);
        Assert.Equal("Работа (импорт)", merged[0].Name);
        Assert.Null(merged[0].Hotkey);

        Assert.Equal("Отдых", merged[1].Name);
        Assert.NotNull(merged[1].Hotkey);
        Assert.Equal("Ctrl+Alt+2", merged[1].Hotkey!.DisplayText);
    }

    [Fact]
    public void LoadPresetsAndSettings_LegacyJson_DefaultsStage4FieldsSafely()
    {
        var logger = new AppLogger(_tempDir);
        var storage = new StorageService(logger, _tempDir);

        string legacyPresets = """
            {
              "schemaVersion": 1,
              "presets": [
                { "name": "Старый пресет", "windows": [] }
              ]
            }
            """;
        File.WriteAllText(Path.Combine(_tempDir, "presets.json"), legacyPresets);

        PresetsFile loadedPresets = storage.LoadPresets();
        Assert.Single(loadedPresets.Presets);
        Assert.Null(loadedPresets.Presets[0].AudioOutputDeviceId);
        Assert.NotNull(loadedPresets.Presets[0].Actions);
        Assert.Empty(loadedPresets.Presets[0].Actions);

        string legacySettings = """{ "schemaVersion": 1 }""";
        File.WriteAllText(Path.Combine(_tempDir, "settings.json"), legacySettings);

        AppSettings loadedSettings = storage.LoadSettings();
        Assert.Null(loadedSettings.LastAppliedPresetId);
        Assert.False(loadedSettings.AutoRestoreOnDisplayChange);
        Assert.True(loadedSettings.AutoCheckUpdatesEnabled);
        Assert.Equal(6, loadedSettings.UpdateCheckIntervalHours);
        Assert.Null(loadedSettings.LastNotifiedUpdateVersion);
        Assert.Null(loadedSettings.SkippedUpdateVersion);
        Assert.Null(loadedSettings.UpdateCheckETag);
        Assert.Equal(AppThemeMode.System, loadedSettings.ThemeMode);
        Assert.True(loadedSettings.UseSystemAccentColor);
    }

    [Fact]
    public void SaveAndLoadSettings_ThemeModeAndSystemAccent_RoundTripsCorrectly()
    {
        var logger = new AppLogger(_tempDir);
        var storage = new StorageService(logger, _tempDir);

        var settings = new AppSettings
        {
            ThemeMode = AppThemeMode.Light,
            UseSystemAccentColor = false
        };

        storage.SaveSettings(settings);
        AppSettings loaded = storage.LoadSettings();

        Assert.Equal(AppThemeMode.Light, loaded.ThemeMode);
        Assert.False(loaded.UseSystemAccentColor);
    }

    [Fact]
    public void LoadSettings_InvalidUpdateInterval_NormalizesToDefault6Hours()
    {
        var logger = new AppLogger(_tempDir);
        var storage = new StorageService(logger, _tempDir);

        string json = """
            {
              "schemaVersion": 1,
              "autoCheckUpdatesEnabled": false,
              "updateCheckIntervalHours": 99
            }
            """;
        File.WriteAllText(Path.Combine(_tempDir, "settings.json"), json);

        AppSettings loaded = storage.LoadSettings();
        Assert.False(loaded.AutoCheckUpdatesEnabled);
        Assert.Equal(6, loaded.UpdateCheckIntervalHours);
    }

    [Fact]
    public void LoadSettings_LegacyJsonWithoutWindowBounds_DefaultsMainWindowBoundsSafely()
    {
        var logger = new AppLogger(_tempDir);
        var storage = new StorageService(logger, _tempDir);

        string legacyJson = """{ "schemaVersion": 1 }""";
        File.WriteAllText(Path.Combine(_tempDir, "settings.json"), legacyJson);

        AppSettings loaded = storage.LoadSettings();
        Assert.Null(loaded.MainWindowBounds);
        Assert.False(loaded.MainWindowMaximized);
    }

    [Fact]
    public void SaveAndLoadSettings_MainWindowBoundsAndMaximized_RoundTripsCorrectly()
    {
        var logger = new AppLogger(_tempDir);
        var storage = new StorageService(logger, _tempDir);

        var settings = new AppSettings
        {
            MainWindowBounds = new WindowRect(120, 80, 1280, 800),
            MainWindowMaximized = true
        };

        storage.SaveSettings(settings);
        AppSettings loaded = storage.LoadSettings();

        Assert.NotNull(loaded.MainWindowBounds);
        Assert.Equal(120, loaded.MainWindowBounds!.Left);
        Assert.Equal(80, loaded.MainWindowBounds.Top);
        Assert.Equal(1280, loaded.MainWindowBounds.Width);
        Assert.Equal(800, loaded.MainWindowBounds.Height);
        Assert.True(loaded.MainWindowMaximized);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }
}
