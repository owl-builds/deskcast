namespace DeskCast.Core.Models;

/// <summary>
/// Ориентация монитора.
/// </summary>
public enum MonitorOrientation
{
    Landscape,
    Portrait
}

/// <summary>
/// Описание подключённого монитора и его параметров DPI.
/// </summary>
public sealed class MonitorInfo
{
    /// <summary>
    /// Стабильный аппаратный идентификатор монитора (через EnumDisplayDevicesW).
    /// </summary>
    public string DeviceId { get; set; } = string.Empty;

    /// <summary>
    /// Системное имя монитора (например, \\.\DISPLAY1).
    /// </summary>
    public string DeviceName { get; set; } = string.Empty;

    /// <summary>
    /// Понятное имя модели монитора.
    /// </summary>
    public string FriendlyName { get; set; } = string.Empty;

    /// <summary>
    /// Полная область монитора в физических пикселях.
    /// </summary>
    public WindowRect Bounds { get; set; } = new();

    /// <summary>
    /// Рабочая область монитора без панели задач.
    /// </summary>
    public WindowRect WorkArea { get; set; } = new();

    public uint DpiX { get; set; } = 96;
    public uint DpiY { get; set; } = 96;
    public double ScaleFactor { get; set; } = 1.0;
    public MonitorOrientation Orientation { get; set; } = MonitorOrientation.Landscape;
    public bool IsPrimary { get; set; }

    public string DisplayLabel =>
        $"{(string.IsNullOrWhiteSpace(FriendlyName) ? DeviceName : FriendlyName)} ({Bounds.Width}x{Bounds.Height}, {(int)Math.Round(ScaleFactor * 100)}%, {(Orientation == MonitorOrientation.Portrait ? "Верт." : "Гориз.")})";

    public string BadgeLabel =>
        $"{(string.IsNullOrWhiteSpace(FriendlyName) ? DeviceName : FriendlyName)} • {Bounds.Width}×{Bounds.Height} • {(int)Math.Round(ScaleFactor * 100)}% • {(Orientation == MonitorOrientation.Portrait ? "Верт." : "Гориз.")}";
}
