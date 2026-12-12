using DeskCast.Core.Models;

namespace DeskCast.Core.Services.Interfaces;

public interface IPresetApplier
{
    Task<PresetApplyResult> ApplyAsync(
        Preset preset,
        CancellationToken cancellationToken = default,
        nint anchorTopHwnd = 0);
}
