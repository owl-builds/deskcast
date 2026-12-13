using System.Windows.Controls;
using System.Windows.Input;
using DeskCast.ViewModels;

namespace DeskCast.Views.Pages;

public partial class SettingsPage : Page
{
    public SettingsPage(SettingsViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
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
}
