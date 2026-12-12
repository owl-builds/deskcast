using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using DeskCast.Core.Models;
using DeskCast.Core.Native;
using DeskCast.ViewModels;

namespace DeskCast.Views;

/// <summary>
/// Компактный центрированный оверлей быстрого переключения пресетов (Quick Switcher).
/// </summary>
public partial class QuickSwitcherWindow : Window
{
    private readonly QuickSwitcherViewModel _viewModel;
    private Func<Preset, Task>? _applyPresetCallback;
    private bool _isActivating;
    private bool _allowClose;

    public QuickSwitcherWindow(QuickSwitcherViewModel viewModel)
    {
        _viewModel = viewModel;
        DataContext = viewModel;

        InitializeComponent();

        PreviewKeyDown += OnPreviewKeyDown;
        Deactivated += OnWindowDeactivated;
    }

    public void Configure(Func<Preset, Task> applyPresetCallback)
    {
        _applyPresetCallback = applyPresetCallback;
    }

    public void ShowAndActivate(IEnumerable<Preset> presets, IReadOnlyList<MonitorInfo> monitors, Guid? preferredPresetId = null)
    {
        _viewModel.Refresh(presets, monitors, preferredPresetId);

        _isActivating = true;
        try
        {
            Show();
            nint hwnd = new WindowInteropHelper(this).EnsureHandle();
            PositionOnCursorMonitor(hwnd);
            ForceForegroundActivation(hwnd);

            Activate();
            PresetsListBox.Focus();
            Keyboard.Focus(PresetsListBox);
            if (_viewModel.SelectedItem is not null)
            {
                PresetsListBox.ScrollIntoView(_viewModel.SelectedItem);
            }
        }
        finally
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Input, () => _isActivating = false);
        }
    }

    public void ForceClose()
    {
        _allowClose = true;
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_allowClose)
        {
            e.Cancel = true;
            Hide();
            return;
        }

        base.OnClosing(e);
    }

    private void PositionOnCursorMonitor(nint hwnd)
    {
        if (hwnd == nint.Zero || !NativeMethods.GetCursorPos(out POINT cursor))
        {
            return;
        }

        nint hMonitor = NativeMethods.MonitorFromPoint(cursor, NativeConstants.MONITOR_DEFAULTTONEAREST);
        if (hMonitor == nint.Zero)
        {
            return;
        }

        var mi = new MONITORINFOEXW
        {
            cbSize = (uint)Marshal.SizeOf<MONITORINFOEXW>(),
            szDevice = string.Empty
        };

        if (!NativeMethods.GetMonitorInfoW(hMonitor, ref mi))
        {
            return;
        }

        uint dpiX = 96;
        if (NativeMethods.GetDpiForMonitor(hMonitor, NativeConstants.MDT_EFFECTIVE_DPI, out uint x, out _) == 0 && x > 0)
        {
            dpiX = x;
        }

        double scale = dpiX / 96.0;
        RECT work = mi.rcWork.Width > 0 && mi.rcWork.Height > 0 ? mi.rcWork : mi.rcMonitor;

        int maxW = Math.Max(320, work.Width - 32);
        int maxH = Math.Max(220, work.Height - 32);
        int physW = Math.Min((int)Math.Round(Width * scale), maxW);
        int physH = Math.Min((int)Math.Round(Height * scale), maxH);

        int xPos = work.Left + (work.Width - physW) / 2;
        int yPos = work.Top + (work.Height - physH) / 2;

        NativeMethods.SetWindowPos(
            hwnd,
            NativeConstants.HWND_TOPMOST,
            xPos,
            yPos,
            physW,
            physH,
            NativeConstants.SWP_SHOWWINDOW);
    }

    private static void ForceForegroundActivation(nint hwnd)
    {
        if (hwnd == nint.Zero)
        {
            return;
        }

        nint fgHwnd = NativeMethods.GetForegroundWindow();
        uint fgThread = fgHwnd != nint.Zero ? NativeMethods.GetWindowThreadProcessId(fgHwnd, out _) : 0;
        uint currentThread = NativeMethods.GetCurrentThreadId();
        bool attached = false;

        try
        {
            if (fgThread != 0 && fgThread != currentThread)
            {
                attached = NativeMethods.AttachThreadInput(fgThread, currentThread, true);
            }

            NativeMethods.BringWindowToTop(hwnd);
            NativeMethods.SetForegroundWindow(hwnd);
        }
        finally
        {
            if (attached)
            {
                NativeMethods.AttachThreadInput(fgThread, currentThread, false);
            }
        }
    }

    private async void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape:
                Hide();
                e.Handled = true;
                return;

            case Key.Up:
                _viewModel.MoveSelection(-1);
                ScrollSelectedIntoView();
                e.Handled = true;
                return;

            case Key.Down:
                _viewModel.MoveSelection(1);
                ScrollSelectedIntoView();
                e.Handled = true;
                return;

            case Key.Enter:
                if (_viewModel.SelectedItem is not null)
                {
                    await ApplyAndHideAsync(_viewModel.SelectedItem.Preset);
                }
                e.Handled = true;
                return;
        }

        int? digit = e.Key switch
        {
            >= Key.D1 and <= Key.D9 => e.Key - Key.D0,
            >= Key.NumPad1 and <= Key.NumPad9 => e.Key - Key.NumPad0,
            _ => null
        };

        if (digit.HasValue)
        {
            Preset? preset = _viewModel.GetPresetByNumber(digit.Value);
            if (preset is not null)
            {
                e.Handled = true;
                await ApplyAndHideAsync(preset);
            }
        }
    }

    private void PresetItem_OnMouseEnter(object sender, MouseEventArgs e)
    {
        if (sender is ListBoxItem { DataContext: QuickSwitcherPresetItem item })
        {
            _viewModel.SelectedItem = item;
        }
    }

    private async void PresetItem_OnPreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is ListBoxItem { DataContext: QuickSwitcherPresetItem item })
        {
            e.Handled = true;
            await ApplyAndHideAsync(item.Preset);
        }
    }

    private async Task ApplyAndHideAsync(Preset preset)
    {
        Hide();
        if (_applyPresetCallback is not null)
        {
            await _applyPresetCallback(preset);
        }
    }

    private void ScrollSelectedIntoView()
    {
        if (_viewModel.SelectedItem is not null)
        {
            PresetsListBox.ScrollIntoView(_viewModel.SelectedItem);
        }
    }

    private void OnWindowDeactivated(object? sender, EventArgs e)
    {
        if (!_isActivating && IsVisible)
        {
            Hide();
        }
    }
}
