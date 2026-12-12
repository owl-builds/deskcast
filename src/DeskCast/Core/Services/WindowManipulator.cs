using System.Runtime.InteropServices;
using DeskCast.Core.Models;
using DeskCast.Core.Native;
using DeskCast.Core.Services.Interfaces;

namespace DeskCast.Core.Services;

/// <summary>
/// Позиционирование окон с компенсацией DWM-рамок и двухпроходным DPI-переносом.
/// </summary>
public sealed class WindowManipulator : IWindowManipulator
{
    private readonly IMonitorService _monitorService;
    private readonly IAppLogger _logger;

    public WindowManipulator(IMonitorService monitorService, IAppLogger logger)
    {
        _monitorService = monitorService;
        _logger = logger;
    }

    public async Task<WindowMoveStatus> MoveWindowAsync(
        nint hwnd,
        WindowRect targetVisibleBounds,
        MonitorInfo targetMonitor,
        SavedWindowState targetState,
        CancellationToken cancellationToken = default)
    {
        if (hwnd == nint.Zero || !NativeMethods.IsWindow(hwnd))
        {
            return WindowMoveStatus.InvalidWindow;
        }

        if (NativeMethods.IsHungAppWindow(hwnd))
        {
            _logger.Warn($"Окно 0x{hwnd:X} не отвечает (IsHungAppWindow), перемещение пропущено.");
            return WindowMoveStatus.Hung;
        }

        MonitorInfo? sourceMonitor = _monitorService.GetMonitorForWindow(hwnd);
        bool dpiDiffers = sourceMonitor is not null &&
                          Math.Abs(sourceMonitor.ScaleFactor - targetMonitor.ScaleFactor) > 0.01;

        if (NativeMethods.IsIconic(hwnd))
        {
            NativeMethods.ShowWindow(hwnd, NativeConstants.SW_RESTORE);
            for (int attempt = 0; attempt < 10; attempt++)
            {
                if (!NativeMethods.IsIconic(hwnd))
                {
                    break;
                }

                await Task.Delay(15, cancellationToken).ConfigureAwait(false);
            }

            // Даём DWM время завершить анимацию разворачивания перед замером границ.
            await Task.Delay(30, cancellationToken).ConfigureAwait(false);
        }

        if (NativeMethods.IsZoomed(hwnd))
        {
            NativeMethods.ShowWindow(hwnd, NativeConstants.SW_RESTORE);
            for (int attempt = 0; attempt < 10; attempt++)
            {
                if (!NativeMethods.IsZoomed(hwnd))
                {
                    break;
                }

                await Task.Delay(15, cancellationToken).ConfigureAwait(false);
            }
        }

        WindowRect compensated = ComputeCompensatedRect(hwnd, targetVisibleBounds);
        uint flags = NativeConstants.SWP_NOZORDER | NativeConstants.SWP_NOACTIVATE;

        if (!NativeMethods.SetWindowPos(hwnd, nint.Zero, compensated.Left, compensated.Top, compensated.Width, compensated.Height, flags))
        {
            int err = Marshal.GetLastWin32Error();
            if (err == NativeConstants.ERROR_ACCESS_DENIED)
            {
                _logger.Warn($"Отказано в доступе (UIPI) при перемещении окна 0x{hwnd:X}.");
                return WindowMoveStatus.AccessDenied;
            }

            _logger.Warn($"SetWindowPos вернул false (Win32 error {err}) для окна 0x{hwnd:X}.");
            return WindowMoveStatus.Failed;
        }

        // Второй проход после пересчёта DPI-контекста на целевом мониторе.
        if (dpiDiffers)
        {
            await Task.Delay(45, cancellationToken).ConfigureAwait(false);
            if (!NativeMethods.IsWindow(hwnd))
            {
                return WindowMoveStatus.InvalidWindow;
            }

            WindowRect secondPass = ComputeCompensatedRect(hwnd, targetVisibleBounds);
            NativeMethods.SetWindowPos(hwnd, nint.Zero, secondPass.Left, secondPass.Top, secondPass.Width, secondPass.Height, flags);
        }

        if (targetState == SavedWindowState.Normal)
        {
            await ApplyPostMoveDwmCorrectionAsync(hwnd, targetVisibleBounds, flags, cancellationToken).ConfigureAwait(false);
        }

        if (targetState == SavedWindowState.Maximized)
        {
            NativeMethods.ShowWindow(hwnd, NativeConstants.SW_MAXIMIZE);
        }

        return WindowMoveStatus.Success;
    }

