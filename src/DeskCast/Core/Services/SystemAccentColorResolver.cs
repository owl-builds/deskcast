using System.Windows;
using System.Windows.Media;
using DeskCast.Core.Models;
using Microsoft.Win32;

namespace DeskCast.Core.Services;

/// <summary>
/// Получение актуального системного цвета акцента Windows и разрешение цвета подсветки сетки.
/// </summary>
public static class SystemAccentColorResolver
{
    public static readonly Color DefaultFallbackColor = Color.FromRgb(0x25, 0x63, 0xEB);

    public static bool IsAutoValue(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ||
               string.Equals(value.Trim(), AppSettings.AutoGridColorValue, StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsTooDark(Color color)
    {
        double luminance = (0.299 * color.R + 0.587 * color.G + 0.114 * color.B) / 255.0;
        return luminance < 0.18;
    }

    public static Color GetSystemAccentColor()
    {
        if (TryReadDwmAccentColor(out Color dwmColor))
        {
            return IsTooDark(dwmColor) ? DefaultFallbackColor : dwmColor;
        }

        try
        {
            Color glassColor = SystemParameters.WindowGlassColor;
            var opaqueGlass = Color.FromRgb(glassColor.R, glassColor.G, glassColor.B);
            if (!IsTooDark(opaqueGlass))
            {
                return opaqueGlass;
            }
        }
        catch
        {
            // Fallback ниже, если SystemParameters недоступен (например, в headless-тестах).
        }

        return DefaultFallbackColor;
    }

    public static Color ResolveAccentColor(string? settingValue)
    {
        if (IsAutoValue(settingValue))
        {
            return GetSystemAccentColor();
        }

        try
        {
            if (ColorConverter.ConvertFromString(settingValue!.Trim()) is Color parsed)
            {
                return Color.FromRgb(parsed.R, parsed.G, parsed.B);
            }
        }
        catch
        {
            // Некорректный HEX заменяется цветом по умолчанию.
        }

        return DefaultFallbackColor;
    }

    private static bool TryReadDwmAccentColor(out Color color)
    {
        color = default;
        try
        {
            using RegistryKey? dwmKey = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\DWM");
            object? rawValue = dwmKey?.GetValue("AccentColor");
            if (rawValue is int signedAbgr)
            {
                uint abgr = unchecked((uint)signedAbgr);
                byte r = (byte)(abgr & 0xFF);
                byte g = (byte)((abgr >> 8) & 0xFF);
                byte b = (byte)((abgr >> 16) & 0xFF);
                color = Color.FromRgb(r, g, b);
                return true;
            }
        }
        catch
        {
            // Ошибка чтения реестра — используем SystemParameters / fallback.
        }

        return false;
    }
}
