using DeskCast.Core.Models;

namespace DeskCast.Core.Services.Interfaces;

/// <summary>
/// Сервис кнопки переноса активного окна на другой монитор и управления исключениями.
/// </summary>
public interface ITitleButtonService : IDisposable
{
    event Action? ExcludedProcessesChanged;

    void Initialize();
    void ReloadSettings(AppSettings settings);
    void SetSuspended(bool suspended);
}
