using System.Runtime.InteropServices;
using System.Windows.Interop;
using DeskCast.Core.Models;
using DeskCast.Core.Native;
using DeskCast.Core.Services.Interfaces;

namespace DeskCast.Core.Services;

/// <summary>
/// Регистрация и обработка глобальных горячих клавиш через выделенное скрытое HwndSource-окно.
/// </summary>
public sealed class HotkeyService : IHotkeyService
{
    private readonly IAppLogger _logger;
    private readonly Dictionary<string, int> _actionToId = new(StringComparer.Ordinal);
    private readonly Dictionary<int, string> _idToAction = new();
    private HwndSource? _hwndSource;
    private int _nextId = 100;
    private bool _disposed;

    public event Action<string>? HotkeyPressed;

    public HotkeyService(IAppLogger logger)
    {
        _logger = logger;
    }

    public void Initialize()
    {
        if (_hwndSource is not null)
        {
            return;
        }

        var parameters = new HwndSourceParameters("DeskCast_HotkeySink")
        {
            Width = 0,
            Height = 0,
            WindowStyle = 0,
            ExtendedWindowStyle = 0
        };

        _hwndSource = new HwndSource(parameters);
        _hwndSource.AddHook(WndProc);
    }

    public bool Register(string actionId, HotkeyBinding binding, out string? errorMessage)
    {
        errorMessage = null;
        if (!binding.IsValid)
        {
            return false;
        }

        if (_hwndSource is null)
        {
            Initialize();
        }

        Unregister(actionId);

        int id = _nextId++;
        uint mods = (uint)binding.Modifiers | NativeConstants.MOD_NOREPEAT;

        if (!NativeMethods.RegisterHotKey(_hwndSource!.Handle, id, mods, (uint)binding.VirtualKey))
        {
            int err = Marshal.GetLastWin32Error();
            errorMessage = err == 1409
                ? $"Комбинация {binding.DisplayText} уже занята другим приложением."
                : $"Не удалось зарегистрировать {binding.DisplayText} (код {err}).";
            _logger.Warn(errorMessage);
            return false;
        }

        _actionToId[actionId] = id;
        _idToAction[id] = actionId;
        return true;
    }

    public void Unregister(string actionId)
    {
        if (_hwndSource is null || !_actionToId.TryGetValue(actionId, out int id))
        {
            return;
        }

        NativeMethods.UnregisterHotKey(_hwndSource.Handle, id);
        _actionToId.Remove(actionId);
        _idToAction.Remove(id);
    }

    public void UnregisterAll()
    {
        if (_hwndSource is null)
        {
            _actionToId.Clear();
            _idToAction.Clear();
            return;
        }

        foreach (int id in _idToAction.Keys.ToArray())
        {
            NativeMethods.UnregisterHotKey(_hwndSource.Handle, id);
        }

        _actionToId.Clear();
        _idToAction.Clear();
    }

    private nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == NativeConstants.WM_HOTKEY)
        {
            int id = wParam.ToInt32();
            if (_idToAction.TryGetValue(id, out string? actionId))
            {
                handled = true;
                HotkeyPressed?.Invoke(actionId);
            }
        }

        return nint.Zero;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        UnregisterAll();
        if (_hwndSource is not null)
        {
            _hwndSource.RemoveHook(WndProc);
            _hwndSource.Dispose();
            _hwndSource = null;
        }
    }
}
