using DeskCast.Core.Models;

namespace DeskCast.Core.Services.Interfaces;

public interface IWindowEnumerator
{
    IReadOnlyList<OpenWindowInfo> GetOpenWindows(bool includeMinimized = false);
    Preset CapturePreset(string name);
}
