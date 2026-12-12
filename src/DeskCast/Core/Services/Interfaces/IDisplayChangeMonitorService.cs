using DeskCast.Core.Models;

namespace DeskCast.Core.Services.Interfaces;

public interface IDisplayChangeMonitorService : IDisposable
{
    event Action? DisplayConfigurationSettled;
    void Initialize();
    void ReloadSettings(AppSettings settings);
}
