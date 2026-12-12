using System.IO;
using System.Runtime.InteropServices;
using DeskCast.Core.Services.Interfaces;

namespace DeskCast.Core.Native;

/// <summary>
/// Запись открытой вкладки/окна Проводника: HWND контейнера вкладки и путь папки.
/// </summary>
internal readonly record struct ExplorerTabEntry(nint TabHwnd, string Path);

/// <summary>
/// Строго типизированная COM-обёртка для Shell.Application (IShellWindows -> IShellBrowser -> IFolderView -> IPersistFolder2),
/// сопоставляющая HWND окон Проводника (CabinetWClass) и активных вкладок Windows 11 с их путями.
/// </summary>
internal static class ShellExplorerResolver
{
    private static readonly Guid ShellWindowsClsid = new("9BA05972-F6A8-11CF-A442-00A0C90A8F39");
    private static readonly Guid SidSTopLevelBrowser = new("4C96BE40-915C-11CF-99D3-00AA004AE837");
    private static readonly Guid IidIShellBrowser = new("000214E2-0000-0000-C000-000000000046");
    private static readonly Guid IidIPersistFolder2 = new("1AC3D9F0-175C-11D1-95BE-00609797EA4F");

    /// <summary>
    /// Возвращает словарь: верхнеуровневый HWND окна Проводника -> список вкладок и их путей.
    /// Гарантирует выполнение COM-вызовов в STA-потоке.
    /// </summary>
    internal static IReadOnlyDictionary<nint, IReadOnlyList<ExplorerTabEntry>> GetExplorerPaths(IAppLogger? logger = null)
    {
        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
        {
            return GetExplorerPathsOnSta(logger);
        }

        IReadOnlyDictionary<nint, IReadOnlyList<ExplorerTabEntry>>? staResult = null;
        Exception? staException = null;

        var thread = new Thread(() =>
        {
            try
            {
                staResult = GetExplorerPathsOnSta(logger);
            }
            catch (Exception ex)
            {
                staException = ex;
            }
        })
        {
            IsBackground = true,
            Name = "DeskCast.ShellExplorerSta"
        };

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();

        if (!thread.Join(TimeSpan.FromSeconds(3)))
        {
            logger?.Debug("Таймаут ожидания STA-потока при чтении IShellWindows.");
            return new Dictionary<nint, IReadOnlyList<ExplorerTabEntry>>();
        }

        if (staException is not null)
        {
            logger?.Debug($"Ошибка STA-потока при чтении IShellWindows: {staException.Message}");
            return new Dictionary<nint, IReadOnlyList<ExplorerTabEntry>>();
        }

        return staResult ?? new Dictionary<nint, IReadOnlyList<ExplorerTabEntry>>();
    }