    public WindowMoveStatus MinimizeWindow(nint hwnd)
    {
        if (hwnd == nint.Zero || !NativeMethods.IsWindow(hwnd))
        {
            return WindowMoveStatus.InvalidWindow;
        }

        if (NativeMethods.IsHungAppWindow(hwnd))
        {
            _logger.Warn($"Окно 0x{hwnd:X} не отвечает (IsHungAppWindow), сворачивание пропущено.");
            return WindowMoveStatus.Hung;
        }

        if (NativeMethods.IsIconic(hwnd))
        {
            return WindowMoveStatus.Success;
        }

        NativeMethods.ShowWindow(hwnd, NativeConstants.SW_MINIMIZE);
        return WindowMoveStatus.Success;
    }

    public WindowMoveStatus CloseWindow(nint hwnd)
    {
        if (hwnd == nint.Zero || !NativeMethods.IsWindow(hwnd))
        {
            return WindowMoveStatus.InvalidWindow;
        }

        if (NativeMethods.IsHungAppWindow(hwnd))
        {
            _logger.Warn($"Окно 0x{hwnd:X} не отвечает (IsHungAppWindow), закрытие пропущено.");
            return WindowMoveStatus.Hung;
        }

        if (!NativeMethods.PostMessageW(hwnd, NativeConstants.WM_CLOSE, nint.Zero, nint.Zero))
        {
            int err = Marshal.GetLastWin32Error();
            if (err == NativeConstants.ERROR_ACCESS_DENIED)
            {
                _logger.Warn($"Отказано в доступе (UIPI) при отправке WM_CLOSE окну 0x{hwnd:X}.");
                return WindowMoveStatus.AccessDenied;
            }

            _logger.Warn($"PostMessageW(WM_CLOSE) вернул false (Win32 error {err}) для окна 0x{hwnd:X}.");
            return WindowMoveStatus.Failed;
        }

        return WindowMoveStatus.Success;
    }

    public void ApplyZOrder(IReadOnlyList<nint> orderedTopToBottom, nint anchorTopHwnd = 0)
    {
        var valid = new List<nint>(orderedTopToBottom.Count);
        var seen = new HashSet<nint>();

        foreach (nint hwnd in orderedTopToBottom)
        {
            if (hwnd == nint.Zero ||
                !seen.Add(hwnd) ||
                !NativeMethods.IsWindow(hwnd) ||
                NativeMethods.IsIconic(hwnd) ||
                NativeMethods.IsHungAppWindow(hwnd))
            {
                continue;
            }

            valid.Add(hwnd);
        }

        if (valid.Count == 0)
        {
            return;
        }

        _logger.Info($"Применение Z-order (ожидается сверху вниз, anchor=0x{anchorTopHwnd:X}): {FormatHandleList(valid)}");

        const uint flags = NativeConstants.SWP_NOMOVE | NativeConstants.SWP_NOSIZE | NativeConstants.SWP_NOACTIVATE;

        if (anchorTopHwnd != nint.Zero && NativeMethods.IsWindow(anchorTopHwnd))
        {
            NativeMethods.SetWindowPos(valid[0], anchorTopHwnd, 0, 0, 0, 0, flags);
        }
        else
        {
            NativeMethods.BringWindowToTop(valid[0]);
            NativeMethods.SetWindowPos(valid[0], NativeConstants.HWND_TOP, 0, 0, 0, 0, flags);
            TrySetForeground(valid[0]);
        }

        for (int i = 1; i < valid.Count; i++)
        {
            NativeMethods.SetWindowPos(valid[i], valid[i - 1], 0, 0, 0, 0, flags);
        }

        List<nint> actualOrder = CaptureActualZOrder(seen);
        _logger.Info($"Фактический Z-order после применения: {FormatHandleList(actualOrder)}");
    }

    private static void TrySetForeground(nint hwnd)
    {
        nint fgHwnd = NativeMethods.GetForegroundWindow();
        uint fgThread = fgHwnd != nint.Zero ? NativeMethods.GetWindowThreadProcessId(fgHwnd, out _) : 0;
        uint currentThread = NativeMethods.GetCurrentThreadId();
        bool attached = false;

        try
        {
            if (fgThread != 0 && fgThread != currentThread)
            {
                attached = NativeMethods.AttachThreadInput(fgThread, currentThread, true);
            }

            NativeMethods.SetForegroundWindow(hwnd);
        }
        finally
        {
            if (attached)
            {
                NativeMethods.AttachThreadInput(fgThread, currentThread, false);
            }
        }
    }

