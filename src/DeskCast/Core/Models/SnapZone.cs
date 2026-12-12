namespace DeskCast.Core.Models;

/// <summary>
/// Типы зон привязки окна к экрану.
/// </summary>
public enum SnapZoneKind
{
    FullWorkArea,
    TopHalf,
    BottomHalf,
    TopThird,
    MiddleThird,
    BottomThird,
    LeftHalf,
    RightHalf,
    TopLeftQuarter,
    TopRightQuarter,
    BottomLeftQuarter,
    BottomRightQuarter
}

/// <summary>
/// Клавиша-модификатор для показа сетки зон при перетаскивании окна.
/// </summary>
public enum SnapGridModifierKey
{
    Shift,
    Control,
    Alt
}

/// <summary>
/// Описание зоны привязки окна на конкретном мониторе.
/// </summary>
public sealed record SnapZoneDefinition(SnapZoneKind Kind, string DisplayName, WindowRect Bounds);

/// <summary>
/// Плитка в сетке выбора зоны при удержании клавиши показа сетки.
/// </summary>
public sealed record SnapGridTile(SnapZoneDefinition TargetZone, WindowRect TileBounds);

/// <summary>
/// Настройки видимости групп зон в сетке привязки при перетаскивании.
/// </summary>
public sealed record SnapGridOptions(
    bool ShowFullScreen = true,
    bool ShowHalves = true,
    bool ShowQuarters = true,
    bool ShowThirds = true);
