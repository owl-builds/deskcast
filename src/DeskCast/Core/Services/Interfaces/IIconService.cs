using System.Windows.Media;
using DeskCast.Core.Models;

namespace DeskCast.Core.Services.Interfaces;

/// <summary>
/// Сервис извлечения и кэширования иконок приложений (.exe и UWP).
/// </summary>
public interface IIconService
{
    ImageSource GetIcon(string? processPath, string? appUserModelId = null);
    ImageSource GetIcon(WindowSnapshot snapshot);
    ImageSource GetDefaultIcon();
}
