using DeskCast.Core.Models;

namespace DeskCast.Core.Services.Interfaces;

/// <summary>
/// Контракт оверлея подсветки зон привязки Smart Snap.
/// </summary>
public interface ISnapOverlayView
{
    nint Handle { get; }

    void ShowEdgePreview(
        MonitorInfo monitor,
        SnapZoneDefinition zone,
        string accentColorHex = AppSettings.AutoGridColorValue,
        double fillOpacity = 0.35);

    void ShowShiftGrid(
        MonitorInfo monitor,
        IReadOnlyList<SnapGridTile> tiles,
        SnapGridTile? hoveredTile,
        string accentColorHex = AppSettings.AutoGridColorValue,
        double fillOpacity = 0.35,
        string modifierKeyLabel = "Shift");

    void HideOverlay();
    void ForceClose();
}

/// <summary>
/// Контракт неактивируемой кнопки переноса активного окна на другой монитор.
/// </summary>
public interface ITitleButtonView
{
    nint Handle { get; }

    event Action? TransferRequested;
    event Action? ExcludeCurrentProcessRequested;

    void PositionOverTarget(WindowRect rectPx, nint targetHwnd, string processName, bool isLightBackground = false);
    void HideButton();
    void ForceClose();
}
