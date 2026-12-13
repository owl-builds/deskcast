using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using DeskCast.Core.Models;
using DeskCast.ViewModels;

namespace DeskCast.Views.Pages;

public partial class PresetsPage : Page
{
    private Point _dragStartPoint;
    private Preset? _draggedPreset;
    private PresetDragInsertionAdorner? _insertionAdorner;

    public PresetsPage(MainViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
    }

    public void FocusSearchBox()
    {
        if (DataContext is not MainViewModel vm)
        {
            return;
        }

        vm.OpenSearch();
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            PresetSearchBox.Focus();
            Keyboard.Focus(PresetSearchBox);
            PresetSearchBox.SelectAll();
        });
    }

    private void WindowsListBox_OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (WindowsListBox.SelectedItem is not null)
        {
            WindowsListBox.ScrollIntoView(WindowsListBox.SelectedItem);
        }
    }

    private void PresetNameBox_OnLostFocus(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel { SelectedEditor: not null } vm)
        {
            vm.SelectedEditor.NormalizeNameOnBlur();
        }
    }

    private void PresetNameBox_OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Enter or Key.Escape)
        {
            Keyboard.ClearFocus();
            e.Handled = true;
        }
    }

    private void ActionLabelBox_OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Enter or Key.Escape)
        {
            Keyboard.ClearFocus();
            e.Handled = true;
        }
    }

    private void ScrollViewer_OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is not ScrollViewer sv)
        {
            return;
        }

        if (sv.ScrollableHeight <= 0.5)
        {
            e.Handled = true;
            return;
        }

        double step = Math.Sign(e.Delta) * 48.0;
        double target = Math.Clamp(Math.Round(sv.VerticalOffset - step), 0, Math.Ceiling(sv.ScrollableHeight));
        sv.ScrollToVerticalOffset(target);
        e.Handled = true;
    }

    private void PresetsListBox_OnPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _dragStartPoint = e.GetPosition(PresetsListBox);
        _draggedPreset = FindPresetAtPoint(e.OriginalSource as DependencyObject);
    }

    private void PresetsListBox_OnPreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _draggedPreset is null)
        {
            return;
        }

        if (DataContext is not MainViewModel { CanDragDropPresets: true })
        {
            return;
        }

        Point current = e.GetPosition(PresetsListBox);
        if (Math.Abs(current.X - _dragStartPoint.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(current.Y - _dragStartPoint.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        Preset preset = _draggedPreset;
        _draggedPreset = null;
        try
        {
            DragDrop.DoDragDrop(PresetsListBox, new DataObject(typeof(Preset), preset), DragDropEffects.Move);
        }
        finally
        {
            ClearInsertionAdorner();
        }
    }

    private void PresetsListBox_OnDragOver(object sender, DragEventArgs e)
    {
        if (DataContext is not MainViewModel { CanDragDropPresets: true } ||
            !e.Data.GetDataPresent(typeof(Preset)))
        {
            e.Effects = DragDropEffects.None;
            ClearInsertionAdorner();
            e.Handled = true;
            return;
        }

        e.Effects = DragDropEffects.Move;
        UpdateInsertionAdorner(e.GetPosition(PresetsListBox));
        e.Handled = true;
    }

    private void PresetsListBox_OnDragLeave(object sender, DragEventArgs e)
    {
        ClearInsertionAdorner();
    }

    private void PresetsListBox_OnDrop(object sender, DragEventArgs e)
    {
        ClearInsertionAdorner();

        if (DataContext is not MainViewModel { CanDragDropPresets: true } vm ||
            e.Data.GetData(typeof(Preset)) is not Preset dropped)
        {
            return;
        }

        int oldIndex = vm.Presets.IndexOf(dropped);
        if (oldIndex < 0)
        {
            return;
        }

        int insertSlot = ComputeInsertSlot(e.GetPosition(PresetsListBox));
        int newIndex = insertSlot > oldIndex ? insertSlot - 1 : insertSlot;
        newIndex = Math.Clamp(newIndex, 0, vm.Presets.Count - 1);

        if (oldIndex != newIndex)
        {
            vm.MovePreset(oldIndex, newIndex);
        }

        e.Handled = true;
    }

    private Preset? FindPresetAtPoint(DependencyObject? source)
    {
        DependencyObject? current = source;
        while (current is not null && current != PresetsListBox)
        {
            if (current is ListBoxItem item)
            {
                return item.DataContext as Preset;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return null;
    }

    private int ComputeInsertSlot(Point positionInList)
    {
        int count = PresetsListBox.Items.Count;
        for (int i = 0; i < count; i++)
        {
            if (PresetsListBox.ItemContainerGenerator.ContainerFromIndex(i) is not ListBoxItem container)
            {
                continue;
            }

            Point topLeft = container.TranslatePoint(new Point(0, 0), PresetsListBox);
            double midpoint = topLeft.Y + container.ActualHeight / 2.0;
            if (positionInList.Y < midpoint)
            {
                return i;
            }
        }

        return count;
    }

    private void UpdateInsertionAdorner(Point positionInList)
    {
        int slot = ComputeInsertSlot(positionInList);
        double yOffset = 0;

        if (PresetsListBox.Items.Count > 0)
        {
            if (slot < PresetsListBox.Items.Count &&
                PresetsListBox.ItemContainerGenerator.ContainerFromIndex(slot) is ListBoxItem nextItem)
            {
                yOffset = nextItem.TranslatePoint(new Point(0, 0), PresetsListBox).Y;
            }
            else if (PresetsListBox.ItemContainerGenerator.ContainerFromIndex(PresetsListBox.Items.Count - 1) is ListBoxItem lastItem)
            {
                yOffset = lastItem.TranslatePoint(new Point(0, lastItem.ActualHeight), PresetsListBox).Y;
            }
        }

        if (_insertionAdorner is null)
        {
            AdornerLayer? layer = AdornerLayer.GetAdornerLayer(PresetsListBox);
            if (layer is null)
            {
                return;
            }

            Brush accent = TryFindResource("AccentFillColorDefaultBrush") as Brush ?? Brushes.DodgerBlue;
            _insertionAdorner = new PresetDragInsertionAdorner(PresetsListBox, accent);
            layer.Add(_insertionAdorner);
        }

        _insertionAdorner.UpdateY(yOffset);
    }

    private void ClearInsertionAdorner()
    {
        if (_insertionAdorner is null)
        {
            return;
        }

        AdornerLayer? layer = AdornerLayer.GetAdornerLayer(PresetsListBox);
        layer?.Remove(_insertionAdorner);
        _insertionAdorner = null;
    }

    private sealed class PresetDragInsertionAdorner : Adorner
    {
        private readonly Pen _pen;
        private double _y;

        public PresetDragInsertionAdorner(UIElement adornedElement, Brush brush) : base(adornedElement)
        {
            IsHitTestVisible = false;
            _pen = new Pen(brush, 2.0);
            if (_pen.CanFreeze)
            {
                _pen.Freeze();
            }
        }

        public void UpdateY(double y)
        {
            _y = y;
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext drawingContext)
        {
            double width = AdornedElement.RenderSize.Width;
            if (width <= 8)
            {
                return;
            }

            drawingContext.DrawLine(_pen, new Point(4, _y), new Point(width - 4, _y));
        }
    }
}
