using DeskCast.Core.Native;
using DeskCast.Core.Services.Interfaces;

namespace DeskCast.Core.Services;

/// <summary>
/// Централизованный монитор системных событий окон на базе SetWinEventHook (WINEVENT_OUTOFCONTEXT).
/// </summary>
public sealed class WindowEventMonitorService : IWindowEventMonitorService
{
    private readonly IUiDispatcher _uiDispatcher;
    private readonly IAppLogger _logger;
    private readonly WinEventDelegate _winEventDelegate;
    private readonly List<nint> _hookHandles = [];
    private readonly HashSet<nint> _ignoredWindows = [];
    private readonly object _sync = new();

    private int _acquireCount;
    private bool _hooksInstalled;
    private bool _disposed;
    private nint _trackedLocationHwnd;
    private nint _pendingLocationHwnd;
    private bool _locationDispatchPending;

    private static readonly uint CurrentProcessId = (uint)Environment.ProcessId;

    public event Action<nint>? ForegroundChanged;
    public event Action? MenuStarted;
    public event Action? MenuEnded;
    public event Action<nint>? MoveSizeStarted;
    public event Action<nint>? MoveSizeEnded;
    public event Action<nint>? WindowLocationChanged;
    public event Action<nint>? WindowMinimized;
    public event Action<nint>? WindowRestored;
    public event Action<nint>? WindowDestroyed;
    public event Action<nint, bool>? WindowCloakChanged;

    public nint TrackedLocationHwnd
    {
        get => Volatile.Read(ref _trackedLocationHwnd);
        set => Volatile.Write(ref _trackedLocationHwnd, value);
    }

    public WindowEventMonitorService(IUiDispatcher uiDispatcher, IAppLogger logger)
    {
        _uiDispatcher = uiDispatcher;
        _logger = logger;
        _winEventDelegate = OnWinEvent;
    }

