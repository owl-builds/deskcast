using DeskCast.Core.Models;

namespace DeskCast.Core.Services.Interfaces;

/// <summary>
/// Сервис привязки окон к краям экрана и сетке зон при перетаскивании.
/// </summary>
public interface ISmartSnapService : IDisposable
{
    event Action<nint>? SnapApplied;

    void Initialize();
    void ReloadSettings(AppSettings settings);
    Task ShowGridPreviewAsync(TimeSpan duration, CancellationToken ct = default);
}
