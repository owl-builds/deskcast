using System.Runtime.InteropServices;
using DeskCast.Core.Services.Interfaces;

namespace DeskCast.Core.Native;

/// <summary>
/// COM-интерфейс Shell для извлечения HBITMAP-иконок UWP/Store-приложений.
/// </summary>
[ComImport]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
[Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b")]
internal interface IShellItemImageFactory
{
    [PreserveSig]
    int GetImage(SIZE size, uint flags, out nint phbm);
}

/// <summary>
/// Безопасное извлечение иконки UWP-приложения по AppUserModelId строго в STA-потоке.
/// </summary>
internal static class ShellIconInterop
{
    private static readonly Guid ShellItemImageFactoryIid = new("bcc18b79-ba16-442f-80c4-8a59c30c463b");

    public static nint TryGetAppUserModelIconBitmap(string appUserModelId, int size, IAppLogger? logger)
    {
        if (string.IsNullOrWhiteSpace(appUserModelId))
        {
            return nint.Zero;
        }

        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
        {
            return ExtractInSta(appUserModelId, size, logger);
        }

        nint result = nint.Zero;
        bool timedOut = false;
        object sync = new();

        var thread = new Thread(() =>
        {
            nint extracted = ExtractInSta(appUserModelId, size, logger);
            bool deleteImmediately = false;

            lock (sync)
            {
                if (Volatile.Read(ref timedOut))
                {
                    deleteImmediately = extracted != nint.Zero;
                }
                else
                {
                    result = extracted;
                }
            }

            if (deleteImmediately)
            {
                NativeMethods.DeleteObject(extracted);
            }
        })
        {
            IsBackground = true,
            Name = "DeskCast_ShellIconSTA"
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();

        if (!thread.Join(TimeSpan.FromMilliseconds(2000)))
        {
            nint orphanedBitmap = nint.Zero;
            lock (sync)
            {
                Volatile.Write(ref timedOut, true);
                if (result != nint.Zero)
                {
                    orphanedBitmap = result;
                    result = nint.Zero;
                }
            }

            if (orphanedBitmap != nint.Zero)
            {
                NativeMethods.DeleteObject(orphanedBitmap);
            }

            logger?.Warn($"Таймаут извлечения иконки UWP для {appUserModelId}.");
            return nint.Zero;
        }

        return result;
    }

    private static nint ExtractInSta(string appUserModelId, int size, IAppLogger? logger)
    {
        object? comObj = null;
        try
        {
            Guid iid = ShellItemImageFactoryIid;
            int hr = NativeMethods.SHCreateItemFromParsingName(
                $"shell:AppsFolder\\{appUserModelId}",
                nint.Zero,
                ref iid,
                out comObj);

            if (hr != 0 || comObj is not IShellItemImageFactory factory)
            {
                logger?.Debug($"SHCreateItemFromParsingName вернул 0x{hr:X8} для {appUserModelId}.");
                return nint.Zero;
            }

            int imgHr = factory.GetImage(
                new SIZE { cx = size, cy = size },
                NativeConstants.SIIGBF_ICONONLY | NativeConstants.SIIGBF_BIGGERSIZEOK,
                out nint hBitmap);

            if (imgHr != 0)
            {
                logger?.Debug($"IShellItemImageFactory.GetImage вернул 0x{imgHr:X8} для {appUserModelId}.");
                return nint.Zero;
            }

            return hBitmap;
        }
        catch (Exception ex)
        {
            logger?.Debug($"Ошибка извлечения UWP-иконки для {appUserModelId}: {ex.Message}");
            return nint.Zero;
        }
        finally
        {
            if (comObj is not null && Marshal.IsComObject(comObj))
            {
                Marshal.ReleaseComObject(comObj);
            }
        }
    }
}
