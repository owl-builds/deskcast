using System.Windows;
using DeskCast.Core.Models;
using Wpf.Ui.Controls;

namespace DeskCast.Core.Services.Interfaces;

/// <summary>
/// Сервис управления нативной темой Windows (Светлая / Тёмная / Системная), акцентом и словарями палитры.
/// </summary>
public interface IThemeService : IDisposable
{
    AppThemeMode CurrentMode { get; }
    bool IsDarkThemeActive { get; }
    bool UseSystemAccentColor { get; }
    WindowBackdropType PreferredBackdrop { get; }

    event Action<bool>? ThemeChanged;

    void Initialize(AppSettings settings);
    void Apply(AppThemeMode mode, bool useSystemAccentColor);
    void ApplyToWindow(Window window);
}
