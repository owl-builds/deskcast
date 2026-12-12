using DeskCast.Core.Models;

namespace DeskCast.Core.Services.Interfaces;

public interface IStorageService
{
    string DataDirectory { get; }
    PresetsFile LoadPresets();
    void SavePresets(PresetsFile file);
    AppSettings LoadSettings();
    void SaveSettings(AppSettings settings);
    Task ExportPresetsAsync(string filePath, IEnumerable<Preset> presets);
    Task<IReadOnlyList<Preset>> ImportPresetsAsync(string filePath);
}
