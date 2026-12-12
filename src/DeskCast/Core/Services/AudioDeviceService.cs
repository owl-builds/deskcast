using DeskCast.Core.Models;
using DeskCast.Core.Native;
using DeskCast.Core.Services.Interfaces;

namespace DeskCast.Core.Services;

/// <summary>
/// Сервис перечисления активных устройств вывода звука и переключения устройства по умолчанию.
/// </summary>
public sealed class AudioDeviceService : IAudioDeviceService
{
    private readonly IAppLogger _logger;

    public AudioDeviceService(IAppLogger logger)
    {
        _logger = logger;
    }

    public IReadOnlyList<AudioDeviceInfo> GetPlaybackDevices()
    {
        try
        {
            return CoreAudioInterop.EnumerateActivePlaybackDevices();
        }
        catch (Exception ex)
        {
            _logger.Warn($"Не удалось получить список устройств воспроизведения: {ex.Message}");
            return Array.Empty<AudioDeviceInfo>();
        }
    }

    public bool TrySetDefaultPlaybackDevice(string deviceId, out string? errorMessage)
    {
        errorMessage = null;
        if (string.IsNullOrWhiteSpace(deviceId))
        {
            errorMessage = "Не указан идентификатор устройства воспроизведения.";
            return false;
        }

        try
        {
            IReadOnlyList<AudioDeviceInfo> devices = CoreAudioInterop.EnumerateActivePlaybackDevices();
            AudioDeviceInfo? match = devices.FirstOrDefault(d =>
                string.Equals(d.Id, deviceId, StringComparison.OrdinalIgnoreCase));

            if (match is null)
            {
                errorMessage = "Выбранное аудиоустройство сейчас не подключено.";
                _logger.Warn($"Не удалось переключить звук: устройство '{deviceId}' не найдено среди активных.");
                return false;
            }

            if (match.IsDefault)
            {
                return true;
            }

            int hr = CoreAudioInterop.SetDefaultPlaybackDevice(match.Id);
            if (hr != 0)
            {
                errorMessage = $"Ошибка переключения аудиоустройства (HRESULT 0x{hr:X8}).";
                _logger.Warn($"SetDefaultEndpoint вернул HRESULT 0x{hr:X8} для '{match.Name}'.");
                return false;
            }

            _logger.Info($"Устройство вывода звука переключено на «{match.Name}».");
            return true;
        }
        catch (Exception ex)
        {
            errorMessage = $"Ошибка переключения звука: {ex.Message}";
            _logger.Error($"Ошибка переключения аудиоустройства '{deviceId}'", ex);
            return false;
        }
    }
}
