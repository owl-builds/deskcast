using System.Runtime.InteropServices;
using DeskCast.Core.Models;
using DeskCast.Core.Services;

namespace DeskCast.Core.Native;

/// <summary>
/// Изолированный Win32-хелпер для оверлейных окон, безопасной активации и пакетного Z-order.
/// </summary>
internal static class NativeWindowOverlayHelper
{
    private const uint MenuModeFlags =
        NativeConstants.GUI_INMENUMODE |
        NativeConstants.GUI_SYSTEMMENUMODE |
        NativeConstants.GUI_POPUPMENUMODE;

    /// <summary>
    /// Применяет стили click-through topmost-оверлея (Smart Snap).
    /// </summary>
    public static void ApplyClickThroughTopmostStyle(nint hwnd)
    {
        if (hwnd == nint.Zero)
        {
            return;
        }

        long exStyle = NativeMethods.GetWindowLongPtrW(hwnd, NativeConstants.GWL_EXSTYLE).ToInt64();
        exStyle |= NativeConstants.WS_EX_NOACTIVATE
                 | NativeConstants.WS_EX_TRANSPARENT
                 | NativeConstants.WS_EX_TOOLWINDOW
                 | NativeConstants.WS_EX_TOPMOST;
        NativeMethods.SetWindowLongPtrW(hwnd, NativeConstants.GWL_EXSTYLE, (nint)exStyle);
    }

    /// <summary>
    /// Применяет стили неактивируемого tool-оверлея для кнопки переноса окна.
    /// </summary>
    public static void ApplyNoActivateStyle(nint hwnd)
    {
        if (hwnd == nint.Zero)
        {
            return;
        }

        long exStyle = NativeMethods.GetWindowLongPtrW(hwnd, NativeConstants.GWL_EXSTYLE).ToInt64();
        exStyle |= NativeConstants.WS_EX_NOACTIVATE | NativeConstants.WS_EX_TOOLWINDOW;
        NativeMethods.SetWindowLongPtrW(hwnd, NativeConstants.GWL_EXSTYLE, (nint)exStyle);
    }

    /// <summary>
    /// Размещает click-through оверлей поверх границ указанного монитора.
    /// </summary>
    public static void PositionTopmostOverlay(nint hwnd, WindowRect bounds)
    {
        if (hwnd == nint.Zero || bounds.IsEmpty)
        {
            return;
        }

        NativeMethods.SetWindowPos(
            hwnd,
            NativeConstants.HWND_TOPMOST,
            bounds.Left,
            bounds.Top,
            bounds.Width,
            bounds.Height,
            NativeConstants.SWP_NOACTIVATE | NativeConstants.SWP_SHOWWINDOW);
    }

    /// <summary>
    /// Центрирует окно на мониторе, на котором находится курсор мыши, с учётом DPI этого монитора.
    /// </summary>
    public static void PositionOnCursorMonitor(nint hwnd, double logicalWidth, double logicalHeight)
    {
        if (hwnd == nint.Zero || !NativeMethods.GetCursorPos(out POINT cursor))
        {
            return;
        }

        nint hMonitor = NativeMethods.MonitorFromPoint(cursor, NativeConstants.MONITOR_DEFAULTTONEAREST);
        if (hMonitor == nint.Zero)
        {
            return;
        }

        var mi = new MONITORINFOEXW
        {
            cbSize = (uint)Marshal.SizeOf<MONITORINFOEXW>(),
            szDevice = string.Empty
        };

        if (!NativeMethods.GetMonitorInfoW(hMonitor, ref mi))
        {
            return;
        }

        uint dpiX = 96;
        if (NativeMethods.GetDpiForMonitor(hMonitor, NativeConstants.MDT_EFFECTIVE_DPI, out uint x, out _) == 0 && x > 0)
        {
            dpiX = x;
        }

        double scale = dpiX / 96.0;
        RECT work = mi.rcWork.Width > 0 && mi.rcWork.Height > 0 ? mi.rcWork : mi.rcMonitor;

        int maxW = Math.Max(320, work.Width - 32);
        int maxH = Math.Max(220, work.Height - 32);
        int physW = Math.Min((int)Math.Round(logicalWidth * scale), maxW);
        int physH = Math.Min((int)Math.Round(logicalHeight * scale), maxH);

        int xPos = work.Left + (work.Width - physW) / 2;
        int yPos = work.Top + (work.Height - physH) / 2;

        NativeMethods.SetWindowPos(
            hwnd,
            NativeConstants.HWND_TOPMOST,
            xPos,
            yPos,
            physW,
            physH,
            NativeConstants.SWP_SHOWWINDOW);
    }

    /// <summary>
    /// Безопасно выводит окно на передний план без сцепления очередей ввода (AttachThreadInput).
    /// </summary>
    public static void SafeBringToFront(nint hwnd, bool bringToTop = true)
    {
        if (hwnd == nint.Zero || !NativeMethods.IsWindow(hwnd))
        {
            return;
        }

        NativeMethods.AllowSetForegroundWindow(NativeConstants.ASFW_ANY);
        if (bringToTop)
        {
            NativeMethods.BringWindowToTop(hwnd);
        }

        NativeMethods.SetForegroundWindow(hwnd);
    }

