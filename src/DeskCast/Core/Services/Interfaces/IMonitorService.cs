using DeskCast.Core.Models;

namespace DeskCast.Core.Services.Interfaces;

public interface IMonitorService
{
    IReadOnlyList<MonitorInfo> GetMonitors();
    WindowRect GetVirtualScreenBounds();
    MonitorInfo? GetMonitorForWindow(nint hwnd);
    MonitorInfo? GetMonitorAtPoint(int x, int y);
    void InvalidateCache();
}