    public void Acquire()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _acquireCount++;
            if (_acquireCount == 1 && !_hooksInstalled)
            {
                _uiDispatcher.Invoke(InstallHooks);
            }
        }
    }

    public void Release()
    {
        lock (_sync)
        {
            if (_acquireCount <= 0)
            {
                return;
            }

            _acquireCount--;
            if (_acquireCount == 0 && _hooksInstalled)
            {
                _uiDispatcher.Invoke(UninstallHooks);
            }
        }
    }

    public void RegisterIgnoredWindow(nint hwnd)
    {
        if (hwnd == nint.Zero)
        {
            return;
        }

        lock (_sync)
        {
            _ignoredWindows.Add(hwnd);
        }
    }

    public void UnregisterIgnoredWindow(nint hwnd)
    {
        if (hwnd == nint.Zero)
        {
            return;
        }

        lock (_sync)
        {
            _ignoredWindows.Remove(hwnd);
        }
    }

    private void InstallHooks()
    {
        lock (_sync)
        {
            if (_disposed || _hooksInstalled || _acquireCount <= 0)
            {
                return;
            }

            TryAddHook(NativeConstants.EVENT_SYSTEM_FOREGROUND, NativeConstants.EVENT_SYSTEM_MINIMIZEEND);
            TryAddHook(NativeConstants.EVENT_OBJECT_DESTROY, NativeConstants.EVENT_OBJECT_DESTROY);
            TryAddHook(NativeConstants.EVENT_OBJECT_LOCATIONCHANGE, NativeConstants.EVENT_OBJECT_LOCATIONCHANGE);
            TryAddHook(NativeConstants.EVENT_OBJECT_CLOAKED, NativeConstants.EVENT_OBJECT_UNCLOAKED);

            _hooksInstalled = _hookHandles.Count > 0;
            if (_hooksInstalled)
            {
                _logger.Info($"Установлены хуки WindowEventMonitorService ({_hookHandles.Count}).");
            }
            else
            {
                _logger.Warn("Не удалось установить ни одного хука SetWinEventHook.");
            }
        }
    }

    private void TryAddHook(uint eventMin, uint eventMax)
    {
        nint hook = NativeMethods.SetWinEventHook(
            eventMin,
            eventMax,
            nint.Zero,
            _winEventDelegate,
            0,
            0,
            NativeConstants.WINEVENT_OUTOFCONTEXT);

        if (hook != nint.Zero)
        {
            _hookHandles.Add(hook);
        }
        else
        {
            _logger.Warn($"SetWinEventHook(0x{eventMin:X}..0x{eventMax:X}) вернул 0.");
        }
    }

    private void UninstallHooks()
    {
        lock (_sync)
        {
            if (_hookHandles.Count == 0)
            {
                _hooksInstalled = false;
                return;
            }

            foreach (nint hook in _hookHandles)
            {
                if (hook != nint.Zero)
                {
                    NativeMethods.UnhookWinEvent(hook);
                }
            }

            _hookHandles.Clear();
            _hooksInstalled = false;
            _locationDispatchPending = false;
            _pendingLocationHwnd = nint.Zero;
            _logger.Info("Хуки WindowEventMonitorService сняты.");
        }
    }

    private void OnWinEvent(
        nint hWinEventHook,
        uint eventType,
        nint hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime)
    {
        if (_disposed || hwnd == nint.Zero)
        {
            return;
        }

        if (eventType is NativeConstants.EVENT_SYSTEM_MENUSTART
            or NativeConstants.EVENT_SYSTEM_MENUPOPUPSTART
            or NativeConstants.EVENT_SYSTEM_MENUEND
            or NativeConstants.EVENT_SYSTEM_MENUPOPUPEND)
        {
            NativeMethods.GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == CurrentProcessId)
            {
                return;
            }

            lock (_sync)
            {
                if (_ignoredWindows.Contains(hwnd))
                {
                    return;
                }
            }

            if (eventType is NativeConstants.EVENT_SYSTEM_MENUSTART or NativeConstants.EVENT_SYSTEM_MENUPOPUPSTART)
            {
                MenuStarted?.Invoke();
            }
            else
            {
                MenuEnded?.Invoke();
            }

            return;
        }

        if (idObject != NativeConstants.OBJID_WINDOW || idChild != NativeConstants.CHILDID_SELF)
        {
            return;
        }

        // Отсекаем LOCATIONCHANGE фоновых окон максимально дёшево до захвата lock и Dispatcher.
        if (eventType == NativeConstants.EVENT_OBJECT_LOCATIONCHANGE)
        {
            nint tracked = Volatile.Read(ref _trackedLocationHwnd);
            if (tracked == nint.Zero || hwnd != tracked)
            {
                return;
            }
        }

        lock (_sync)
        {
            if (_ignoredWindows.Contains(hwnd))
            {
                return;
            }
        }

        switch (eventType)
        {
            case NativeConstants.EVENT_SYSTEM_FOREGROUND:
                ForegroundChanged?.Invoke(hwnd);
                break;

            case NativeConstants.EVENT_SYSTEM_MOVESIZESTART:
                MoveSizeStarted?.Invoke(hwnd);
                break;

            case NativeConstants.EVENT_SYSTEM_MOVESIZEEND:
                MoveSizeEnded?.Invoke(hwnd);
                break;

            case NativeConstants.EVENT_SYSTEM_MINIMIZESTART:
                WindowMinimized?.Invoke(hwnd);
                break;

            case NativeConstants.EVENT_SYSTEM_MINIMIZEEND:
                WindowRestored?.Invoke(hwnd);
                break;

            case NativeConstants.EVENT_OBJECT_DESTROY:
                WindowDestroyed?.Invoke(hwnd);
                break;

            case NativeConstants.EVENT_OBJECT_CLOAKED:
                WindowCloakChanged?.Invoke(hwnd, true);
                break;

            case NativeConstants.EVENT_OBJECT_UNCLOAKED:
                WindowCloakChanged?.Invoke(hwnd, false);
                break;

            case NativeConstants.EVENT_OBJECT_LOCATIONCHANGE:
                ScheduleCoalescedLocationChange(hwnd);
                break;
        }
    }

    private void ScheduleCoalescedLocationChange(nint hwnd)
    {
        lock (_sync)
        {
            _pendingLocationHwnd = hwnd;
            if (_locationDispatchPending)
            {
                return;
            }

            _locationDispatchPending = true;
        }

        _uiDispatcher.BeginInvokeRender(() =>
        {
            nint targetHwnd;
            lock (_sync)
            {
                _locationDispatchPending = false;
                targetHwnd = _pendingLocationHwnd;
                _pendingLocationHwnd = nint.Zero;
            }

            if (!_disposed && targetHwnd != nint.Zero && targetHwnd == Volatile.Read(ref _trackedLocationHwnd))
            {
                WindowLocationChanged?.Invoke(targetHwnd);
            }
        });
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _acquireCount = 0;
            Volatile.Write(ref _trackedLocationHwnd, nint.Zero);
        }

        _uiDispatcher.Invoke(UninstallHooks);
    }
}
