namespace DeskCast.Core.Services.Interfaces;

/// <summary>
/// Единый диспетчер событий окон Windows (SetWinEventHook) для Smart Snap и кнопки переноса.
/// </summary>
public interface IWindowEventMonitorService : IDisposable
{
    event Action<nint>? ForegroundChanged;
    event Action? MenuStarted;
    event Action? MenuEnded;
    event Action<nint>? MoveSizeStarted;
    event Action<nint>? MoveSizeEnded;
    event Action<nint>? WindowLocationChanged;
    event Action<nint>? WindowMinimized;
    event Action<nint>? WindowRestored;
    event Action<nint>? WindowDestroyed;
    event Action<nint, bool>? WindowCloakChanged;

    /// <summary>
    /// Активное отслеживаемое окно для событий EVENT_OBJECT_LOCATIONCHANGE.
    /// События перемещения от других (фоновых) окон отбрасываются немедленно.
    /// </summary>
    nint TrackedLocationHwnd { get; set; }

    void Acquire();
    void Release();
    void RegisterIgnoredWindow(nint hwnd);
    void UnregisterIgnoredWindow(nint hwnd);
}
