namespace DeskCast.Core.Services.Interfaces;

/// <summary>
/// Нативные всплывающие уведомления в системном трее с проверкой полноэкранного режима.
/// </summary>
public interface ITrayNotificationService : IDisposable
{
    /// <summary>
    /// Возвращает true, если пользователь не находится в полноэкранном приложении или режиме презентации.
    /// </summary>
    bool CanShowNotifications();

    /// <summary>
    /// Показывает всплывающее уведомление в системном трее с необязательным действием по клику.
    /// </summary>
    void ShowNotification(string title, string message, Action? onClick = null);
}
