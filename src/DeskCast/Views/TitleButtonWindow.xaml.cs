using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using DeskCast.Core.Models;
using DeskCast.Core.Native;

namespace DeskCast.Views;

/// <summary>
/// Компактная неактивируемая кнопка-оверлей для переноса активного окна на другой монитор.
/// </summary>
public partial class TitleButtonWindow : Window
{
    private bool _allowClose;
    private nint _hwnd;
    private HwndSource? _hwndSource;
    private string _currentProcessName = string.Empty;

    public nint Handle => _hwnd;

    public event Action? TransferRequested;
    public event Action? ExcludeCurrentProcessRequested;

    public TitleButtonWindow()
    {
        InitializeComponent();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        if (_hwnd != nint.Zero)
        {
            ApplyOverlayExStyles();
            _hwndSource = HwndSource.FromHwnd(_hwnd);
            _hwndSource?.AddHook(WndProc);
        }
    }

    private void ApplyOverlayExStyles()
    {
        if (_hwnd == nint.Zero)
        {
            return;
        }

        long exStyle = NativeMethods.GetWindowLongPtrW(_hwnd, NativeConstants.GWL_EXSTYLE).ToInt64();
        exStyle |= NativeConstants.WS_EX_NOACTIVATE | NativeConstants.WS_EX_TOOLWINDOW;
        exStyle &= ~NativeConstants.WS_EX_TOPMOST;
        NativeMethods.SetWindowLongPtrW(_hwnd, NativeConstants.GWL_EXSTYLE, (nint)exStyle);
    }

    public void PositionOverTarget(WindowRect rectPx, nint targetHwnd, string processName)
    {
        _currentProcessName = processName;

        bool wasHidden = !IsVisible;
        if (_hwnd == nint.Zero)
        {
            _hwnd = new WindowInteropHelper(this).EnsureHandle();
            ApplyOverlayExStyles();
        }

        if (wasHidden)
        {
            Show();
            UpdateLayout();
        }

        if (_hwnd == nint.Zero || targetHwnd == nint.Zero || !NativeMethods.IsWindow(targetHwnd))
        {
            return;
        }

        bool targetIsTopmost = IsTopmostWindow(targetHwnd);
        bool btnIsTopmost = IsTopmostWindow(_hwnd);

        uint flags = NativeConstants.SWP_NOACTIVATE | NativeConstants.SWP_NOOWNERZORDER | NativeConstants.SWP_SHOWWINDOW;
        nint insertAfter;

        if (!targetIsTopmost)
        {
            if (btnIsTopmost)
            {
                NativeMethods.SetWindowPos(
                    _hwnd,
                    NativeConstants.HWND_NOTOPMOST,
                    0,
                    0,
                    0,
                    0,
                    NativeConstants.SWP_NOMOVE | NativeConstants.SWP_NOSIZE | NativeConstants.SWP_NOACTIVATE | NativeConstants.SWP_NOOWNERZORDER);
            }

            nint prevVisibleSameLayer = FindPreviousVisibleWindowInSameLayer(targetHwnd, expectTopmost: false);
            insertAfter = prevVisibleSameLayer != nint.Zero ? prevVisibleSameLayer : NativeConstants.HWND_TOP;
        }
        else
        {
            nint prevVisibleTopmost = FindPreviousVisibleWindowInSameLayer(targetHwnd, expectTopmost: true);
            insertAfter = prevVisibleTopmost != nint.Zero ? prevVisibleTopmost : NativeConstants.HWND_TOPMOST;
        }

        NativeMethods.SetWindowPos(
            _hwnd,
            insertAfter,
            rectPx.Left,
            rectPx.Top,
            rectPx.Width,
            rectPx.Height,
            flags);

        // Страховка: если после SetWindowPos кнопка всё же оказалась ниже целевого окна,
        // поднимаем её поверх него нативно (для non-topmost через кратковременный HWND_TOPMOST -> HWND_NOTOPMOST).
        if (IsWindowAbove(targetHwnd, _hwnd))
        {
            if (targetIsTopmost)
            {
                NativeMethods.SetWindowPos(
                    _hwnd,
                    NativeConstants.HWND_TOPMOST,
                    rectPx.Left,
                    rectPx.Top,
                    rectPx.Width,
                    rectPx.Height,
                    flags);
            }
            else
            {
                NativeMethods.SetWindowPos(
                    _hwnd,
                    NativeConstants.HWND_TOPMOST,
                    rectPx.Left,
                    rectPx.Top,
                    rectPx.Width,
                    rectPx.Height,
                    flags);
                NativeMethods.SetWindowPos(
                    _hwnd,
                    NativeConstants.HWND_NOTOPMOST,
                    0,
                    0,
                    0,
                    0,
                    NativeConstants.SWP_NOMOVE | NativeConstants.SWP_NOSIZE | NativeConstants.SWP_NOACTIVATE | NativeConstants.SWP_NOOWNERZORDER);
            }
        }
    }

