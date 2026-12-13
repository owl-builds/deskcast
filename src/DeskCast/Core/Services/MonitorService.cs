using System.Runtime.InteropServices;
using DeskCast.Core.Models;
using DeskCast.Core.Native;
using DeskCast.Core.Services.Interfaces;

namespace DeskCast.Core.Services;

/// <summary>
/// Сканирование мониторов, их DPI, ориентации и стабильных идентификаторов DeviceId.
/// </summary>
public sealed class MonitorService : IMonitorService
{
    private static readonly HashSet<string> GenericMonitorNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Generic PnP Monitor",
        "Generic Non-PnP Monitor",
        "Универсальный монитор PnP",
        "Универсальный монитор не PnP"
    };

    private readonly object _cacheSync = new();
    private IReadOnlyList<MonitorInfo>? _cachedMonitors;

    public IReadOnlyList<MonitorInfo> GetMonitors()
    {
        lock (_cacheSync)
        {
            if (_cachedMonitors is not null)
            {
                return _cachedMonitors;
            }

            _cachedMonitors = BuildMonitorsSnapshot();
            return _cachedMonitors;
        }
    }

    public void InvalidateCache()
    {
        lock (_cacheSync)
        {
            _cachedMonitors = null;
        }
    }

    private static IReadOnlyList<MonitorInfo> BuildMonitorsSnapshot()
    {
        var result = new List<MonitorInfo>();
        IReadOnlyDictionary<string, string> friendlyNames = BuildDisplayFriendlyNames();
        int fallbackIndex = 0;

        NativeMethods.EnumDisplayMonitors(nint.Zero, nint.Zero, (nint hMonitor, nint _, ref RECT _, nint _) =>
        {
            fallbackIndex++;
            var info = BuildMonitorInfo(hMonitor, friendlyNames, fallbackIndex);
            if (info is not null)
            {
                result.Add(info);
            }

            return true;
        }, nint.Zero);

        return result.AsReadOnly();
    }

    public WindowRect GetVirtualScreenBounds()
    {
        var monitors = GetMonitors();
        if (monitors.Count == 0)
        {
            return new WindowRect(0, 0, 1920, 1080);
        }

        int minLeft = monitors.Min(m => m.Bounds.Left);
        int minTop = monitors.Min(m => m.Bounds.Top);
        int maxRight = monitors.Max(m => m.Bounds.Right);
        int maxBottom = monitors.Max(m => m.Bounds.Bottom);

        return WindowRect.FromEdges(minLeft, minTop, maxRight, maxBottom);
    }

    public MonitorInfo? GetMonitorForWindow(nint hwnd)
    {
        nint hMonitor = NativeMethods.MonitorFromWindow(hwnd, NativeConstants.MONITOR_DEFAULTTONEAREST);
        return ResolveMonitorFromHandle(hMonitor);
    }

    public MonitorInfo? GetMonitorAtPoint(int x, int y)
    {
        var pt = new POINT { X = x, Y = y };
        nint hMonitor = NativeMethods.MonitorFromPoint(pt, NativeConstants.MONITOR_DEFAULTTONEAREST);
        return ResolveMonitorFromHandle(hMonitor);
    }

    private MonitorInfo? ResolveMonitorFromHandle(nint hMonitor)
    {
        if (hMonitor == nint.Zero)
        {
            return null;
        }

        var mi = new MONITORINFOEXW
        {
            cbSize = (uint)Marshal.SizeOf<MONITORINFOEXW>(),
            szDevice = string.Empty
        };

        if (!NativeMethods.GetMonitorInfoW(hMonitor, ref mi))
        {
            return null;
        }

        MonitorInfo? cached = FindInCacheByDeviceName(mi.szDevice);
        if (cached is not null)
        {
            return cached;
        }

        // Кэш мог устареть до прихода события смены дисплеев — обновляем один раз.
        InvalidateCache();
        cached = FindInCacheByDeviceName(mi.szDevice);
        if (cached is not null)
        {
            return cached;
        }

        IReadOnlyDictionary<string, string> friendlyNames = BuildDisplayFriendlyNames();
        return BuildMonitorInfo(hMonitor, friendlyNames, fallbackIndex: 1);
    }

    private MonitorInfo? FindInCacheByDeviceName(string deviceName)
    {
        if (string.IsNullOrWhiteSpace(deviceName))
        {
            return null;
        }

        IReadOnlyList<MonitorInfo> monitors = GetMonitors();
        foreach (MonitorInfo monitor in monitors)
        {
            if (string.Equals(monitor.DeviceName, deviceName, StringComparison.OrdinalIgnoreCase))
            {
                return monitor;
            }
        }

        return null;
    }

    private static MonitorInfo? BuildMonitorInfo(
        nint hMonitor,
        IReadOnlyDictionary<string, string> friendlyNames,
        int fallbackIndex)
    {
        var mi = new MONITORINFOEXW
        {
            cbSize = (uint)Marshal.SizeOf<MONITORINFOEXW>(),
            szDevice = string.Empty
        };

        if (!NativeMethods.GetMonitorInfoW(hMonitor, ref mi))
        {
            return null;
        }

        uint dpiX = 96;
        uint dpiY = 96;
        if (NativeMethods.GetDpiForMonitor(hMonitor, NativeConstants.MDT_EFFECTIVE_DPI, out uint x, out uint y) == 0 && x > 0 && y > 0)
        {
            dpiX = x;
            dpiY = y;
        }

        var bounds = WindowRect.FromEdges(mi.rcMonitor.Left, mi.rcMonitor.Top, mi.rcMonitor.Right, mi.rcMonitor.Bottom);
        var workArea = WindowRect.FromEdges(mi.rcWork.Left, mi.rcWork.Top, mi.rcWork.Right, mi.rcWork.Bottom);
        var (deviceId, enumFriendlyName) = ResolveMonitorIdentity(mi.szDevice);

        string friendlyName = string.Empty;
        if (friendlyNames.TryGetValue(mi.szDevice, out string? configName) && !string.IsNullOrWhiteSpace(configName))
        {
            friendlyName = configName;
        }
        else if (!string.IsNullOrWhiteSpace(enumFriendlyName) && !GenericMonitorNames.Contains(enumFriendlyName))
        {
            friendlyName = enumFriendlyName;
        }
        else
        {
            friendlyName = BuildFallbackMonitorName(mi.szDevice, fallbackIndex);
        }

        return new MonitorInfo
        {
            DeviceId = deviceId,
            DeviceName = mi.szDevice,
            FriendlyName = friendlyName,
            Bounds = bounds,
            WorkArea = workArea,
            DpiX = dpiX,
            DpiY = dpiY,
            ScaleFactor = dpiX / 96.0,
            Orientation = bounds.Height > bounds.Width ? MonitorOrientation.Portrait : MonitorOrientation.Landscape,
            IsPrimary = (mi.dwFlags & NativeConstants.MONITORINFOF_PRIMARY) != 0
        };
    }

    private static IReadOnlyDictionary<string, string> BuildDisplayFriendlyNames()
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        if (NativeMethods.GetDisplayConfigBufferSizes(
                NativeConstants.QDC_ONLY_ACTIVE_PATHS,
                out uint pathCount,
                out uint modeCount) != NativeConstants.ERROR_SUCCESS ||
            pathCount == 0)
        {
            return result;
        }

        var paths = new DISPLAYCONFIG_PATH_INFO[pathCount];
        var modes = new DISPLAYCONFIG_MODE_INFO[modeCount];
        if (NativeMethods.QueryDisplayConfig(
                NativeConstants.QDC_ONLY_ACTIVE_PATHS,
                ref pathCount,
                paths,
                ref modeCount,
                modes,
                nint.Zero) != NativeConstants.ERROR_SUCCESS)
        {
            return result;
        }

        int count = (int)Math.Min(pathCount, (uint)paths.Length);
        for (int i = 0; i < count; i++)
        {
            DISPLAYCONFIG_PATH_INFO path = paths[i];

            var sourceName = new DISPLAYCONFIG_SOURCE_DEVICE_NAME
            {
                header = new DISPLAYCONFIG_DEVICE_INFO_HEADER
                {
                    type = NativeConstants.DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME,
                    size = (uint)Marshal.SizeOf<DISPLAYCONFIG_SOURCE_DEVICE_NAME>(),
                    adapterId = path.sourceInfo.adapterId,
                    id = path.sourceInfo.id
                },
                viewGdiDeviceName = string.Empty
            };

            if (NativeMethods.DisplayConfigGetDeviceInfo(ref sourceName) != NativeConstants.ERROR_SUCCESS ||
                string.IsNullOrWhiteSpace(sourceName.viewGdiDeviceName))
            {
                continue;
            }

            var targetName = new DISPLAYCONFIG_TARGET_DEVICE_NAME
            {
                header = new DISPLAYCONFIG_DEVICE_INFO_HEADER
                {
                    type = NativeConstants.DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME,
                    size = (uint)Marshal.SizeOf<DISPLAYCONFIG_TARGET_DEVICE_NAME>(),
                    adapterId = path.targetInfo.adapterId,
                    id = path.targetInfo.id
                },
                monitorFriendlyDeviceName = string.Empty,
                monitorDevicePath = string.Empty
            };

            if (NativeMethods.DisplayConfigGetDeviceInfo(ref targetName) != NativeConstants.ERROR_SUCCESS)
            {
                continue;
            }

            string friendly = targetName.monitorFriendlyDeviceName?.Trim() ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(friendly) && !GenericMonitorNames.Contains(friendly))
            {
                result[sourceName.viewGdiDeviceName.Trim()] = friendly;
            }
        }

        return result;
    }

    private static string BuildFallbackMonitorName(string deviceName, int fallbackIndex)
    {
        const string prefix = @"\\.\DISPLAY";
        if (!string.IsNullOrWhiteSpace(deviceName) &&
            deviceName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
            int.TryParse(deviceName[prefix.Length..], out int displayNum) &&
            displayNum > 0)
        {
            return $"Монитор {displayNum}";
        }

        return $"Монитор {Math.Max(1, fallbackIndex)}";
    }

    private static (string DeviceId, string FriendlyName) ResolveMonitorIdentity(string displayName)
    {
        if (string.IsNullOrWhiteSpace(displayName))
        {
            return (string.Empty, string.Empty);
        }

        string friendlyName = string.Empty;
        string deviceId = string.Empty;

        var monitorDev = new DISPLAY_DEVICEW { cb = (uint)Marshal.SizeOf<DISPLAY_DEVICEW>() };
        if (NativeMethods.EnumDisplayDevicesW(displayName, 0, ref monitorDev, 0))
        {
            friendlyName = monitorDev.DeviceString?.Trim() ?? string.Empty;
            deviceId = monitorDev.DeviceID?.Trim() ?? string.Empty;
        }

        var interfaceDev = new DISPLAY_DEVICEW { cb = (uint)Marshal.SizeOf<DISPLAY_DEVICEW>() };
        if (NativeMethods.EnumDisplayDevicesW(displayName, 0, ref interfaceDev, NativeConstants.EDD_GET_DEVICE_INTERFACE_NAME) &&
            !string.IsNullOrWhiteSpace(interfaceDev.DeviceID))
        {
            deviceId = interfaceDev.DeviceID.Trim();
        }

        return (deviceId, friendlyName);
    }
}
