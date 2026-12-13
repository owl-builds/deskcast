using System.ComponentModel;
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
            NativeWindowOverlayHelper.PositionOnCursorMonitor(hwnd, Width, Height);
            NativeWindowOverlayHelper.SafeBringToFront(hwnd);

            Activate();
            SearchBox.Focus();
            Keyboard.Focus(SearchBox);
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

        if (string.IsNullOrEmpty(_viewModel.SearchQuery) && Keyboard.Modifiers == ModifierKeys.None)
        {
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
