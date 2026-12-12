using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using DeskCast.ViewModels;

namespace DeskCast.Views.Pages;

public partial class PresetsPage : Page
{
    public PresetsPage(MainViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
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
}