    /// <summary>
    /// Проверяет, активно ли системное или контекстное меню в GUI-потоке целевого окна.
    /// </summary>
    public static bool IsMenuActiveForWindow(nint targetHwnd)
    {
        if (targetHwnd == nint.Zero)
        {
            return false;
        }

        uint threadId = NativeMethods.GetWindowThreadProcessId(targetHwnd, out _);
        if (threadId == 0)
        {
            return false;
        }

        var gui = new GUITHREADINFO
        {
            cbSize = (uint)Marshal.SizeOf<GUITHREADINFO>()
        };

        if (!NativeMethods.GetGUIThreadInfo(threadId, ref gui))
        {
            return false;
        }

        return (gui.flags & MenuModeFlags) != 0 || gui.hwndMenuOwner != nint.Zero;
    }

    /// <summary>
    /// Размещает кнопку переноса строго поверх активного целевого окна (без мигающего переключения TOPMOST -> NOTOPMOST).
    /// Возвращает false, если целевое окно недоступно, невидимо, не является окном переднего плана или в нём открыто системное меню.
    /// </summary>
    public static bool TryPositionTitleButtonOverTarget(nint buttonHwnd, nint targetHwnd, WindowRect rectPx)
    {
        if (buttonHwnd == nint.Zero ||
            targetHwnd == nint.Zero ||
            !NativeMethods.IsWindow(targetHwnd) ||
            !NativeMethods.IsWindowVisible(targetHwnd) ||
            IsMenuActiveForWindow(targetHwnd))
        {
            return false;
        }

        nint fg = NativeMethods.GetForegroundWindow();
        nint fgRoot = fg != nint.Zero ? NativeMethods.GetAncestor(fg, NativeConstants.GA_ROOT) : nint.Zero;
        if (fgRoot == nint.Zero)
        {
            fgRoot = fg;
        }

        if (fgRoot != targetHwnd)
        {
            return false;
        }

        bool targetIsTopmost = IsTopmostWindow(targetHwnd);
        const uint flags = NativeConstants.SWP_NOACTIVATE |
                           NativeConstants.SWP_NOOWNERZORDER |
                           NativeConstants.SWP_SHOWWINDOW;

        nint insertAfter = NativeConstants.HWND_TOPMOST;
        if (targetIsTopmost)
        {
            nint prevVisibleTopmost = FindPreviousVisibleWindowInSameLayer(buttonHwnd, targetHwnd, expectTopmost: true);
            if (prevVisibleTopmost != nint.Zero)
            {
                insertAfter = prevVisibleTopmost;
            }
        }

        NativeMethods.SetWindowPos(
            buttonHwnd,
            insertAfter,
            rectPx.Left,
            rectPx.Top,
            rectPx.Width,
            rectPx.Height,
            flags);

        if (IsWindowAbove(targetHwnd, buttonHwnd))
        {
            NativeMethods.SetWindowPos(
                buttonHwnd,
                NativeConstants.HWND_TOPMOST,
                rectPx.Left,
                rectPx.Top,
                rectPx.Width,
                rectPx.Height,
                flags);
        }

        return true;
    }

    /// <summary>
    /// Применяет порядок Z-order пакетно через BeginDeferWindowPos / DeferWindowPos / EndDeferWindowPos
    /// с автоматическим fallback на поштучный SetWindowPos при отказе Win32.
    /// </summary>
    public static void ApplyDeferredZOrder(IReadOnlyList<nint> orderedTopToBottom, nint anchorTopHwnd = 0)
    {
        if (orderedTopToBottom.Count == 0)
        {
            return;
        }

        const uint flags = NativeConstants.SWP_NOMOVE | NativeConstants.SWP_NOSIZE | NativeConstants.SWP_NOACTIVATE;
        bool hasValidAnchor = anchorTopHwnd != nint.Zero && NativeMethods.IsWindow(anchorTopHwnd);

        if (!hasValidAnchor)
        {
            SafeBringToFront(orderedTopToBottom[0], bringToTop: true);
        }

        nint hdwp = NativeMethods.BeginDeferWindowPos(orderedTopToBottom.Count);
        if (hdwp != nint.Zero)
        {
            bool deferredOk = true;
            for (int i = 0; i < orderedTopToBottom.Count; i++)
            {
                nint insertAfter = i == 0
                    ? (hasValidAnchor ? anchorTopHwnd : NativeConstants.HWND_TOP)
                    : orderedTopToBottom[i - 1];

                hdwp = NativeMethods.DeferWindowPos(
                    hdwp,
                    orderedTopToBottom[i],
                    insertAfter,
                    0,
                    0,
                    0,
                    0,
                    flags);

                if (hdwp == nint.Zero)
                {
                    deferredOk = false;
                    break;
                }
            }

            if (deferredOk && NativeMethods.EndDeferWindowPos(hdwp))
            {
                return;
            }
        }

        // Fallback: поштучный SetWindowPos при отказе BeginDeferWindowPos / DeferWindowPos / EndDeferWindowPos.
        nint firstInsertAfter = hasValidAnchor ? anchorTopHwnd : NativeConstants.HWND_TOP;
        NativeMethods.SetWindowPos(orderedTopToBottom[0], firstInsertAfter, 0, 0, 0, 0, flags);
        for (int i = 1; i < orderedTopToBottom.Count; i++)
        {
            NativeMethods.SetWindowPos(orderedTopToBottom[i], orderedTopToBottom[i - 1], 0, 0, 0, 0, flags);
        }
    }

