using DeskCast.Core.Models;

namespace DeskCast.Core.Services.Interfaces;

public interface IWindowManipulator
{
    Task<WindowMoveStatus> MoveWindowAsync(
        nint hwnd,
        WindowRect targetVisibleBounds,
        MonitorInfo targetMonitor,
        SavedWindowState targetState,
        CancellationToken cancellationToken = default);

    WindowMoveStatus MinimizeWindow(nint hwnd);

    WindowMoveStatus CloseWindow(nint hwnd);

    void ApplyZOrder(IReadOnlyList<nint> orderedTopToBottom, nint anchorTopHwnd = 0);
}
