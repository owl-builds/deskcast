using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using DeskCast.Core.Models;
using DeskCast.Core.Native;
using DeskCast.Core.Services.Interfaces;

namespace DeskCast.Views;

/// <summary>
/// Компактная неактивируемая кнопка-оверлей для переноса активного окна на другой монитор.
/// </summary>
public partial class TitleButtonWindow : Window, ITitleButtonView
{
    private static readonly SolidColorBrush DarkIconBrush = CreateFrozenBrush(Color.FromArgb(0xE6, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush DarkHoverBrush = CreateFrozenBrush(Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush DarkPressedBrush = CreateFrozenBrush(Color.FromArgb(0x42, 0xFF, 0xFF, 0xFF));

    private static readonly SolidColorBrush LightIconBrush = CreateFrozenBrush(Color.FromArgb(0xCC, 0x11, 0x18, 0x27));
    private static readonly SolidColorBrush LightHoverBrush = CreateFrozenBrush(Color.FromArgb(0x1A, 0x00, 0x00, 0x00));
    private static readonly SolidColorBrush LightPressedBrush = CreateFrozenBrush(Color.FromArgb(0x2E, 0x00, 0x00, 0x00));

    private bool _allowClose;
    private nint _hwnd;
    private HwndSource? _hwndSource;
    private string _currentProcessName = string.Empty;
    private bool _isLightBackground;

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
            NativeWindowOverlayHelper.ApplyNoActivateStyle(_hwnd);
            _hwndSource = HwndSource.FromHwnd(_hwnd);
            _hwndSource?.AddHook(WndProc);
        }
    }

    public void PositionOverTarget(WindowRect rectPx, nint targetHwnd, string processName, bool isLightBackground = false)
    {
        _currentProcessName = processName;
        ApplyContrastBrushes(isLightBackground);

        bool wasHidden = !IsVisible;
        if (_hwnd == nint.Zero)
        {
            _hwnd = new WindowInteropHelper(this).EnsureHandle();
            NativeWindowOverlayHelper.ApplyNoActivateStyle(_hwnd);
        }

        if (wasHidden)
        {
            Show();
            UpdateLayout();
        }

        if (!NativeWindowOverlayHelper.TryPositionTitleButtonOverTarget(_hwnd, targetHwnd, rectPx))
        {
            HideButton();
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

    private nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == NativeConstants.WM_MOUSEACTIVATE)
        {
            handled = true;
            return (nint)NativeConstants.MA_NOACTIVATE;
        }

        return nint.Zero;
    }

    private void ApplyContrastBrushes(bool isLightBackground)
    {
        if (_isLightBackground == isLightBackground && SwapIcon.Foreground is not null)
        {
            return;
        }

        _isLightBackground = isLightBackground;
        SwapIcon.Foreground = isLightBackground ? LightIconBrush : DarkIconBrush;
        if (RootBorder.IsMouseOver)
        {
            RootBorder.Background = isLightBackground ? LightHoverBrush : DarkHoverBrush;
        }
    }

    private void RootBorder_OnMouseEnter(object sender, MouseEventArgs e)
    {
        RootBorder.Background = _isLightBackground ? LightHoverBrush : DarkHoverBrush;
    }

    private void RootBorder_OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        RootBorder.Background = _isLightBackground ? LightPressedBrush : DarkPressedBrush;
    }

    private void RootBorder_OnMouseLeave(object sender, MouseEventArgs e)
    {
        RootBorder.Background = Brushes.Transparent;
    }

    private void RootBorder_OnMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        RootBorder.Background = RootBorder.IsMouseOver
            ? (_isLightBackground ? LightHoverBrush : DarkHoverBrush)
            : Brushes.Transparent;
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
            NativeWindowOverlayHelper.SafeBringToFront(_hwnd, bringToTop: false);
        }

        ButtonContextMenu.PlacementTarget = RootBorder;
        ButtonContextMenu.Placement = PlacementMode.MousePoint;
        ButtonContextMenu.IsOpen = true;
    }

    private void ExcludeProcessMenuItem_OnClick(object sender, RoutedEventArgs e)
    {
        ExcludeCurrentProcessRequested?.Invoke();
    }

    private static SolidColorBrush CreateFrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
