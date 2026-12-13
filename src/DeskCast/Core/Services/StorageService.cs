using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using DeskCast.Core.Models;
using DeskCast.Core.Services.Interfaces;

namespace DeskCast.Core.Services;

/// <summary>
/// Атомарное чтение и запись JSON-конфигурации в %AppData%\DeskCast\.
/// </summary>
public sealed class StorageService : IStorageService
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly IAppLogger _logger;
    private readonly object _sync = new();
    private AppSettings? _cachedSettings;

    public string DataDirectory { get; }
    public event Action<AppSettings>? SettingsChanged;
    private string PresetsPath => Path.Combine(DataDirectory, "presets.json");
    private string SettingsPath => Path.Combine(DataDirectory, "settings.json");

    public StorageService(IAppLogger logger, string? dataDirectory = null)
    {
        _logger = logger;
        DataDirectory = string.IsNullOrWhiteSpace(dataDirectory)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DeskCast")
            : dataDirectory;
        Directory.CreateDirectory(DataDirectory);
    }

    public PresetsFile LoadPresets()
    {
        PresetsFile file = LoadOrDefault(PresetsPath, () => new PresetsFile());
        file.Presets ??= [];
        foreach (Preset preset in file.Presets)
        {
            preset.Windows ??= [];
            preset.Actions ??= [];
        }

        return file;
    }

    public void SavePresets(PresetsFile file) => SaveAtomic(PresetsPath, file);

    public AppSettings LoadSettings()
    {
        lock (_sync)
        {
            return EnsureSettingsLoadedLocked().Clone();
        }
    }

    public void SaveSettings(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        AppSettings snapshot;
        lock (_sync)
        {
            AppSettings normalized = settings.Clone();
            NormalizeSettings(normalized);
            SaveAtomicLocked(SettingsPath, normalized);
            _cachedSettings = normalized;
            snapshot = normalized.Clone();
        }

        SettingsChanged?.Invoke(snapshot);
    }

    public AppSettings UpdateSettings(Action<AppSettings> mutate)
    {
        ArgumentNullException.ThrowIfNull(mutate);

        AppSettings snapshot;
        lock (_sync)
        {
            AppSettings current = EnsureSettingsLoadedLocked();
            AppSettings working = current.Clone();
            mutate(working);
            NormalizeSettings(working);
            SaveAtomicLocked(SettingsPath, working);
            _cachedSettings = working;
            snapshot = working.Clone();
        }

        if (SettingsChanged is { } handlers)
        {
            handlers.Invoke(snapshot.Clone());
        }

        return snapshot;
    }

    private AppSettings EnsureSettingsLoadedLocked()
    {
        if (_cachedSettings is not null)
        {
            return _cachedSettings;
        }

        AppSettings settings = LoadOrDefaultLocked(SettingsPath, () => new AppSettings());
        bool migrated = false;
        if (settings.QuickSwitcherEnabled &&
            settings.QuickSwitcherHotkey is { } qsHotkey &&
            qsHotkey.Modifiers == (HotkeyModifiers.Control | HotkeyModifiers.Alt) &&
            qsHotkey.VirtualKey == 0x20)
        {
            // Автоматическое обновление старого дефолтного хоткея Ctrl+Alt+Space на Alt+~.
            settings.QuickSwitcherHotkey = HotkeyBinding.CreateDefaultQuickSwitcher();
            migrated = true;
        }

        NormalizeSettings(settings);
        if (migrated)
        {
            SaveAtomicLocked(SettingsPath, settings);
        }

        _cachedSettings = settings;
        return _cachedSettings;
    }

    private static void NormalizeSettings(AppSettings settings)
    {
        settings.TitleButtonExcludedProcesses ??= [];

        if (!AppSettings.AllowedUpdateCheckIntervalsHours.Contains(settings.UpdateCheckIntervalHours))
        {
            settings.UpdateCheckIntervalHours = 6;
        }
    }

    public async Task ExportPresetsAsync(string filePath, IEnumerable<Preset> presets)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            throw new ArgumentException("Не указан путь для экспорта пресетов.", nameof(filePath));
        }

        var payload = new PresetsFile
        {
            SchemaVersion = 1,
            Presets = presets.ToList()
        };

        string? directory = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        string json = JsonSerializer.Serialize(payload, JsonOptions);
        await File.WriteAllTextAsync(filePath, json, Utf8NoBom).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<Preset>> ImportPresetsAsync(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            throw new FileNotFoundException("Выбранный файл пресетов не найден.", filePath);
        }

        string json = await File.ReadAllTextAsync(filePath, Utf8NoBom).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new InvalidDataException("Файл пуст и не содержит пресетов DeskCast.");
        }

        PresetsFile? parsed;
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object ||
                !doc.RootElement.TryGetProperty("presets", out JsonElement presetsElem) ||
                presetsElem.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidDataException("Файл не является корректной резервной копией пресетов DeskCast.");
            }

            parsed = JsonSerializer.Deserialize<PresetsFile>(json, JsonOptions);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("Файл повреждён или имеет неверный формат JSON.", ex);
        }

        if (parsed?.Presets is null || parsed.Presets.Count == 0)
        {
            throw new InvalidDataException("В выбранном файле нет ни одного пресета.");
        }

        return parsed.Presets;
    }

    /// <summary>
    /// Безопасное слияние импортированных пресетов с текущими:
    /// выдаёт новые Id, добавляет суффикс «(импорт)» при совпадении имени и очищает конфликтующие хоткеи.
    /// </summary>
    public static IReadOnlyList<Preset> MergeImportedPresets(
        IReadOnlyList<Preset> existing,
        IEnumerable<Preset> imported,
        HotkeyBinding? quickSwitcherHotkey = null)
    {
        var usedNames = new HashSet<string>(
            existing.Select(p => p.Name.Trim()),
            StringComparer.OrdinalIgnoreCase);

        var usedHotkeys = existing
            .Where(p => p.Hotkey is { IsValid: true })
            .Select(p => p.Hotkey!)
            .ToList();

        if (quickSwitcherHotkey is { IsValid: true })
        {
            usedHotkeys.Add(quickSwitcherHotkey);
        }

        var merged = new List<Preset>();
        DateTime now = DateTime.UtcNow;

        foreach (Preset src in imported)
        {
            string baseName = string.IsNullOrWhiteSpace(src.Name) ? "Пресет" : src.Name.Trim();
            string uniqueName = baseName;
            if (usedNames.Contains(uniqueName))
            {
                uniqueName = $"{baseName} (импорт)";
                int suffix = 2;
                while (usedNames.Contains(uniqueName))
                {
                    uniqueName = $"{baseName} (импорт {suffix})";
                    suffix++;
                }
            }
            usedNames.Add(uniqueName);

            HotkeyBinding? clonedHotkey = null;
            if (src.Hotkey is { IsValid: true })
            {
                bool conflict = usedHotkeys.Any(h => h.Equals(src.Hotkey));
                if (!conflict)
                {
                    clonedHotkey = src.Hotkey.Clone();
                    usedHotkeys.Add(clonedHotkey);
                }
            }

            var clone = new Preset
            {
                Id = Guid.NewGuid(),
                Name = uniqueName,
                Hotkey = clonedHotkey,
                ExtraWindowsPolicy = src.ExtraWindowsPolicy,
                AudioOutputDeviceId = src.AudioOutputDeviceId,
                AudioOutputDeviceName = src.AudioOutputDeviceName,
                CreatedAtUtc = now,
                UpdatedAtUtc = now,
                Windows = (src.Windows ?? []).Select(w => new WindowSnapshot
                {
                    Id = Guid.NewGuid(),
                    IsEnabled = w.IsEnabled,
                    ProcessName = w.ProcessName,
                    ProcessPath = w.ProcessPath,
                    AppUserModelId = w.AppUserModelId,
                    ExplorerPath = w.ExplorerPath,
                    ProcessProfile = w.ProcessProfile,
                    ClassName = w.ClassName,
                    Title = w.Title,
                    TitleMatchPattern = w.TitleMatchPattern,
                    MatchOrder = w.MatchOrder,
                    ZOrder = w.ZOrder,
                    IsPrivateWindow = w.IsPrivateWindow,
                    WindowState = w.WindowState,
                    MonitorDeviceId = w.MonitorDeviceId,
                    MonitorDeviceName = w.MonitorDeviceName,
                    MonitorOrientation = w.MonitorOrientation,
                    MonitorWidth = w.MonitorWidth,
                    MonitorHeight = w.MonitorHeight,
                    VisibleBounds = w.VisibleBounds.Clone()
                }).ToList(),
                Actions = new System.Collections.ObjectModel.ObservableCollection<PresetAction>(
                    (src.Actions ?? []).Select(a => a.CloneWithNewId()))
            };

            merged.Add(clone);
        }

        return merged;
    }

    private T LoadOrDefault<T>(string path, Func<T> fallbackFactory)
    {
        lock (_sync)
        {
            return LoadOrDefaultLocked(path, fallbackFactory);
        }
    }

    private T LoadOrDefaultLocked<T>(string path, Func<T> fallbackFactory)
    {
        if (!File.Exists(path))
        {
            return fallbackFactory();
        }

        try
        {
            string json = File.ReadAllText(path, Utf8NoBom);
            if (string.IsNullOrWhiteSpace(json))
            {
                _logger.Warn($"Файл {Path.GetFileName(path)} пуст, создаётся резервная копия и применяются значения по умолчанию.");
                TryBackupCorruptedFile(path);
                return fallbackFactory();
            }

            T? deserialized = JsonSerializer.Deserialize<T>(json, JsonOptions);
            if (deserialized is null)
            {
                _logger.Warn($"Файл {Path.GetFileName(path)} десериализовался в null, создаётся резервная копия.");
                TryBackupCorruptedFile(path);
                return fallbackFactory();
            }

            return deserialized;
        }
        catch (Exception ex)
        {
            _logger.Error($"Ошибка чтения {Path.GetFileName(path)}, создаётся резервная копия", ex);
            TryBackupCorruptedFile(path);
            return fallbackFactory();
        }
    }

    private void TryBackupCorruptedFile(string path)
    {
        try
        {
            File.Copy(path, path + ".bak", overwrite: true);
        }
        catch (Exception backupEx)
        {
            _logger.Warn($"Не удалось создать резервную копию повреждённого файла {Path.GetFileName(path)}: {backupEx.Message}");
        }
    }

    private void SaveAtomic<T>(string path, T data)
    {
        lock (_sync)
        {
            SaveAtomicLocked(path, data);
        }
    }

    private void SaveAtomicLocked<T>(string path, T data)
    {
        Directory.CreateDirectory(DataDirectory);
        string tempPath = path + ".tmp";
        string json = JsonSerializer.Serialize(data, JsonOptions);
        File.WriteAllText(tempPath, json, Utf8NoBom);
        File.Move(tempPath, path, overwrite: true);
    }
}
