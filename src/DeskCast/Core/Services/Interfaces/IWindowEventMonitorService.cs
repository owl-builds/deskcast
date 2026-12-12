namespace DeskCast.Core.Services.Interfaces;

/// <summary>
/// Единый диспетчер событий окон Windows (SetWinEventHook) для Smart Snap и кнопки переноса.
/// </summary>
public interface IWindowEventMonitorService : IDisposable
{
    event Action<nint>? ForegroundChanged;
    event Action<nint>? MoveSizeStarted;
    event Action<nint>? MoveSizeEnded;
    event Action<nint>? WindowLocationChanged;
    event Action<nint>? WindowMinimized;
    event Action<nint>? WindowRestored;
    event Action<nint>? WindowDestroyed;
    event Action<nint, bool>? WindowCloakChanged;

    void Acquire();
    void Release();
    void RegisterIgnoredWindow(nint hwnd);
    void UnregisterIgnoredWindow(nint hwnd);
}
