namespace DeskCast.Core.Models;

/// <summary>
/// Результат перемещения отдельного окна.
/// </summary>
public enum WindowMoveStatus
{
    Success,
    AccessDenied,
    Hung,
    InvalidWindow,
    Failed
}

/// <summary>
/// Итоговый отчёт о применении пресета.
/// </summary>
public sealed class PresetApplyResult
{
    public int AppliedCount { get; set; }
    public int LaunchedCount { get; set; }
    public int ExtraMinimizedCount { get; set; }
    public int ExtraClosedCount { get; set; }
    public int SkippedElevatedCount { get; set; }
    public int SkippedHungCount { get; set; }
    public bool AudioSwitched { get; set; }
    public string? AudioDeviceName { get; set; }
    public int ActionsExecutedCount { get; set; }
    public List<string> SkippedElevatedTitles { get; } = [];
    public List<string> SkippedHungTitles { get; } = [];
    public List<string> FailedItems { get; } = [];
    public HashSet<nint> MatchedHandles { get; } = [];
}
