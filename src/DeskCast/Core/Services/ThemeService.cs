using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using DeskCast.Core.Models;
using DeskCast.Core.Services.Interfaces;
using Microsoft.Win32;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace DeskCast.Core.Services;

/// <summary>
/// Применяет тему WPF-UI (Light/Dark/System), системный акцент Windows и палитры DarkPalette/LightPalette.
/// </summary>
public sealed class ThemeService : IThemeService
{
    private const string PersonalizeKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private const string AppsUseLightThemeValueName = "AppsUseLightTheme";
    private const string DarkPaletteUriString = "pack://application:,,,/Assets/Themes/DarkPalette.xaml";
    private const string LightPaletteUriString = "pack://application:,,,/Assets/Themes/LightPalette.xaml";

    private readonly IUiDispatcher _uiDispatcher;
    private readonly IAppLogger _logger;
    private bool _initialized;
    private bool _disposed;

    public AppThemeMode CurrentMode { get; private set; } = AppThemeMode.System;
    public bool IsDarkThemeActive { get; private set; } = true;
    public bool UseSystemAccentColor { get; private set; } = true;
    public WindowBackdropType PreferredBackdrop { get; } =
        OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)
            ? WindowBackdropType.Mica
            : WindowBackdropType.None;

    public event Action<bool>? ThemeChanged;

    public ThemeService(IUiDispatcher uiDispatcher, IAppLogger logger)
    {
        _uiDispatcher = uiDispatcher;
        _logger = logger;
    }

    public void Initialize(AppSettings settings)
    {
        if (_disposed)
        {
            return;
        }

        if (!_initialized)
        {
            _initialized = true;
            SystemEvents.UserPreferenceChanged += OnSystemUserPreferenceChanged;
        }

        Apply(settings.ThemeMode, settings.UseSystemAccentColor);
    }

    public void Apply(AppThemeMode mode, bool useSystemAccentColor)
    {
        if (_disposed)
        {
            return;
        }

        CurrentMode = mode;
        UseSystemAccentColor = useSystemAccentColor;

        bool isDark = mode switch
        {
            AppThemeMode.Dark => true,
            AppThemeMode.Light => false,
            _ => !IsWindowsLightThemeEnabled()
        };

        IsDarkThemeActive = isDark;
        ApplicationTheme targetTheme = isDark ? ApplicationTheme.Dark : ApplicationTheme.Light;

        Color accent = useSystemAccentColor
            ? SystemAccentColorResolver.GetSystemAccentColor()
            : SystemAccentColorResolver.DefaultFallbackColor;

        if (Application.Current is not null)
        {
            ApplicationThemeManager.Apply(targetTheme, PreferredBackdrop, updateAccent: false);
            ApplicationAccentColorManager.Apply(accent, targetTheme);
            SwitchPaletteDictionary(isDark);
            UpdateAccentButtonResources(accent);

            foreach (Window window in Application.Current.Windows)
            {
                ApplyToWindow(window);
            }
        }

        _logger.Debug($"Применена тема оформления: mode={mode}, isDark={isDark}, accent=#{accent.R:X2}{accent.G:X2}{accent.B:X2}, backdrop={PreferredBackdrop}.");
        ThemeChanged?.Invoke(isDark);
    }

    public void ApplyToWindow(Window window)
    {
        if (window is FluentWindow fluentWindow)
        {
            fluentWindow.WindowBackdropType = PreferredBackdrop;
            if (PreferredBackdrop == WindowBackdropType.None)
            {
                fluentWindow.SetResourceReference(Control.BackgroundProperty, "ApplicationBackgroundBrush");
            }
            else
            {
                fluentWindow.ClearValue(Control.BackgroundProperty);
            }
        }
    }

    private bool IsWindowsLightThemeEnabled()
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(PersonalizeKeyPath);
            object? rawValue = key?.GetValue(AppsUseLightThemeValueName);
            if (rawValue is int intVal)
            {
                return intVal != 0;
            }
        }
        catch (Exception ex)
        {
            _logger.Warn($"Не удалось прочитать системную тему из реестра ({PersonalizeKeyPath}): {ex.Message}");
        }

        return false;
    }

    private static void SwitchPaletteDictionary(bool isDark)
    {
        ResourceDictionary? appResources = Application.Current?.Resources;
        if (appResources is null)
        {
            return;
        }

        for (int i = appResources.MergedDictionaries.Count - 1; i >= 0; i--)
        {
            Uri? source = appResources.MergedDictionaries[i].Source;
            if (source is not null &&
                source.OriginalString.Contains("Assets/Themes/", StringComparison.OrdinalIgnoreCase))
            {
                appResources.MergedDictionaries.RemoveAt(i);
            }
        }

        var paletteUri = new Uri(isDark ? DarkPaletteUriString : LightPaletteUriString, UriKind.Absolute);
        appResources.MergedDictionaries.Add(new ResourceDictionary { Source = paletteUri });
    }

    private static void UpdateAccentButtonResources(Color accent)
    {
        ResourceDictionary? appResources = Application.Current?.Resources;
        if (appResources is null)
        {
            return;
        }

        Color hoverColor = DarkenColor(accent, 0.88);
        Color pressedColor = DarkenColor(accent, 0.76);
        double lum = (0.2126 * accent.R + 0.7152 * accent.G + 0.0722 * accent.B) / 255.0;
        Color fgColor = lum >= 0.62
            ? Color.FromRgb(0x11, 0x18, 0x27)
            : Colors.White;

        appResources["AccentButtonBackground"] = CreateFrozenBrush(accent);
        appResources["AccentButtonBackgroundPointerOver"] = CreateFrozenBrush(hoverColor);
        appResources["AccentButtonBackgroundPressed"] = CreateFrozenBrush(pressedColor);

        SolidColorBrush fgBrush = CreateFrozenBrush(fgColor);
        appResources["AccentButtonForeground"] = fgBrush;
        appResources["AccentButtonForegroundPointerOver"] = fgBrush;
        appResources["AccentButtonForegroundPressed"] = fgBrush;
        appResources["TextOnAccentFillColorPrimaryBrush"] = fgBrush;
    }

    private static Color DarkenColor(Color color, double factor) =>
        Color.FromRgb(
            (byte)Math.Clamp((int)Math.Round(color.R * factor), 0, 255),
            (byte)Math.Clamp((int)Math.Round(color.G * factor), 0, 255),
            (byte)Math.Clamp((int)Math.Round(color.B * factor), 0, 255));

    private static SolidColorBrush CreateFrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private void OnSystemUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Color &&
            (CurrentMode == AppThemeMode.System || UseSystemAccentColor))
        {
            _uiDispatcher.BeginInvoke(() =>
            {
                if (!_disposed)
                {
                    Apply(CurrentMode, UseSystemAccentColor);
                }
            });
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_initialized)
        {
            SystemEvents.UserPreferenceChanged -= OnSystemUserPreferenceChanged;
        }
    }
}
