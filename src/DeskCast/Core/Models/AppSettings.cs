namespace DeskCast.Core.Models;

/// <summary>
/// Режим темы оформления интерфейса DeskCast.
/// </summary>
public enum AppThemeMode
{
    System = 0,
    Dark = 1,
    Light = 2
}

/// <summary>
/// Пользовательские настройки приложения DeskCast (settings.json).
/// </summary>
public sealed class AppSettings
{
    public const string AutoGridColorValue = "auto";

    public int SchemaVersion { get; set; } = 1;
    public bool StartWithWindows { get; set; }
    public bool StartMinimizedToTray { get; set; } = true;
    public int LaunchTimeoutMs { get; set; } = 10_000;
    public bool QuickSwitcherEnabled { get; set; } = true;
    public HotkeyBinding? QuickSwitcherHotkey { get; set; } = HotkeyBinding.CreateDefaultQuickSwitcher();

    // Настройки Этапа 3 (привязка окон к краям и кнопка переноса окна).
    public bool SmartSnapEnabled { get; set; }
    public bool SmartSnapEdgeEnabled { get; set; } = true;
    public bool SmartSnapShiftGridEnabled { get; set; } = true;
    public SnapGridModifierKey SmartSnapGridModifier { get; set; } = SnapGridModifierKey.Shift;

    // Кастомизация сетки зон при перетаскивании.
    public string SmartSnapGridColorHex { get; set; } = AutoGridColorValue;
    public double SmartSnapGridOpacity { get; set; } = 0.35;
    public bool SmartSnapShowFullScreen { get; set; } = true;
    public bool SmartSnapShowHalves { get; set; } = true;
    public bool SmartSnapShowQuarters { get; set; } = true;
    public bool SmartSnapShowThirds { get; set; } = true;

    public bool TitleButtonEnabled { get; set; }
    public List<string> TitleButtonExcludedProcesses { get; set; } = [];

    // Настройки Этапа 4 (возврат последнего пресета и триггер смены мониторов).
    public Guid? LastAppliedPresetId { get; set; }
    public bool AutoRestoreOnDisplayChange { get; set; }

    // Настройки автообновления (v1.1.0).
    public static readonly int[] AllowedUpdateCheckIntervalsHours = [3, 6, 12, 24];

    public bool AutoCheckUpdatesEnabled { get; set; } = true;
    public int UpdateCheckIntervalHours { get; set; } = 6;
    public string? LastNotifiedUpdateVersion { get; set; }
    public string? SkippedUpdateVersion { get; set; }
    public string? UpdateCheckETag { get; set; }

    // Диагностическое логирование (v1.2.0): по умолчанию в Release пишутся только Info/Warn/Error.
    public bool VerboseLoggingEnabled { get; set; }

    // Тема оформления и системный акцент (v1.2.0 / P4).
    public AppThemeMode ThemeMode { get; set; } = AppThemeMode.System;
    public bool UseSystemAccentColor { get; set; } = true;

    // Геометрия главного окна DeskCast (v1.2.0 / P5).
    public WindowRect? MainWindowBounds { get; set; }
    public bool MainWindowMaximized { get; set; }

    public AppSettings Clone() => new()
    {
        SchemaVersion = SchemaVersion,
        StartWithWindows = StartWithWindows,
        StartMinimizedToTray = StartMinimizedToTray,
        LaunchTimeoutMs = LaunchTimeoutMs,
        QuickSwitcherEnabled = QuickSwitcherEnabled,
        QuickSwitcherHotkey = QuickSwitcherHotkey?.Clone(),
        SmartSnapEnabled = SmartSnapEnabled,
        SmartSnapEdgeEnabled = SmartSnapEdgeEnabled,
        SmartSnapShiftGridEnabled = SmartSnapShiftGridEnabled,
        SmartSnapGridModifier = SmartSnapGridModifier,
        SmartSnapGridColorHex = SmartSnapGridColorHex,
        SmartSnapGridOpacity = SmartSnapGridOpacity,
        SmartSnapShowFullScreen = SmartSnapShowFullScreen,
        SmartSnapShowHalves = SmartSnapShowHalves,
        SmartSnapShowQuarters = SmartSnapShowQuarters,
        SmartSnapShowThirds = SmartSnapShowThirds,
        TitleButtonEnabled = TitleButtonEnabled,
        TitleButtonExcludedProcesses = TitleButtonExcludedProcesses is null ? [] : [.. TitleButtonExcludedProcesses],
        LastAppliedPresetId = LastAppliedPresetId,
        AutoRestoreOnDisplayChange = AutoRestoreOnDisplayChange,
        AutoCheckUpdatesEnabled = AutoCheckUpdatesEnabled,
        UpdateCheckIntervalHours = UpdateCheckIntervalHours,
        LastNotifiedUpdateVersion = LastNotifiedUpdateVersion,
        SkippedUpdateVersion = SkippedUpdateVersion,
        UpdateCheckETag = UpdateCheckETag,
        VerboseLoggingEnabled = VerboseLoggingEnabled,
        ThemeMode = ThemeMode,
        UseSystemAccentColor = UseSystemAccentColor,
        MainWindowBounds = MainWindowBounds?.Clone(),
        MainWindowMaximized = MainWindowMaximized
    };

    public SnapGridOptions CreateSnapGridOptions() => new(
        SmartSnapShowFullScreen,
        SmartSnapShowHalves,
        SmartSnapShowQuarters,
        SmartSnapShowThirds);
}
