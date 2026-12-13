namespace DeskCast.Core.Services;

/// <summary>
/// Единый фильтр системных классов окон Windows (Рабочий стол, панель задач, системные попапы и меню).
/// </summary>
public static class SystemWindowFilter
{
    public static IReadOnlySet<string> ExcludedClassNames { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "Progman",
        "WorkerW",
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
        "Windows.UI.Core.CoreWindow",
        "MultitaskingViewFrame",
        "ForegroundStaging",
        "ApplicationManager_DesktopShellWindow",
        "Xaml_WindowedPopupClass",
        "NotifyIconOverflowWindow",
        "TopLevelWindowForOverflowXamlIsland",
        "#32768"
    };

    /// <summary>
    /// Возвращает true, если имя класса пустое или относится к исключённым системным окнам Windows.
    /// </summary>
    public static bool IsExcludedClass(string? className)
    {
        return string.IsNullOrWhiteSpace(className) || ExcludedClassNames.Contains(className);
    }
}
