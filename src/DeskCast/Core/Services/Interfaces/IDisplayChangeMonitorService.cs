using DeskCast.Core.Models;

namespace DeskCast.Core.Services.Interfaces;

public interface IDisplayChangeMonitorService : IDisposable
{
    /// <summary>
    /// Всегда активное событие изменения топологии/рабочей области мониторов (инвалидирует кэш и обновляет UI).
    /// </summary>
    event Action? DisplayTopologyChanged;

    /// <summary>
    /// Событие стабилизации конфигурации мониторов для автовосстановления пресета (при включённой настройке).
    /// </summary>
    event Action? DisplayConfigurationSettled;

    void Initialize();
    void ReloadSettings(AppSettings settings);
}
