using DeskCast.Core.Models;

namespace DeskCast.Core.Services.Interfaces;

public interface IAudioDeviceService
{
    IReadOnlyList<AudioDeviceInfo> GetPlaybackDevices();
    bool TrySetDefaultPlaybackDevice(string deviceId, out string? errorMessage);
}
