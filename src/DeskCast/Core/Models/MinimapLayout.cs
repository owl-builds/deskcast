namespace DeskCast.Core.Models;

/// <summary>
/// Спроецированный прямоугольник монитора и его рабочей области на холсте миникарты.
/// </summary>
public sealed record MinimapMonitorRect(
    string DeviceId,
    string DeviceName,
    string Label,
    double X,
    double Y,
    double Width,
    double Height,
    double WorkX,
    double WorkY,
    double WorkWidth,
    double WorkHeight,
    bool IsPrimary,
    MonitorOrientation Orientation,
    double LabelY = 0,
    double LabelHeight = 0);

/// <summary>
/// Спроецированный прямоугольник окна на холсте миникарты.
/// </summary>
public sealed record MinimapWindowRect(
    Guid WindowId,
    string ProcessName,
    string Title,
    string DisplaySubtitle,
    string MonitorLabel,
    string BoundsLabel,
    string ProcessPath,
    string? AppUserModelId,
    double X,
    double Y,
    double Width,
    double Height,
    bool IsEnabled,
    bool IsMaximized,
    int ZIndex);

/// <summary>
/// Результат расчёта проекции мониторов и окон для миникарты.
/// </summary>
public sealed record MinimapLayout(
    double CanvasWidth,
    double CanvasHeight,
    double Scale,
    IReadOnlyList<MinimapMonitorRect> Monitors,
    IReadOnlyList<MinimapWindowRect> Windows)
{
    public static MinimapLayout Empty { get; } = new(0, 0, 1.0, [], []);
}
