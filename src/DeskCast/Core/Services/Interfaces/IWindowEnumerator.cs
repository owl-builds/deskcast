using DeskCast.Core.Models;

namespace DeskCast.Core.Services.Interfaces;

public interface IWindowEnumerator
{
    IReadOnlyList<OpenWindowInfo> GetOpenWindows(bool includeMinimized = false);

    IReadOnlyList<OpenWindowInfo> GetOpenWindows(bool includeMinimized, bool resolveExplorerPaths) =>
        GetOpenWindows(includeMinimized);

    Preset CapturePreset(string name);
}
