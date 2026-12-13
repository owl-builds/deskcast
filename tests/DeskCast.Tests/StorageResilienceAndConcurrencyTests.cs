using System.IO;
using DeskCast.Core.Models;
using DeskCast.Core.Services;
using Xunit;

namespace DeskCast.Tests;

public sealed class StorageResilienceAndConcurrencyTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(
        Path.GetTempPath(),
        "DeskCast_StorageResilience_" + Guid.NewGuid().ToString("N"));

    public StorageResilienceAndConcurrencyTests()
    {
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public void LoadPresets_CorruptedJson_CreatesBakFileAndReturnsEmpty()
    {
        var logger = new AppLogger(_tempDir);
        var storage = new StorageService(logger, _tempDir);
        string presetsPath = Path.Combine(_tempDir, "presets.json");
        File.WriteAllText(presetsPath, "{ \"presets\": [ corrupted");

        PresetsFile loaded = storage.LoadPresets();

        Assert.NotNull(loaded.Presets);
        Assert.Empty(loaded.Presets);
        Assert.True(File.Exists(presetsPath + ".bak"));
    }

    [Fact]
    public void LoadSettings_CorruptedJson_CreatesBakAndReturnsDefaults()
    {
        var logger = new AppLogger(_tempDir);
        var storage = new StorageService(logger, _tempDir);
        string settingsPath = Path.Combine(_tempDir, "settings.json");
        File.WriteAllText(settingsPath, "{ \"schemaVersion\": 1, \"smartSnapEnabled\": ");

        AppSettings loaded = storage.LoadSettings();

        Assert.Equal(1, loaded.SchemaVersion);
        Assert.True(loaded.QuickSwitcherEnabled);
        Assert.Equal(6, loaded.UpdateCheckIntervalHours);
        Assert.True(File.Exists(settingsPath + ".bak"));
    }

    [Fact]
    public void LoadSettings_EmptyFileZeroBytes_CreatesBakAndReturnsDefaults()
    {
        var logger = new AppLogger(_tempDir);
        var storage = new StorageService(logger, _tempDir);
        string settingsPath = Path.Combine(_tempDir, "settings.json");
        File.WriteAllText(settingsPath, string.Empty);

        AppSettings loaded = storage.LoadSettings();

        Assert.Equal(1, loaded.SchemaVersion);
        Assert.True(loaded.AutoCheckUpdatesEnabled);
        Assert.NotNull(loaded.TitleButtonExcludedProcesses);
        Assert.True(File.Exists(settingsPath + ".bak"));
    }

    [Fact]
    public void LoadPresets_EmptyFileZeroBytes_CreatesBakAndReturnsEmpty()
    {
        var logger = new AppLogger(_tempDir);
        var storage = new StorageService(logger, _tempDir);
        string presetsPath = Path.Combine(_tempDir, "presets.json");
        File.WriteAllText(presetsPath, "   ");

        PresetsFile loaded = storage.LoadPresets();

        Assert.NotNull(loaded.Presets);
        Assert.Empty(loaded.Presets);
        Assert.True(File.Exists(presetsPath + ".bak"));
    }

    [Fact]
    public void LoadPresets_NullNestedCollections_NormalizesToEmptyLists()
    {
        var logger = new AppLogger(_tempDir);
        var storage = new StorageService(logger, _tempDir);
        string presetsPath = Path.Combine(_tempDir, "presets.json");
        File.WriteAllText(presetsPath, """
            {
              "schemaVersion": 1,
              "presets": [
                {
                  "name": "С нулевыми коллекциями",
                  "windows": null,
                  "actions": null
                }
              ]
            }
            """);

        PresetsFile loaded = storage.LoadPresets();

        Assert.Single(loaded.Presets);
        Assert.NotNull(loaded.Presets[0].Windows);
        Assert.Empty(loaded.Presets[0].Windows);
        Assert.NotNull(loaded.Presets[0].Actions);
        Assert.Empty(loaded.Presets[0].Actions);
    }

    [Fact]
    public void LoadSettings_NullExcludedProcesses_NormalizesToEmptyList()
    {
        var logger = new AppLogger(_tempDir);
        var storage = new StorageService(logger, _tempDir);
        File.WriteAllText(Path.Combine(_tempDir, "settings.json"), """
            {
              "schemaVersion": 1,
              "titleButtonExcludedProcesses": null
            }
            """);

        AppSettings loaded = storage.LoadSettings();

        Assert.NotNull(loaded.TitleButtonExcludedProcesses);
        Assert.Empty(loaded.TitleButtonExcludedProcesses);
    }

    [Fact]
    public async Task UpdateSettings_ConcurrentMutationsFromMultipleThreads_NeverLosesFields()
    {
        var logger = new AppLogger(_tempDir);
        var storage = new StorageService(logger, _tempDir);
        Guid expectedPresetId = Guid.NewGuid();

        var tasks = new List<Task>();
        for (int i = 0; i < 20; i++)
        {
            int idx = i;
            tasks.Add(Task.Run(() =>
            {
                switch (idx % 5)
                {
                    case 0:
                        storage.UpdateSettings(s => s.LastAppliedPresetId = expectedPresetId);
                        break;
                    case 1:
                        storage.UpdateSettings(s => s.UpdateCheckETag = "\"etag-concurrent\"");
                        break;
                    case 2:
                        storage.UpdateSettings(s => s.SmartSnapEnabled = true);
                        break;
                    case 3:
                        storage.UpdateSettings(s => s.SkippedUpdateVersion = "1.2.0");
                        break;
                    case 4:
                        storage.UpdateSettings(s =>
                        {
                            string proc = $"app_{idx}";
                            if (!s.TitleButtonExcludedProcesses.Contains(proc))
                            {
                                s.TitleButtonExcludedProcesses.Add(proc);
                            }
                        });
                        break;
                }
            }));
        }

        await Task.WhenAll(tasks);

        // Проверяем и кэш, и перечитывание новым экземпляром StorageService с диска.
        AppSettings fromCache = storage.LoadSettings();
        var freshStorage = new StorageService(logger, _tempDir);
        AppSettings fromDisk = freshStorage.LoadSettings();

        foreach (AppSettings snapshot in new[] { fromCache, fromDisk })
        {
            Assert.Equal(expectedPresetId, snapshot.LastAppliedPresetId);
            Assert.Equal("\"etag-concurrent\"", snapshot.UpdateCheckETag);
            Assert.True(snapshot.SmartSnapEnabled);
            Assert.Equal("1.2.0", snapshot.SkippedUpdateVersion);
            Assert.Contains("app_4", snapshot.TitleButtonExcludedProcesses);
            Assert.Contains("app_9", snapshot.TitleButtonExcludedProcesses);
            Assert.Contains("app_14", snapshot.TitleButtonExcludedProcesses);
            Assert.Contains("app_19", snapshot.TitleButtonExcludedProcesses);
        }
    }

    [Fact]
    public void UpdateSettings_MutateThrowsException_DoesNotCorruptCacheOrDisk()
    {
        var logger = new AppLogger(_tempDir);
        var storage = new StorageService(logger, _tempDir);
        storage.UpdateSettings(s =>
        {
            s.SmartSnapEnabled = true;
            s.SkippedUpdateVersion = "1.1.5";
        });

        Assert.Throws<InvalidOperationException>(() =>
            storage.UpdateSettings(s =>
            {
                s.SmartSnapEnabled = false;
                s.SkippedUpdateVersion = "9.9.9";
                throw new InvalidOperationException("Сбой в середине мутации");
            }));

        AppSettings afterCache = storage.LoadSettings();
        AppSettings afterDisk = new StorageService(logger, _tempDir).LoadSettings();

        Assert.True(afterCache.SmartSnapEnabled);
        Assert.Equal("1.1.5", afterCache.SkippedUpdateVersion);
        Assert.True(afterDisk.SmartSnapEnabled);
        Assert.Equal("1.1.5", afterDisk.SkippedUpdateVersion);
    }

    [Fact]
    public void UpdateSettings_FiresSettingsChangedEvent_AndReturnsIsolatedSnapshot()
    {
        var logger = new AppLogger(_tempDir);
        var storage = new StorageService(logger, _tempDir);
        AppSettings? eventSnapshot = null;
        storage.SettingsChanged += s => eventSnapshot = s;

        AppSettings returned = storage.UpdateSettings(s =>
        {
            s.VerboseLoggingEnabled = true;
            s.TitleButtonExcludedProcesses.Add("notepad");
        });

        // Мутируем возвращённый объект снаружи — внутренний кэш не должен пострадать.
        returned.VerboseLoggingEnabled = false;
        returned.TitleButtonExcludedProcesses.Add("hacked");

        AppSettings cached = storage.LoadSettings();
        Assert.NotNull(eventSnapshot);
        Assert.True(eventSnapshot!.VerboseLoggingEnabled);
        Assert.True(cached.VerboseLoggingEnabled);
        Assert.Single(cached.TitleButtonExcludedProcesses);
        Assert.Equal("notepad", cached.TitleButtonExcludedProcesses[0]);
    }

    [Fact]
    public void MergeImportedPresets_MultipleDuplicates_IncrementsSuffixAndChecksQuickSwitcherConflict()
    {
        var altTilde = HotkeyBinding.CreateDefaultQuickSwitcher();
        var existing = new List<Preset>
        {
            new() { Id = Guid.NewGuid(), Name = "Работа" }
        };

        var imported = new List<Preset>
        {
            new() { Id = Guid.NewGuid(), Name = "Работа", Hotkey = altTilde.Clone() },
            new() { Id = Guid.NewGuid(), Name = "Работа" },
            new() { Id = Guid.NewGuid(), Name = "Работа" }
        };

        IReadOnlyList<Preset> merged = StorageService.MergeImportedPresets(existing, imported, altTilde);

        Assert.Equal(3, merged.Count);
        Assert.Equal("Работа (импорт)", merged[0].Name);
        Assert.Null(merged[0].Hotkey); // Очищен из-за конфликта с QuickSwitcherHotkey (Alt+~)
        Assert.Equal("Работа (импорт 2)", merged[1].Name);
        Assert.Equal("Работа (импорт 3)", merged[2].Name);
    }

    [Fact]
    public void LoadSettings_LegacyV110Json_DefaultsV120FieldsSafely()
    {
        var logger = new AppLogger(_tempDir);
        var storage = new StorageService(logger, _tempDir);
        File.WriteAllText(Path.Combine(_tempDir, "settings.json"), """
            {
              "schemaVersion": 1,
              "autoCheckUpdatesEnabled": true,
              "updateCheckIntervalHours": 12,
              "skippedUpdateVersion": "1.1.1"
            }
            """);

        AppSettings loaded = storage.LoadSettings();

        Assert.Equal(12, loaded.UpdateCheckIntervalHours);
        Assert.Equal("1.1.1", loaded.SkippedUpdateVersion);
        Assert.False(loaded.VerboseLoggingEnabled);
    }

    [Fact]
    public void AppLogger_VerboseDisabled_SkipsDebugEntriesButWritesInfoWarnError()
    {
        var logger = new AppLogger(_tempDir)
        {
            VerboseEnabled = false
        };

        logger.Debug("hidden-debug-line");
        logger.Info("visible-info-line");
        logger.Warn("visible-warn-line");

        string content = File.ReadAllText(logger.LogFilePath);
        Assert.DoesNotContain("hidden-debug-line", content);
        Assert.Contains("visible-info-line", content);
        Assert.Contains("visible-warn-line", content);

        logger.VerboseEnabled = true;
        logger.Debug("now-visible-debug-line");

        string updatedContent = File.ReadAllText(logger.LogFilePath);
        Assert.Contains("now-visible-debug-line", updatedContent);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }
}
