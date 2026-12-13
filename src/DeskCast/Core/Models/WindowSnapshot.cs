using System.Text.Json.Serialization;

namespace DeskCast.Core.Models;

/// <summary>
/// Состояние окна при сохранении в пресет.
/// </summary>
public enum SavedWindowState
{
    Normal,
    Maximized
}

/// <summary>
/// Сохранённая запись окна в пресете.
/// </summary>
public sealed class WindowSnapshot
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public bool IsEnabled { get; set; } = true;
    public string ProcessName { get; set; } = string.Empty;
    public string ProcessPath { get; set; } = string.Empty;

    /// <summary>
    /// Идентификатор UWP/Store-приложения (если окно размещено в ApplicationFrameWindow).
    /// </summary>
    public string? AppUserModelId { get; set; }

    /// <summary>
    /// Путь папки для окон Проводника (explorer.exe / CabinetWClass).
    /// </summary>
    public string? ExplorerPath { get; set; }

    /// <summary>
    /// Профиль процесса (например, --profile-directory для браузера).
    /// </summary>
    public string? ProcessProfile { get; set; }

    public string ClassName { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string TitleMatchPattern { get; set; } = string.Empty;
    public int MatchOrder { get; set; }
    public int ZOrder { get; set; }
    public bool IsPrivateWindow { get; set; }
    public SavedWindowState WindowState { get; set; } = SavedWindowState.Normal;

    /// <summary>
    /// Стабильный идентификатор монитора.
    /// </summary>
    public string MonitorDeviceId { get; set; } = string.Empty;

    /// <summary>
    /// Системное имя монитора (\\.\DISPLAY1).
    /// </summary>
    public string MonitorDeviceName { get; set; } = string.Empty;

    public MonitorOrientation MonitorOrientation { get; set; } = MonitorOrientation.Landscape;
    public int MonitorWidth { get; set; }
    public int MonitorHeight { get; set; }

    /// <summary>
    /// Рабочая область (WorkArea) исходного монитора в момент снятия снимка (null для пресетов v1.1.0 и ранее).
    /// </summary>
    public WindowRect? MonitorWorkArea { get; set; }

    /// <summary>
    /// Видимые границы окна (с учётом DWMWA_EXTENDED_FRAME_BOUNDS).
    /// </summary>
    public WindowRect VisibleBounds { get; set; } = new();

    [JsonIgnore]
    public bool IsUwp => !string.IsNullOrWhiteSpace(AppUserModelId);

    [JsonIgnore]
    public string SummaryLabel =>
        !string.IsNullOrWhiteSpace(ExplorerPath)
            ? $"{ProcessName} — {ExplorerPath}"
            : $"{ProcessName} — {Title}";
}