    private static nint FindPreviousVisibleWindowInSameLayer(nint selfHwnd, nint targetHwnd, bool expectTopmost)
    {
        nint cur = targetHwnd;
        for (int i = 0; i < 64; i++)
        {
            cur = NativeMethods.GetWindow(cur, NativeConstants.GW_HWNDPREV);
            if (cur == nint.Zero)
            {
                return nint.Zero;
            }

            if (cur == selfHwnd ||
                !NativeMethods.IsWindowVisible(cur) ||
                WindowInspector.IsCloaked(cur))
            {
                continue;
            }

            if (!NativeMethods.GetWindowRect(cur, out RECT rc) || rc.Width <= 0 || rc.Height <= 0)
            {
                continue;
            }

            if (IsTopmostWindow(cur) == expectTopmost)
            {
                return cur;
            }
        }

        return nint.Zero;
    }

    private static bool IsTopmostWindow(nint hwnd)
    {
        long exStyle = NativeMethods.GetWindowLongPtrW(hwnd, NativeConstants.GWL_EXSTYLE).ToInt64();
        return (exStyle & NativeConstants.WS_EX_TOPMOST) != 0;
    }

    private static bool IsWindowAbove(nint candidateAbove, nint candidateBelow)
    {
        nint cur = candidateBelow;
        for (int i = 0; i < 512; i++)
        {
            cur = NativeMethods.GetWindow(cur, NativeConstants.GW_HWNDPREV);
            if (cur == nint.Zero)
            {
                return false;
            }

            if (cur == candidateAbove)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Замеряет относительную яркость (0.0..1.0) пикселя экрана через BitBlt 1x1 и 32-bit DIBSection.
    /// </summary>
    public static bool TrySampleTitleBarLuminance(int screenX, int screenY, out double relativeLuminance)
    {
        relativeLuminance = 0.0;
        nint screenDc = nint.Zero;
        nint memDc = nint.Zero;
        nint hBitmap = nint.Zero;
        nint oldBitmap = nint.Zero;

        try
        {
            screenDc = NativeMethods.GetDC(nint.Zero);
            if (screenDc == nint.Zero)
            {
                return false;
            }

            memDc = NativeMethods.CreateCompatibleDC(screenDc);
            if (memDc == nint.Zero)
            {
                return false;
            }

            var bmi = new BITMAPINFO
            {
                bmiHeader = new BITMAPINFOHEADER
                {
                    biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                    biWidth = 1,
                    biHeight = -1,
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = NativeConstants.BI_RGB
                }
            };

            hBitmap = NativeMethods.CreateDIBSection(
                memDc,
                ref bmi,
                NativeConstants.DIB_RGB_COLORS,
                out nint bitsPtr,
                nint.Zero,
                0);

            if (hBitmap == nint.Zero || bitsPtr == nint.Zero)
            {
                return false;
            }

            oldBitmap = NativeMethods.SelectObject(memDc, hBitmap);
            if (oldBitmap == nint.Zero)
            {
                return false;
            }

            if (!NativeMethods.BitBlt(memDc, 0, 0, 1, 1, screenDc, screenX, screenY, NativeConstants.SRCCOPY))
            {
                return false;
            }

            int bgra = Marshal.ReadInt32(bitsPtr);
            byte r = (byte)((bgra >> 16) & 0xFF);
            byte g = (byte)((bgra >> 8) & 0xFF);
            byte b = (byte)(bgra & 0xFF);

            relativeLuminance = (0.2126 * r + 0.7152 * g + 0.0722 * b) / 255.0;
            return true;
        }
        finally
        {
            if (memDc != nint.Zero && oldBitmap != nint.Zero)
            {
                NativeMethods.SelectObject(memDc, oldBitmap);
            }

            if (hBitmap != nint.Zero)
            {
                NativeMethods.DeleteObject(hBitmap);
            }

            if (memDc != nint.Zero)
            {
                NativeMethods.DeleteDC(memDc);
            }

            if (screenDc != nint.Zero)
            {
                NativeMethods.ReleaseDC(nint.Zero, screenDc);
            }
        }
    }
}
