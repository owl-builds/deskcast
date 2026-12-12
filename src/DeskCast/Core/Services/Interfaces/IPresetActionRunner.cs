using DeskCast.Core.Models;

namespace DeskCast.Core.Services.Interfaces;

public sealed record PresetActionExecutionReport(int ExecutedCount, IReadOnlyList<string> Errors);

public interface IPresetActionRunner
{
    PresetActionExecutionReport RunActions(IEnumerable<PresetAction> actions);
}
