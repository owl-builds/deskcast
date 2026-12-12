using System.IO;
using System.Runtime.InteropServices;
using DeskCast.Core.Models;
using DeskCast.Core.Native;
using DeskCast.Core.Services.Interfaces;

namespace DeskCast.Core.Services;

/// <summary>
/// Перечисление и фильтрация окон верхнего уровня с поддержкой DWM, UIPI и UWP/Store.
/// </summary>
public sealed class WindowEnumerator : IWindowEnumerator
{
    private static readonly HashSet<string> ExcludedClassNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman",
        "WorkerW",
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
        "Windows.UI.Core.CoreWindow",
        "MultitaskingViewFrame",
        "ForegroundStaging",
        "ApplicationManager_DesktopShellWindow"
    };

    private readonly IMonitorService _monitorService;
    private readonly IAppLogger _logger;
    private readonly int _currentProcessId = Environment.ProcessId;

    public WindowEnumerator(IMonitorService monitorService, IAppLogger logger)
    {
        _monitorService = monitorService;
        _logger = logger;
    }

    public IReadOnlyList<OpenWindowInfo> GetOpenWindows(bool includeMinimized = false)
    {
        var monitors = _monitorService.GetMonitors();
        var collected = new List<OpenWindowInfo>();
        var orderByKey = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var explorerPaths = new Lazy<IReadOnlyDictionary<nint, IReadOnlyList<ExplorerTabEntry>>>(
            () => ShellExplorerResolver.GetExplorerPaths(_logger));

        NativeMethods.EnumWindows((hwnd, _) =>
        {
            if (!TryInspectWindow(hwnd, includeMinimized, monitors, orderByKey, explorerPaths, collected.Count, out var info))
            {
                return true;
            }

            collected.Add(info!);
            return true;
        }, nint.Zero);

        return collected;
    }

    public Preset CapturePreset(string name)
    {
        // При снятии снапшота свёрнутые окна исключаются (includeMinimized: false).
        var openWindows = GetOpenWindows(includeMinimized: false);
        foreach (OpenWindowInfo w in openWindows)
        {
            if (string.Equals(w.ClassName, "CabinetWClass", StringComparison.OrdinalIgnoreCase))
            {
                _logger.Info($"Захвачено окно Проводника: ExplorerPath='{w.ExplorerPath ?? "<не определён>"}', Title='{w.Title}'.");
            }
        }

        var snapshots = openWindows.Select(w => new WindowSnapshot
        {
            Id = Guid.NewGuid(),
            IsEnabled = true,
            ProcessName = w.ProcessName,
            ProcessPath = w.ProcessPath,
            AppUserModelId = w.AppUserModelId,
            ExplorerPath = w.ExplorerPath,
            ProcessProfile = w.ProcessProfile,
            ClassName = w.ClassName,
            Title = w.Title,
            TitleMatchPattern = WindowTitleAnalyzer.ExtractContextPattern(w.Title, w.ProcessName),
            MatchOrder = w.MatchOrder,
            ZOrder = w.ZOrder,
            IsPrivateWindow = w.IsPrivateWindow,
            WindowState = w.IsMaximized ? SavedWindowState.Maximized : SavedWindowState.Normal,
            MonitorDeviceId = w.MonitorDeviceId,
            MonitorDeviceName = w.MonitorDeviceName,
            MonitorOrientation = w.MonitorOrientation,
            MonitorWidth = w.MonitorWidth,
            MonitorHeight = w.MonitorHeight,
            VisibleBounds = w.VisibleBounds.Clone()
        }).ToList();

        return new Preset
        {
            Id = Guid.NewGuid(),
            Name = string.IsNullOrWhiteSpace(name) ? "Новый пресет" : name.Trim(),
            ExtraWindowsPolicy = ExtraWindowsPolicy.Keep,
            CreatedAtUtc = DateTime.UtcNow,
            UpdatedAtUtc = DateTime.UtcNow,
            Windows = snapshots
        };
    }

    private bool TryInspectWindow(
        nint hwnd,
        bool includeMinimized,
        IReadOnlyList<MonitorInfo> monitors,
        Dictionary<string, int> orderByKey,
        Lazy<IReadOnlyDictionary<nint, IReadOnlyList<ExplorerTabEntry>>> explorerPaths,
        int zOrder,
        out OpenWindowInfo? windowInfo)
    {
        windowInfo = null;

        if (!NativeMethods.IsWindowVisible(hwnd))
        {
            return false;
        }

        bool isMinimized = NativeMethods.IsIconic(hwnd);
        if (!includeMinimized && isMinimized)
        {
            return false;
        }

        int titleLength = NativeMethods.GetWindowTextLengthW(hwnd);
        if (titleLength <= 0)
        {
            return false;
        }

        long exStyle = NativeMethods.GetWindowLongPtrW(hwnd, NativeConstants.GWL_EXSTYLE).ToInt64();
        bool isAppWindow = (exStyle & NativeConstants.WS_EX_APPWINDOW) != 0;
        bool isToolWindow = (exStyle & NativeConstants.WS_EX_TOOLWINDOW) != 0;
        bool isNoActivate = (exStyle & NativeConstants.WS_EX_NOACTIVATE) != 0;

        if ((isToolWindow && !isAppWindow) || isNoActivate)
        {
            return false;
        }

        if (NativeMethods.GetWindow(hwnd, NativeConstants.GW_OWNER) != nint.Zero && !isAppWindow)
        {
            return false;
        }

        if (NativeMethods.DwmGetWindowAttribute(hwnd, NativeConstants.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 &&
            cloaked != 0)
        {
            return false;
        }

        string className = GetClassName(hwnd);
        if (string.IsNullOrEmpty(className) || ExcludedClassNames.Contains(className))
        {
            return false;
        }

        NativeMethods.GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == 0 || pid == _currentProcessId)
        {
            return false;
        }

        string title = GetWindowTitle(hwnd, titleLength);
        if (string.IsNullOrWhiteSpace(title))
        {
            return false;
        }

        // Поддержка UWP/Store-окон, размещённых внутри ApplicationFrameWindow.
        uint targetPid = pid;
        string? appUserModelId = null;
        if (string.Equals(className, "ApplicationFrameWindow", StringComparison.Ordinal))
        {
            nint coreHwnd = FindChildCoreWindow(hwnd);
            if (coreHwnd == nint.Zero)
            {
                return false;
            }

            NativeMethods.GetWindowThreadProcessId(coreHwnd, out uint corePid);
            if (corePid != 0 && corePid != pid)
            {
                targetPid = corePid;
                appUserModelId = GetAppUserModelId(targetPid);
            }
        }

        var (processPath, isElevated) = InspectProcess(targetPid);
        if (string.IsNullOrWhiteSpace(processPath) && string.IsNullOrWhiteSpace(appUserModelId))
        {
            return false;
        }

        if (!WindowInspector.TryGetOpaqueBounds(hwnd, out WindowRect rawBounds, out _, out _, out WindowRect visibleBounds))
        {
            return false;
        }

        if (!includeMinimized && visibleBounds.IsEmpty)
        {
            return false;
        }

        MonitorInfo? monitor = FindMonitorForHwnd(hwnd, monitors);
        string processName = !string.IsNullOrWhiteSpace(processPath)
            ? Path.GetFileNameWithoutExtension(processPath)
            : title;

        string orderKey = !string.IsNullOrWhiteSpace(appUserModelId) ? appUserModelId : processPath;
        int matchOrder = orderByKey.TryGetValue(orderKey, out int currentOrder) ? currentOrder : 0;
        orderByKey[orderKey] = matchOrder + 1;

        string? explorerPath = string.Equals(className, "CabinetWClass", StringComparison.OrdinalIgnoreCase)
            ? ShellExplorerResolver.ResolvePathForWindow(explorerPaths.Value, hwnd, title)
            : null;

        string? processProfile = null;
        bool isPrivateWindow = false;
        if (WindowTitleAnalyzer.IsBrowserProcess(processName))
        {
            string? commandLine = !isElevated
                ? ProcessCommandLineReader.TryReadCommandLine(targetPid, _logger)
                : null;
            processProfile = WindowTitleAnalyzer.ExtractBrowserProfile(commandLine);
            isPrivateWindow = WindowTitleAnalyzer.DetectPrivateWindow(title, commandLine);
        }

        windowInfo = new OpenWindowInfo
        {
            Hwnd = hwnd,
            ProcessId = targetPid,
            ProcessName = processName,
            ProcessPath = processPath,
            AppUserModelId = appUserModelId,
            ExplorerPath = explorerPath,
            ProcessProfile = processProfile,
            ClassName = className,
            Title = title,
            IsMaximized = NativeMethods.IsZoomed(hwnd),
            IsMinimized = isMinimized,
            IsElevated = isElevated,
            VisibleBounds = visibleBounds,
            RawBounds = rawBounds,
            MonitorDeviceId = monitor?.DeviceId ?? string.Empty,
            MonitorDeviceName = monitor?.DeviceName ?? string.Empty,
            MonitorOrientation = monitor?.Orientation ?? MonitorOrientation.Landscape,
            MonitorWidth = monitor?.Bounds.Width ?? 0,
            MonitorHeight = monitor?.Bounds.Height ?? 0,
            MatchOrder = matchOrder,
            ZOrder = zOrder,
            IsPrivateWindow = isPrivateWindow
        };

        return true;
    }

    private static nint FindChildCoreWindow(nint parentHwnd)
    {
        nint found = nint.Zero;
        NativeMethods.EnumChildWindows(parentHwnd, (childHwnd, _) =>
        {
            string childClass = GetClassName(childHwnd);
            if (string.Equals(childClass, "Windows.UI.Core.CoreWindow", StringComparison.Ordinal))
            {
                found = childHwnd;
                return false;
            }

            return true;
        }, nint.Zero);
        return found;
    }

    private static string? GetAppUserModelId(uint pid)
    {
        using SafeKernelHandle hProcess = NativeMethods.OpenProcess(NativeConstants.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (hProcess.IsInvalid)
        {
            return null;
        }

        uint length = 256;
        char[] buffer = new char[length];
        int res = NativeMethods.GetApplicationUserModelId(hProcess, ref length, buffer);
        if (res == NativeConstants.ERROR_INSUFFICIENT_BUFFER && length > 0)
        {
            buffer = new char[length];
            res = NativeMethods.GetApplicationUserModelId(hProcess, ref length, buffer);
        }

        if (res != NativeConstants.ERROR_SUCCESS || length <= 1)
        {
            return null;
        }

        return new string(buffer, 0, (int)length - 1).TrimEnd('\0');
    }

    private static (string ProcessPath, bool IsElevated) InspectProcess(uint pid)
    {
        using SafeKernelHandle hProcess = NativeMethods.OpenProcess(NativeConstants.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (hProcess.IsInvalid)
        {
            int err = Marshal.GetLastWin32Error();
            return (string.Empty, err == NativeConstants.ERROR_ACCESS_DENIED);
        }

        string path = string.Empty;
        uint capacity = 1024;
        char[] buffer = new char[capacity];
        if (NativeMethods.QueryFullProcessImageNameW(hProcess, 0, buffer, ref capacity) && capacity > 0)
        {
            path = new string(buffer, 0, (int)capacity);
        }

        bool isElevated = false;
        if (NativeMethods.OpenProcessToken(hProcess, NativeConstants.TOKEN_QUERY, out SafeKernelHandle hToken))
        {
            using (hToken)
            {
                if (NativeMethods.GetTokenInformation(
                        hToken,
                        NativeConstants.TokenElevation,
                        out TOKEN_ELEVATION elevation,
                        (uint)Marshal.SizeOf<TOKEN_ELEVATION>(),
                        out _))
                {
                    isElevated = elevation.TokenIsElevated != 0;
                }
            }
        }
        else if (Marshal.GetLastWin32Error() == NativeConstants.ERROR_ACCESS_DENIED)
        {
            isElevated = true;
        }

        return (path, isElevated);
    }

    private static MonitorInfo? FindMonitorForHwnd(nint hwnd, IReadOnlyList<MonitorInfo> monitors)
    {
        nint hMonitor = NativeMethods.MonitorFromWindow(hwnd, NativeConstants.MONITOR_DEFAULTTONEAREST);
        if (hMonitor == nint.Zero || monitors.Count == 0)
        {
            return monitors.FirstOrDefault(m => m.IsPrimary) ?? monitors.FirstOrDefault();
        }

        var mi = new MONITORINFOEXW
        {
            cbSize = (uint)Marshal.SizeOf<MONITORINFOEXW>(),
            szDevice = string.Empty
        };

        if (NativeMethods.GetMonitorInfoW(hMonitor, ref mi))
        {
            var match = monitors.FirstOrDefault(m =>
                string.Equals(m.DeviceName, mi.szDevice, StringComparison.OrdinalIgnoreCase));
            if (match is not null)
            {
                return match;
            }
        }

        return monitors.FirstOrDefault(m => m.IsPrimary) ?? monitors[0];
    }

    private static string GetWindowTitle(nint hwnd, int expectedLength)
    {
        char[] buffer = new char[expectedLength + 2];
        int copied = NativeMethods.GetWindowTextW(hwnd, buffer, buffer.Length);
        return copied > 0 ? new string(buffer, 0, copied) : string.Empty;
    }

    private static string GetClassName(nint hwnd)
    {
        char[] buffer = new char[256];
        int copied = NativeMethods.GetClassNameW(hwnd, buffer, buffer.Length);
        return copied > 0 ? new string(buffer, 0, copied) : string.Empty;
    }
}