    /// <summary>
    /// Определяет путь активной вкладки Проводника для окна CabinetWClass.
    /// </summary>
    internal static string? ResolvePathForWindow(
        IReadOnlyDictionary<nint, IReadOnlyList<ExplorerTabEntry>> map,
        nint cabinetHwnd,
        string windowTitle)
    {
        if (!map.TryGetValue(cabinetHwnd, out IReadOnlyList<ExplorerTabEntry>? entries) || entries.Count == 0)
        {
            return null;
        }

        if (entries.Count == 1)
        {
            return entries[0].Path;
        }

        nint activeTabHwnd = FindActiveVisibleTabHwnd(cabinetHwnd);
        if (activeTabHwnd != nint.Zero)
        {
            foreach (ExplorerTabEntry entry in entries)
            {
                if (entry.TabHwnd == activeTabHwnd)
                {
                    return entry.Path;
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(windowTitle))
        {
            foreach (ExplorerTabEntry entry in entries)
            {
                string trimmed = entry.Path.TrimEnd('\\', '/');
                string folderName = Path.GetFileName(trimmed);
                if (!string.IsNullOrWhiteSpace(folderName) &&
                    windowTitle.Contains(folderName, StringComparison.OrdinalIgnoreCase))
                {
                    return entry.Path;
                }
            }
        }

        return entries[0].Path;
    }

    private static IReadOnlyDictionary<nint, IReadOnlyList<ExplorerTabEntry>> GetExplorerPathsOnSta(IAppLogger? logger)
    {
        var result = new Dictionary<nint, List<ExplorerTabEntry>>();
        object? shellWindowsObj = null;

        try
        {
            Type? shellWindowsType = Type.GetTypeFromCLSID(ShellWindowsClsid);
            if (shellWindowsType is null)
            {
                return ConvertResult(result);
            }

            shellWindowsObj = Activator.CreateInstance(shellWindowsType);
            if (shellWindowsObj is not IShellWindows shellWindows)
            {
                return ConvertResult(result);
            }

            int count = shellWindows.Count;
            for (int i = 0; i < count; i++)
            {
                object? itemObj = null;
                try
                {
                    itemObj = shellWindows.Item(i);
                    if (itemObj is not IWebBrowserApp webBrowser)
                    {
                        continue;
                    }

                    nint topHwnd = (nint)webBrowser.HWND;
                    if (topHwnd == nint.Zero)
                    {
                        continue;
                    }

                    if (TryExtractTabEntry(itemObj, logger, out ExplorerTabEntry entry))
                    {
                        if (!result.TryGetValue(topHwnd, out List<ExplorerTabEntry>? list))
                        {
                            list = [];
                            result[topHwnd] = list;
                        }

                        if (!list.Any(e => e.TabHwnd == entry.TabHwnd &&
                                           string.Equals(e.Path, entry.Path, StringComparison.OrdinalIgnoreCase)))
                        {
                            list.Add(entry);
                        }
                    }
                }
                catch (COMException ex)
                {
                    logger?.Debug($"COM-ошибка при чтении окна Проводника #{i}: {ex.Message}");
                }
                catch (Exception ex)
                {
                    logger?.Debug($"Ошибка при чтении окна Проводника #{i}: {ex.Message}");
                }
                finally
                {
                    ReleaseComObject(itemObj);
                }
            }
        }
        catch (COMException ex)
        {
            logger?.Debug($"Не удалось инициализировать IShellWindows: {ex.Message}");
        }
        catch (Exception ex)
        {
            logger?.Debug($"Ошибка чтения IShellWindows: {ex.Message}");
        }
        finally
        {
            ReleaseComObject(shellWindowsObj);
        }

        return ConvertResult(result);
    }

    private static bool TryExtractTabEntry(object itemObj, IAppLogger? logger, out ExplorerTabEntry entry)
    {
        entry = default;

        if (itemObj is not IServiceProvider serviceProvider)
        {
            return false;
        }

        object? browserObj = null;
        IShellView? shellView = null;
        object? persistObj = null;
        nint pidl = nint.Zero;

        try
        {
            Guid sid = SidSTopLevelBrowser;
            Guid iidBrowser = IidIShellBrowser;
            int hr = serviceProvider.QueryService(ref sid, ref iidBrowser, out browserObj);
            if (hr != 0 || browserObj is not IShellBrowser shellBrowser)
            {
                return false;
            }

            if (shellBrowser.GetWindow(out nint tabHwnd) != 0)
            {
                tabHwnd = nint.Zero;
            }

            if (shellBrowser.QueryActiveShellView(out shellView) != 0 || shellView is null)
            {
                return false;
            }

            if (shellView is not IFolderView folderView)
            {
                return false;
            }

            Guid iidPersist = IidIPersistFolder2;
            if (folderView.GetFolder(ref iidPersist, out persistObj) != 0 || persistObj is not IPersistFolder2 persistFolder)
            {
                return false;
            }

            if (persistFolder.GetCurFolder(out pidl) != 0 || pidl == nint.Zero)
            {
                return false;
            }

            string? path = GetNameFromIdList(pidl, NativeConstants.SIGDN_FILESYSPATH)
                           ?? GetNameFromIdList(pidl, NativeConstants.SIGDN_DESKTOPABSOLUTEPARSING);

            if (string.IsNullOrWhiteSpace(path))
            {
                return false;
            }

            entry = new ExplorerTabEntry(tabHwnd, path);
            return true;
        }
        catch (COMException ex)
        {
            logger?.Debug($"COM-ошибка извлечения пути вкладки Проводника: {ex.Message}");
            return false;
        }
        finally
        {
            if (pidl != nint.Zero)
            {
                Marshal.FreeCoTaskMem(pidl);
            }

            ReleaseComObject(persistObj);
            ReleaseComObject(shellView);
            ReleaseComObject(browserObj);
        }
    }

    private static string? GetNameFromIdList(nint pidl, uint sigdnName)
    {
        int hr = NativeMethods.SHGetNameFromIDList(pidl, sigdnName, out nint pszName);
        if (hr != 0 || pszName == nint.Zero)
        {
            return null;
        }

        try
        {
            string? value = Marshal.PtrToStringUni(pszName);
            return string.IsNullOrWhiteSpace(value) ? null : value;
        }
        finally
        {
            Marshal.FreeCoTaskMem(pszName);
        }
    }

    private static nint FindActiveVisibleTabHwnd(nint cabinetHwnd)
    {
        nint found = nint.Zero;
        char[] classBuffer = new char[128];

        NativeMethods.EnumChildWindows(cabinetHwnd, (childHwnd, _) =>
        {
            if (!NativeMethods.IsWindowVisible(childHwnd))
            {
                return true;
            }

            int len = NativeMethods.GetClassNameW(childHwnd, classBuffer, classBuffer.Length);
            if (len > 0)
            {
                string cls = new(classBuffer, 0, len);
                if (string.Equals(cls, "ShellTabWindowClass", StringComparison.Ordinal))
                {
                    found = childHwnd;
                    return false;
                }
            }

            return true;
        }, nint.Zero);

        return found;
    }

    private static void ReleaseComObject(object? obj)
    {
        if (obj is not null && Marshal.IsComObject(obj))
        {
            Marshal.FinalReleaseComObject(obj);
        }
    }

    private static IReadOnlyDictionary<nint, IReadOnlyList<ExplorerTabEntry>> ConvertResult(
        Dictionary<nint, List<ExplorerTabEntry>> source)
    {
        var converted = new Dictionary<nint, IReadOnlyList<ExplorerTabEntry>>(source.Count);
        foreach (var kv in source)
        {
            converted[kv.Key] = kv.Value;
        }

        return converted;
    }

    // --- Строго типизированные COM-интерфейсы Shell ---

    [ComImport]
    [Guid("85CB6900-4D95-11CF-960C-0080C7F4EE85")]
    [InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface IShellWindows
    {
        int Count { get; }

        [return: MarshalAs(UnmanagedType.IDispatch)]
        object? Item([In, MarshalAs(UnmanagedType.Struct)] object index);
    }

    [ComImport]
    [Guid("0002DF05-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
    private interface IWebBrowserApp
    {
        long HWND { [DispId(-515)] get; }
    }

    [ComImport]
    [Guid("6D5140C1-7436-11CE-8034-00AA006009FA")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IServiceProvider
    {
        [PreserveSig]
        int QueryService(ref Guid guidService, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object? ppvObject);
    }

    [ComImport]
    [Guid("000214E2-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellBrowser
    {
        [PreserveSig]
        int GetWindow(out nint phwnd);

        [PreserveSig]
        int ContextSensitiveHelp([MarshalAs(UnmanagedType.Bool)] bool fEnterMode);

        [PreserveSig]
        int InsertMenusSB(nint hmenuShared, nint lpMenuWidths);

        [PreserveSig]
        int SetMenuSB(nint hmenuShared, nint holemenuRes, nint hwndActiveObject);

        [PreserveSig]
        int RemoveMenusSB(nint hmenuShared);

        [PreserveSig]
        int SetStatusTextSB([MarshalAs(UnmanagedType.LPWStr)] string? pszStatusText);

        [PreserveSig]
        int EnableModelessSB([MarshalAs(UnmanagedType.Bool)] bool fEnable);

        [PreserveSig]
        int TranslateAcceleratorSB(nint pmsg, ushort wID);

        [PreserveSig]
        int BrowseObject(nint pidl, uint wFlags);

        [PreserveSig]
        int GetViewStateStream(uint grfMode, out nint ppStrm);

        [PreserveSig]
        int GetControlWindow(uint id, out nint phwnd);

        [PreserveSig]
        int SendControlMsg(uint id, uint uMsg, nint wParam, nint lParam, out nint pret);

        [PreserveSig]
        int QueryActiveShellView([MarshalAs(UnmanagedType.Interface)] out IShellView? ppshv);
    }

    [ComImport]
    [Guid("000214E3-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellView
    {
        [PreserveSig]
        int GetWindow(out nint phwnd);
    }

    [ComImport]
    [Guid("CDE725B0-CCC9-4519-917E-325D72FAB4CE")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFolderView
    {
        [PreserveSig]
        int GetCurrentViewMode(out uint pViewMode);

        [PreserveSig]
        int SetCurrentViewMode(uint viewMode);

        [PreserveSig]
        int GetFolder(ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object? ppv);
    }

    [ComImport]
    [Guid("1AC3D9F0-175C-11D1-95BE-00609797EA4F")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPersistFolder2
    {
        [PreserveSig]
        int GetClassID(out Guid pClassID);

        [PreserveSig]
        int Initialize(nint pidl);

        [PreserveSig]
        int GetCurFolder(out nint ppidl);
    }
}
