using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DeskCast.Core.Models;
using DeskCast.Core.Native;
using DeskCast.Core.Services.Interfaces;

namespace DeskCast.Core.Services;

/// <summary>
/// Извлечение, заморозка и кэширование иконок Win32 (.exe) и UWP-приложений без утечек GDI-хендлов.
/// </summary>
public sealed class IconService : IIconService
{
    private readonly IAppLogger _logger;
    private readonly ConcurrentDictionary<string, ImageSource> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lazy<ImageSource> _defaultIcon;

    public IconService(IAppLogger logger)
    {
        _logger = logger;
        _defaultIcon = new Lazy<ImageSource>(CreateDefaultIcon, LazyThreadSafetyMode.ExecutionAndPublication);
    }

    public ImageSource GetIcon(WindowSnapshot snapshot) =>
        GetIcon(snapshot.ProcessPath, snapshot.AppUserModelId);

    public ImageSource GetIcon(string? processPath, string? appUserModelId = null)
    {
        if (!string.IsNullOrWhiteSpace(appUserModelId))
        {
            string aumidKey = $"aumid:{appUserModelId.Trim()}";
            return _cache.GetOrAdd(aumidKey, _ => ExtractUwpIcon(appUserModelId.Trim()) ?? GetDefaultIcon());
        }

        if (!string.IsNullOrWhiteSpace(processPath))
        {
            string exeKey = $"exe:{processPath.Trim()}";
            return _cache.GetOrAdd(exeKey, _ => ExtractExeIcon(processPath.Trim()) ?? GetDefaultIcon());
        }

        return GetDefaultIcon();
    }

    public ImageSource GetDefaultIcon() => _defaultIcon.Value;

    private ImageSource? ExtractExeIcon(string processPath)
    {
        if (!File.Exists(processPath))
        {
            return null;
        }

        var shfi = new SHFILEINFOW();
        uint cbSize = (uint)Marshal.SizeOf<SHFILEINFOW>();
        nint res = NativeMethods.SHGetFileInfoW(
            processPath,
            0,
            ref shfi,
            cbSize,
            NativeConstants.SHGFI_ICON | NativeConstants.SHGFI_LARGEICON);

        if (res == nint.Zero || shfi.hIcon == nint.Zero)
        {
            return null;
        }

        try
        {
            BitmapSource bitmap = Imaging.CreateBitmapSourceFromHIcon(
                shfi.hIcon,
                Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());
            bitmap.Freeze();
            return bitmap;
        }
        catch (Exception ex)
        {
            _logger.Debug($"Не удалось преобразовать HICON для {processPath}: {ex.Message}");
            return null;
        }
        finally
        {
            NativeMethods.DestroyIcon(shfi.hIcon);
        }
    }

    private ImageSource? ExtractUwpIcon(string appUserModelId)
    {
        nint hBitmap = ShellIconInterop.TryGetAppUserModelIconBitmap(appUserModelId, 32, _logger);
        if (hBitmap == nint.Zero)
        {
            return null;
        }

        try
        {
            BitmapSource bitmap = Imaging.CreateBitmapSourceFromHBitmap(
                hBitmap,
                nint.Zero,
                Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());
            bitmap.Freeze();
            return bitmap;
        }
        catch (Exception ex)
        {
            _logger.Debug($"Не удалось преобразовать HBITMAP UWP-иконки {appUserModelId}: {ex.Message}");
            return null;
        }
        finally
        {
            NativeMethods.DeleteObject(hBitmap);
        }
    }

    private static ImageSource CreateDefaultIcon()
    {
        var group = new DrawingGroup();

        var frameGeometry = new RectangleGeometry(new Rect(2, 3, 20, 18), 3, 3);
        var framePen = new Pen(new SolidColorBrush(Color.FromRgb(0x60, 0xA5, 0xFA)), 1.6);
        framePen.Freeze();
        var frameBrush = new SolidColorBrush(Color.FromArgb(0x33, 0x25, 0x63, 0xEB));
        frameBrush.Freeze();
        group.Children.Add(new GeometryDrawing(frameBrush, framePen, frameGeometry));

        var titleGeometry = new RectangleGeometry(new Rect(4, 5, 16, 3.5), 1, 1);
        var titleBrush = new SolidColorBrush(Color.FromRgb(0x93, 0xC5, 0xFD));
        titleBrush.Freeze();
        group.Children.Add(new GeometryDrawing(titleBrush, null, titleGeometry));

        var image = new DrawingImage(group);
        image.Freeze();
        return image;
    }
}
