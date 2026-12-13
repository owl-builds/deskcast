using DeskCast.Core.Models;
using DeskCast.Core.Native;
using DeskCast.Core.Services.Interfaces;

namespace DeskCast.Core.Services;

/// <summary>
/// Нативная Win32-реализация IWindowInputProbe для продакшн-работы SmartSnapService и TitleButtonService.
/// </summary>
public sealed class NativeWindowInputProbe : IWindowInputProbe
{
    public static NativeWindowInputProbe Instance { get; } = new();

    private readonly int _currentPid = Environment.ProcessId;

    public bool IsCurrentProcessElevated => WindowInspector.IsCurrentProcessElevated;

    public int CurrentProcessId => _currentPid;

    public bool IsWindow(nint hwnd) => hwnd != nint.Zero && NativeMethods.IsWindow(hwnd);

    public bool IsZoomed(nint hwnd) => hwnd != nint.Zero && NativeMethods.IsZoomed(hwnd);

    public void RestoreWindow(nint hwnd)
    {
        if (hwnd != nint.Zero)
        {
            NativeMethods.ShowWindow(hwnd, NativeConstants.SW_RESTORE);
        }
    }

    public nint GetForegroundRootWindow()
    {
        nint fgHwnd = NativeMethods.GetForegroundWindow();
        if (fgHwnd == nint.Zero)
        {
            return nint.Zero;
        }

        nint rootHwnd = NativeMethods.GetAncestor(fgHwnd, NativeConstants.GA_ROOT);
        return rootHwnd != nint.Zero ? rootHwnd : fgHwnd;
    }

    public (uint ProcessId, string ProcessName, bool IsElevated) GetProcessInfo(nint hwnd) =>
        WindowInspector.GetProcessInfo(hwnd);

    public string GetClassName(nint hwnd) => WindowInspector.GetClassName(hwnd);

    public bool TryGetBounds(nint hwnd, out WindowRect rawBounds, out WindowRect visibleBounds) =>
        WindowInspector.TryGetBounds(hwnd, out rawBounds, out visibleBounds);

    public WindowStyleFlags GetWindowStyleFlags(nint hwnd)
    {
        long style = NativeMethods.GetWindowLongPtrW(hwnd, NativeConstants.GWL_STYLE).ToInt64();
        long exStyle = NativeMethods.GetWindowLongPtrW(hwnd, NativeConstants.GWL_EXSTYLE).ToInt64();

        bool isAppWindow = (exStyle & NativeConstants.WS_EX_APPWINDOW) != 0;
        bool isToolWindow = (exStyle & NativeConstants.WS_EX_TOOLWINDOW) != 0;
        bool isNoActivate = (exStyle & NativeConstants.WS_EX_NOACTIVATE) != 0;
        bool hasOwnerWithoutApp = NativeMethods.GetWindow(hwnd, NativeConstants.GW_OWNER) != nint.Zero && !isAppWindow;

        return new WindowStyleFlags(
            IsVisible: NativeMethods.IsWindowVisible(hwnd),
            IsMinimized: NativeMethods.IsIconic(hwnd),
            IsMaximized: NativeMethods.IsZoomed(hwnd),
            IsCloaked: WindowInspector.IsCloaked(hwnd),
            IsToolWindow: isToolWindow && !isAppWindow,
            IsNoActivate: isNoActivate,
            HasOwnerWithoutAppWindow: hasOwnerWithoutApp,
            HasCaption: (style & NativeConstants.WS_CAPTION) == NativeConstants.WS_CAPTION,
            HasThickFrame: (style & NativeConstants.WS_THICKFRAME) != 0);
    }

    public bool IsNotificationStateBlocking() => WindowInspector.IsNotificationStateBlocking();

    public WindowRect? TryGetCaptionButtonBounds(nint hwnd) => WindowInspector.TryGetCaptionButtonBounds(hwnd);

    public int QueryHitTest(nint hwnd, int screenX, int screenY, uint timeoutMs = 30) =>
        WindowInspector.QueryHitTest(hwnd, screenX, screenY, timeoutMs);

    public bool TryGetCursorPos(out int x, out int y)
    {
        if (NativeMethods.GetCursorPos(out POINT pt))
        {
            x = pt.X;
            y = pt.Y;
            return true;
        }

        x = 0;
        y = 0;
        return false;
    }

    public bool IsKeyDown(int virtualKey) => (NativeMethods.GetAsyncKeyState(virtualKey) & 0x8000) != 0;

    public bool TrySampleScreenLuminance(int screenX, int screenY, out double relativeLuminance) =>
        NativeWindowOverlayHelper.TrySampleTitleBarLuminance(screenX, screenY, out relativeLuminance);
}