    public void HideButton()
    {
        if (ButtonContextMenu.IsOpen)
        {
            ButtonContextMenu.IsOpen = false;
        }

        if (IsVisible)
        {
            Hide();
        }
    }

    public void ForceClose()
    {
        _allowClose = true;
        _hwndSource?.RemoveHook(WndProc);
        _hwndSource = null;
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_allowClose)
        {
            e.Cancel = true;
            HideButton();
            return;
        }

        base.OnClosing(e);
    }

    private nint FindPreviousVisibleWindowInSameLayer(nint targetHwnd, bool expectTopmost)
    {
        nint cur = targetHwnd;
        for (int i = 0; i < 32; i++)
        {
            cur = NativeMethods.GetWindow(cur, NativeConstants.GW_HWNDPREV);
            if (cur == nint.Zero)
            {
                return nint.Zero;
            }

            if (cur == _hwnd || !NativeMethods.IsWindowVisible(cur))
            {
                continue;
            }

            if (IsTopmostWindow(cur) == expectTopmost)
            {
                return cur;
            }
        }

        return nint.Zero;
    }

    private static bool IsTopmostWindow(nint hwnd)
    {
        long exStyle = NativeMethods.GetWindowLongPtrW(hwnd, NativeConstants.GWL_EXSTYLE).ToInt64();
        return (exStyle & NativeConstants.WS_EX_TOPMOST) != 0;
    }

    private static bool IsWindowAbove(nint candidateAbove, nint candidateBelow)
    {
        nint cur = candidateBelow;
        for (int i = 0; i < 512; i++)
        {
            cur = NativeMethods.GetWindow(cur, NativeConstants.GW_HWNDPREV);
            if (cur == nint.Zero)
            {
                return false;
            }

            if (cur == candidateAbove)
            {
                return true;
            }
        }

        return false;
    }

    private nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == NativeConstants.WM_MOUSEACTIVATE)
        {
            handled = true;
            return (nint)NativeConstants.MA_NOACTIVATE;
        }

        return nint.Zero;
    }

    private void RootBorder_OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        RootBorder.Background = new SolidColorBrush(Color.FromArgb(0x4C, 0xFF, 0xFF, 0xFF));
    }

    private void RootBorder_OnMouseLeave(object sender, MouseEventArgs e)
    {
        RootBorder.ClearValue(Border.BackgroundProperty);
    }

    private void RootBorder_OnMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        RootBorder.ClearValue(Border.BackgroundProperty);
        TransferRequested?.Invoke();
    }

    private void RootBorder_OnMouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;

        string label = string.IsNullOrWhiteSpace(_currentProcessName)
            ? "этой программы"
            : _currentProcessName;
        ExcludeProcessMenuItem.Header = $"Скрыть для {label}";

        if (_hwnd != nint.Zero)
        {
            NativeMethods.SetForegroundWindow(_hwnd);
        }

        ButtonContextMenu.PlacementTarget = RootBorder;
        ButtonContextMenu.Placement = PlacementMode.MousePoint;
        ButtonContextMenu.IsOpen = true;
    }

    private void ExcludeProcessMenuItem_OnClick(object sender, RoutedEventArgs e)
    {
        ExcludeCurrentProcessRequested?.Invoke();
    }
}
