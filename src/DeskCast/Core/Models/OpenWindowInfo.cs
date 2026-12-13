namespace DeskCast.Core.Models;

/// <summary>
/// Актуальная информация о живом окне в системе.
/// </summary>
public sealed class OpenWindowInfo
{
    public nint Hwnd { get; init; }
    public uint ProcessId { get; init; }
    public string ProcessName { get; init; } = string.Empty;
    public string ProcessPath { get; init; } = string.Empty;
    public string? AppUserModelId { get; init; }
    public string? ExplorerPath { get; init; }
    public string? ProcessProfile { get; init; }
    public string ClassName { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public bool IsMaximized { get; init; }
    public bool IsMinimized { get; init; }
    public bool IsElevated { get; init; }
    public WindowRect VisibleBounds { get; init; } = new();
    public WindowRect RawBounds { get; init; } = new();
    public string MonitorDeviceId { get; init; } = string.Empty;
    public string MonitorDeviceName { get; init; } = string.Empty;
    public MonitorOrientation MonitorOrientation { get; init; }
    public int MonitorWidth { get; init; }
    public int MonitorHeight { get; init; }
    public WindowRect? MonitorWorkArea { get; init; }
    public int MatchOrder { get; init; }
    public int ZOrder { get; init; }
    public bool IsPrivateWindow { get; init; }
}
