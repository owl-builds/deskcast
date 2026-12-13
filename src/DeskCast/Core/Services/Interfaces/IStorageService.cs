using DeskCast.Core.Models;

namespace DeskCast.Core.Services.Interfaces;

public interface IStorageService
{
    string DataDirectory { get; }
    event Action<AppSettings>? SettingsChanged;
    PresetsFile LoadPresets();
    void SavePresets(PresetsFile file);
    AppSettings LoadSettings();
    void SaveSettings(AppSettings settings);
    AppSettings UpdateSettings(Action<AppSettings> mutate);
    Task ExportPresetsAsync(string filePath, IEnumerable<Preset> presets);
    Task<IReadOnlyList<Preset>> ImportPresetsAsync(string filePath);
}
