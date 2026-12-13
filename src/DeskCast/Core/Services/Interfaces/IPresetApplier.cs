using DeskCast.Core.Models;

namespace DeskCast.Core.Services.Interfaces;

public interface IPresetApplier
{
    Task<PresetApplyResult> ApplyAsync(
        Preset preset,
        CancellationToken cancellationToken = default,
        nint anchorTopHwnd = 0,
        IProgress<(int Done, int Total)>? progress = null,
        bool launchMissingApps = true);
}