    private static List<nint> CaptureActualZOrder(HashSet<nint> trackedHandles)
    {
        var actual = new List<nint>(trackedHandles.Count);
        NativeMethods.EnumWindows((hwnd, _) =>
        {
            if (trackedHandles.Contains(hwnd))
            {
                actual.Add(hwnd);
            }

            return true;
        }, nint.Zero);
        return actual;
    }

    private static string FormatHandleList(IReadOnlyList<nint> handles)
    {
        if (handles.Count == 0)
        {
            return "<пусто>";
        }

        var parts = new List<string>(handles.Count);
        foreach (nint hwnd in handles)
        {
            int len = NativeMethods.GetWindowTextLengthW(hwnd);
            string title = string.Empty;
            if (len > 0)
            {
                char[] buf = new char[len + 2];
                int copied = NativeMethods.GetWindowTextW(hwnd, buf, buf.Length);
                if (copied > 0)
                {
                    title = new string(buf, 0, copied);
                }
            }

            if (title.Length > 32)
            {
                title = title[..32] + "...";
            }

            parts.Add($"[0x{hwnd:X} \"{title}\"]");
        }

        return string.Join(" -> ", parts);
    }

    private async Task ApplyPostMoveDwmCorrectionAsync(
        nint hwnd,
        WindowRect targetVisibleBounds,
        uint flags,
        CancellationToken cancellationToken)
    {
        // Даём DWM и целевому окну короткое время завершить перерисовку после SetWindowPos.
        await Task.Delay(15, cancellationToken).ConfigureAwait(false);

        for (int pass = 0; pass < 2; pass++)
        {
            if (!WindowInspector.TryGetOpaqueBounds(hwnd, out WindowRect actualRaw, out _, out _, out WindowRect actualVisible))
            {
                return;
            }

            if (!WindowRectMath.TryCalculateCorrectionBounds(targetVisibleBounds, actualRaw, actualVisible, out WindowRect correctedRaw))
            {
                return;
            }

            NativeMethods.SetWindowPos(
                hwnd,
                nint.Zero,
                correctedRaw.Left,
                correctedRaw.Top,
                correctedRaw.Width,
                correctedRaw.Height,
                flags);

            await Task.Delay(10, cancellationToken).ConfigureAwait(false);
        }

        // Отдельная доводка позиции Left/Top, если окно округляет Width/Height (например, conhost.exe).
        if (WindowInspector.TryGetOpaqueBounds(hwnd, out WindowRect finalRaw, out _, out _, out WindowRect finalVisible) &&
            WindowRectMath.TryCalculatePositionCorrectionBounds(targetVisibleBounds, finalRaw, finalVisible, out WindowRect posCorrected))
        {
            NativeMethods.SetWindowPos(
                hwnd,
                nint.Zero,
                posCorrected.Left,
                posCorrected.Top,
                0,
                0,
                flags | NativeConstants.SWP_NOSIZE);
        }

        if (WindowInspector.TryGetOpaqueBounds(hwnd, out WindowRect postRaw, out WindowRect postDwm, out WindowRect? postCli, out WindowRect postOpaque) &&
            (postOpaque.Left != targetVisibleBounds.Left ||
             postOpaque.Top != targetVisibleBounds.Top ||
             postOpaque.Right != targetVisibleBounds.Right ||
             postOpaque.Bottom != targetVisibleBounds.Bottom))
        {
            string cliStr = postCli is null
                ? "null"
                : $"[{postCli.Left},{postCli.Top},{postCli.Right},{postCli.Bottom}]";
            _logger.Debug(
                $"Остаточное расхождение DWM для окна 0x{hwnd:X}: target=[{targetVisibleBounds.Left},{targetVisibleBounds.Top},{targetVisibleBounds.Right},{targetVisibleBounds.Bottom}], " +
                $"raw=[{postRaw.Left},{postRaw.Top},{postRaw.Right},{postRaw.Bottom}], " +
                $"dwm=[{postDwm.Left},{postDwm.Top},{postDwm.Right},{postDwm.Bottom}], " +
                $"cli={cliStr}, opaque=[{postOpaque.Left},{postOpaque.Top},{postOpaque.Right},{postOpaque.Bottom}].");
        }
    }

    private static WindowRect ComputeCompensatedRect(nint hwnd, WindowRect targetVisibleBounds)
    {
        if (!WindowInspector.TryGetOpaqueBounds(hwnd, out WindowRect raw, out _, out _, out WindowRect visible))
        {
            return targetVisibleBounds;
        }

        return WindowRectMath.CalculateCompensatedBounds(targetVisibleBounds, raw, visible);
    }
}
