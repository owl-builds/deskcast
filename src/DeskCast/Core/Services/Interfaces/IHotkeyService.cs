using DeskCast.Core.Models;

namespace DeskCast.Core.Services.Interfaces;

public interface IHotkeyService : IDisposable
{
    event Action<string>? HotkeyPressed;
    void Initialize();
    bool Register(string actionId, HotkeyBinding binding, out string? errorMessage);
    void Unregister(string actionId);
    void UnregisterAll();
}
