using System.IO;
using System.Windows.Media;
using DeskCast.Core.Models;
using DeskCast.Core.Services;
using DeskCast.Core.Services.Interfaces;
using Xunit;

namespace DeskCast.Tests;

public sealed class Stage3SettingsCompatibilityTests : IDisposable
{
    private readonly string _tempDir;

    public Stage3SettingsCompatibilityTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "DeskCast_Stage3Tests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public void LoadSettings_FromLegacyOrOldStage3Json_PreservesFlagsAndDefaultsGridModifierToShift()
    {
        string legacyJson = """
        {
          "schemaVersion": 1,
          "startWithWindows": true,
          "startMinimizedToTray": false,
          "launchTimeoutMs": 12000,
          "quickSwitcherEnabled": true,
          "smartSnapEnabled": true,
          "smartSnapHotkeysEnabled": true,
          "smartSnapShowCancel": false,
          "snapHotkeys": {
            "topOrMaximize": { "modifiers": 7, "virtualKey": 38, "displayText": "Ctrl+Alt+Shift+Up" }
          },
          "titleButtonEnabled": true
        }
        """;

        File.WriteAllText(Path.Combine(_tempDir, "settings.json"), legacyJson);
        var storage = new StorageService(new NullLogger(), _tempDir);

        AppSettings loaded = storage.LoadSettings();

        Assert.True(loaded.StartWithWindows);
        Assert.False(loaded.StartMinimizedToTray);
        Assert.Equal(12000, loaded.LaunchTimeoutMs);
        Assert.True(loaded.SmartSnapEnabled);
        Assert.True(loaded.TitleButtonEnabled);
        Assert.True(loaded.SmartSnapEdgeEnabled);
        Assert.True(loaded.SmartSnapShiftGridEnabled);
        Assert.Equal(SnapGridModifierKey.Shift, loaded.SmartSnapGridModifier);
        Assert.Equal(AppSettings.AutoGridColorValue, loaded.SmartSnapGridColorHex);
        Assert.Equal(0.35, loaded.SmartSnapGridOpacity, precision: 2);
        Assert.True(loaded.SmartSnapShowFullScreen);
        Assert.True(loaded.SmartSnapShowHalves);
        Assert.True(loaded.SmartSnapShowQuarters);
        Assert.True(loaded.SmartSnapShowThirds);
        Assert.NotNull(loaded.TitleButtonExcludedProcesses);
        Assert.Empty(loaded.TitleButtonExcludedProcesses);

        // Проверяем round-trip сохранения новых настроек сетки.
        loaded.SmartSnapGridModifier = SnapGridModifierKey.Control;
        loaded.SmartSnapGridColorHex = "#10B981";
        loaded.SmartSnapGridOpacity = 0.50;
        loaded.SmartSnapShowQuarters = false;
        storage.SaveSettings(loaded);
        AppSettings reloaded = storage.LoadSettings();
        Assert.Equal(SnapGridModifierKey.Control, reloaded.SmartSnapGridModifier);
        Assert.Equal("#10B981", reloaded.SmartSnapGridColorHex);
        Assert.Equal(0.50, reloaded.SmartSnapGridOpacity, precision: 2);
        Assert.False(reloaded.SmartSnapShowQuarters);
        Assert.True(reloaded.SmartSnapShowFullScreen);
    }

    [Fact]
    public void SystemAccentColorResolver_HandlesAutoDarkAndInvalidInputs()
    {
        Assert.True(SystemAccentColorResolver.IsAutoValue(null));
        Assert.True(SystemAccentColorResolver.IsAutoValue(""));
        Assert.True(SystemAccentColorResolver.IsAutoValue("auto"));
        Assert.True(SystemAccentColorResolver.IsAutoValue("AUTO"));
        Assert.False(SystemAccentColorResolver.IsAutoValue("#EF4444"));

        Assert.True(SystemAccentColorResolver.IsTooDark(Color.FromRgb(10, 10, 10)));
        Assert.False(SystemAccentColorResolver.IsTooDark(Color.FromRgb(0x25, 0x63, 0xEB)));

        Color resolvedHex = SystemAccentColorResolver.ResolveAccentColor("#10B981");
        Assert.Equal(Color.FromRgb(0x10, 0xB9, 0x81), resolvedHex);

        Color fallbackInvalid = SystemAccentColorResolver.ResolveAccentColor("not-a-color");
        Assert.Equal(SystemAccentColorResolver.DefaultFallbackColor, fallbackInvalid);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    private sealed class NullLogger : IAppLogger
    {
        public string LogFilePath => string.Empty;
        public bool VerboseEnabled { get; set; }
        public void Debug(string message) { }
        public void Info(string message) { }
        public void Warn(string message) { }
        public void Error(string message, Exception? exception = null) { }
    }
}
