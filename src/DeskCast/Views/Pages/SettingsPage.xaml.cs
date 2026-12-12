using System.Windows.Controls;
using DeskCast.ViewModels;

namespace DeskCast.Views.Pages;

public partial class SettingsPage : Page
{
    public SettingsPage(SettingsViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
    }
}
