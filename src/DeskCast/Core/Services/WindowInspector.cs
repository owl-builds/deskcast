using System.IO;
using System.Runtime.InteropServices;
using DeskCast.Core.Models;
using DeskCast.Core.Native;

namespace DeskCast.Core.Services;

/// <summary>
/// Вспомогательные Win32-проверки параметров одного окна (границы DWM, заголовок, UIPI, хит-тест).
/// </summary>
internal static class WindowInspector
{
    private static readonly Lazy<bool> CurrentElevated = new(CheckCurrentProcessElevated);
    private static readonly bool IsWindows11Os = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000);

    public static bool IsCurrentProcessElevated => CurrentElevated.Value;
    public static bool IsWindows11 => IsWindows11Os;

    public static bool TryGetBounds(nint hwnd, out WindowRect rawBounds, out WindowRect visibleBounds)
    {
        if (hwnd == nint.Zero || !NativeMethods.GetWindowRect(hwnd, out RECT rawRect))
        {
            rawBounds = new WindowRect();
            visibleBounds = new WindowRect();
            return false;
        }

        rawBounds = WindowRect.FromEdges(rawRect.Left, rawRect.Top, rawRect.Right, rawRect.Bottom);
        visibleBounds = rawBounds;

        if (NativeMethods.DwmGetWindowAttribute(
                hwnd,
                NativeConstants.DWMWA_EXTENDED_FRAME_BOUNDS,
                out RECT frameRect,
                Marshal.SizeOf<RECT>()) == NativeConstants.ERROR_SUCCESS)
        {
            var dwmBounds = WindowRect.FromEdges(frameRect.Left, frameRect.Top, frameRect.Right, frameRect.Bottom);
            if (!dwmBounds.IsEmpty)
            {
                visibleBounds = dwmBounds;
            }
        }

        return true;
    }

    /// <summary>
    /// Возвращает границы окна: сырые (GetWindowRect), DWM (DWMWA_EXTENDED_FRAME_BOUNDS),
    /// клиентскую область в экранных координатах и непрозрачные видимые границы (без 1 px контура Windows 10).
    /// </summary>
    public static bool TryGetOpaqueBounds(
        nint hwnd,
        out WindowRect rawBounds,
        out WindowRect dwmBounds,
        out WindowRect? clientScreenBounds,
        out WindowRect opaqueVisibleBounds)
    {
        if (!TryGetBounds(hwnd, out rawBounds, out dwmBounds))
        {
            clientScreenBounds = null;
            opaqueVisibleBounds = new WindowRect();
            return false;
        }

        clientScreenBounds = TryGetClientScreenBounds(hwnd);
        bool isMaximized = NativeMethods.IsZoomed(hwnd);
        long style = NativeMethods.GetWindowLongPtrW(hwnd, NativeConstants.GWL_STYLE).ToInt64();
        bool hasStandardCaptionFrame = !isMaximized &&
                                       (style & NativeConstants.WS_CAPTION) == NativeConstants.WS_CAPTION &&
                                       (style & NativeConstants.WS_THICKFRAME) == NativeConstants.WS_THICKFRAME;

        opaqueVisibleBounds = WindowRectMath.ResolveOpaqueVisibleBounds(
            rawBounds,
            dwmBounds,
            clientScreenBounds,
            hasStandardCaptionFrame,
            isWindows11: IsWindows11Os);
        return true;
    }

    public static WindowRect? TryGetClientScreenBounds(nint hwnd)
    {
        if (hwnd == nint.Zero || !NativeMethods.GetClientRect(hwnd, out RECT clientRect))
        {
            return null;
        }

        var topLeft = new POINT { X = clientRect.Left, Y = clientRect.Top };
        if (!NativeMethods.ClientToScreen(hwnd, ref topLeft))
        {
            return null;
        }

        int width = clientRect.Right - clientRect.Left;
        int height = clientRect.Bottom - clientRect.Top;
        if (width <= 0 || height <= 0)
        {
            return null;
        }

        return new WindowRect(topLeft.X, topLeft.Y, width, height);
    }

    public static WindowRect? TryGetCaptionButtonBounds(nint hwnd)
    {
        if (hwnd == nint.Zero)
        {
            return null;
        }

        if (NativeMethods.DwmGetWindowAttribute(
                hwnd,
                NativeConstants.DWMWA_CAPTION_BUTTON_BOUNDS,
                out RECT capRect,
                Marshal.SizeOf<RECT>()) != NativeConstants.ERROR_SUCCESS)
        {
            return null;
        }

        var bounds = WindowRect.FromEdges(capRect.Left, capRect.Top, capRect.Right, capRect.Bottom);
        return bounds.IsEmpty ? null : bounds;
    }

    public static string GetClassName(nint hwnd)
    {
        if (hwnd == nint.Zero)
        {
            return string.Empty;
        }

        char[] buffer = new char[256];
        int copied = NativeMethods.GetClassNameW(hwnd, buffer, buffer.Length);
        return copied > 0 ? new string(buffer, 0, copied) : string.Empty;
    }

    public static bool IsCloaked(nint hwnd)
    {
        return NativeMethods.DwmGetWindowAttribute(
                   hwnd,
                   NativeConstants.DWMWA_CLOAKED,
                   out int cloaked,
                   sizeof(int)) == NativeConstants.ERROR_SUCCESS &&
               cloaked != 0;
    }

    /// <summary>
    /// Получает путь исполняемого файла, имя процесса и признак запуска от имени администратора по PID.
    /// </summary>
    public static bool TryInspectProcess(
        uint pid,
        out string processPath,
        out string processName,
        out bool isElevated)
    {
        processPath = string.Empty;
        processName = string.Empty;
        isElevated = false;

        if (pid == 0)
        {
            return false;
        }

        using SafeKernelHandle hProcess = NativeMethods.OpenProcess(NativeConstants.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (hProcess.IsInvalid)
        {
            isElevated = Marshal.GetLastWin32Error() == NativeConstants.ERROR_ACCESS_DENIED;
            return false;
        }

        uint capacity = 1024;
        char[] buffer = new char[capacity];
        if (NativeMethods.QueryFullProcessImageNameW(hProcess, 0, buffer, ref capacity) && capacity > 0)
        {
            processPath = new string(buffer, 0, (int)capacity);
            processName = Path.GetFileNameWithoutExtension(processPath);
        }

        if (NativeMethods.OpenProcessToken(hProcess, NativeConstants.TOKEN_QUERY, out SafeKernelHandle hToken))
        {
            using (hToken)
            {
                if (NativeMethods.GetTokenInformation(
                        hToken,
                        NativeConstants.TokenElevation,
                        out TOKEN_ELEVATION elevation,
                        (uint)Marshal.SizeOf<TOKEN_ELEVATION>(),
                        out _))
                {
                    isElevated = elevation.TokenIsElevated != 0;
                }
            }
        }
        else if (Marshal.GetLastWin32Error() == NativeConstants.ERROR_ACCESS_DENIED)
        {
            isElevated = true;
        }

        return true;
    }

    public static (uint ProcessId, string ProcessName, bool IsElevated) GetProcessInfo(nint hwnd)
    {
        NativeMethods.GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == 0)
        {
            return (0, string.Empty, false);
        }

        TryInspectProcess(pid, out _, out string processName, out bool isElevated);
        return (pid, processName, isElevated);
    }

    public static bool IsNotificationStateBlocking()
    {
        if (NativeMethods.SHQueryUserNotificationState(out QUERY_USER_NOTIFICATION_STATE state) != NativeConstants.ERROR_SUCCESS)
        {
            return false;
        }

        return state is QUERY_USER_NOTIFICATION_STATE.QUNS_BUSY
            or QUERY_USER_NOTIFICATION_STATE.QUNS_RUNNING_D3D_FULL_SCREEN
            or QUERY_USER_NOTIFICATION_STATE.QUNS_PRESENTATION_MODE;
    }

    /// <summary>
    /// Запрашивает WM_NCHITTEST в указанной экранной точке (таймаут по умолчанию 30 мс).
    /// Возвращает int.MinValue при ошибке, зависании или таймауте.
    /// </summary>
    public static int QueryHitTest(nint hwnd, int screenX, int screenY, uint timeoutMs = 30)
    {
        if (hwnd == nint.Zero || NativeMethods.IsHungAppWindow(hwnd))
        {
            return int.MinValue;
        }

        nint lParam = TitleButtonPositioner.PackHitTestLParam(screenX, screenY);
        nint ok = NativeMethods.SendMessageTimeoutW(
            hwnd,
            NativeConstants.WM_NCHITTEST,
            nint.Zero,
            lParam,
            NativeConstants.SMTO_ABORTIFHUNG,
            timeoutMs,
            out nint hitResult);

        return ok == nint.Zero ? int.MinValue : hitResult.ToInt32();
    }

    public static bool IsResizeHitCode(int hitCode)
    {
        return hitCode >= NativeConstants.HTLEFT && hitCode <= NativeConstants.HTBOTTOMRIGHT;
    }

    private static bool CheckCurrentProcessElevated()
    {
        uint pid = (uint)Environment.ProcessId;
        using SafeKernelHandle hProcess = NativeMethods.OpenProcess(NativeConstants.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (hProcess.IsInvalid)
        {
            return false;
        }

        if (!NativeMethods.OpenProcessToken(hProcess, NativeConstants.TOKEN_QUERY, out SafeKernelHandle hToken))
        {
            return false;
        }

        using (hToken)
        {
            if (NativeMethods.GetTokenInformation(
                    hToken,
                    NativeConstants.TokenElevation,
                    out TOKEN_ELEVATION elevation,
                    (uint)Marshal.SizeOf<TOKEN_ELEVATION>(),
                    out _))
            {
                return elevation.TokenIsElevated != 0;
            }
        }

        return false;
    }
}
