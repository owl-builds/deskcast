using DeskCast.Core.Models;

namespace DeskCast.Core.Services.Interfaces;

/// <summary>
/// Сервис привязки окон к краям экрана и сетке зон при перетаскивании.
/// </summary>
public interface ISmartSnapService : IDisposable
{
    void Initialize();
    void ReloadSettings(AppSettings settings);
}
