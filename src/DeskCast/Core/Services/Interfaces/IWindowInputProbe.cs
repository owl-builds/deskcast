using DeskCast.Core.Models;

namespace DeskCast.Core.Services.Interfaces;

/// <summary>
/// Снимок параметров стиля окна для проверки правил видимости кнопки переноса.
/// </summary>
public readonly record struct WindowStyleFlags(
    bool IsVisible,
    bool IsMinimized,
    bool IsMaximized,
    bool IsCloaked,
    bool IsToolWindow,
    bool IsNoActivate,
    bool HasOwnerWithoutAppWindow,
    bool HasCaption,
    bool HasThickFrame);

/// <summary>
/// Тонкая абстракция Win32-запросов состояния окон, курсора и клавиш для SmartSnapService и TitleButtonService.
/// </summary>
public interface IWindowInputProbe
{
    bool IsCurrentProcessElevated { get; }
    int CurrentProcessId { get; }

    bool IsWindow(nint hwnd);
    bool IsZoomed(nint hwnd);
    void RestoreWindow(nint hwnd);
    nint GetForegroundRootWindow();
    (uint ProcessId, string ProcessName, bool IsElevated) GetProcessInfo(nint hwnd);
    string GetClassName(nint hwnd);
    bool TryGetBounds(nint hwnd, out WindowRect rawBounds, out WindowRect visibleBounds);
    WindowStyleFlags GetWindowStyleFlags(nint hwnd);
    bool IsNotificationStateBlocking();
    WindowRect? TryGetCaptionButtonBounds(nint hwnd);
    int QueryHitTest(nint hwnd, int screenX, int screenY, uint timeoutMs = 30);
    bool TryGetCursorPos(out int x, out int y);
    bool IsKeyDown(int virtualKey);
    bool TrySampleScreenLuminance(int screenX, int screenY, out double relativeLuminance);
}
