using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using DeskCast.Core.Models;
using DeskCast.Core.Services.Interfaces;
using DeskCast.ViewModels;
using DeskCast.Views.Pages;
using Wpf.Ui;
using Wpf.Ui.Controls;

namespace DeskCast.Views;

/// <summary>
/// Главное окно приложения с треем, навигацией и всплывающими уведомлениями.
/// </summary>
public partial class MainWindow : FluentWindow
{
    private readonly MainViewModel _mainViewModel;
    private readonly PresetsPage _presetsPage;
    private readonly SettingsPage _settingsPage;
    private readonly QuickSwitcherWindow _quickSwitcherWindow;
    private readonly ISmartSnapService _smartSnapService;
    private readonly ITitleButtonService _titleButtonService;
    private readonly IDisplayChangeMonitorService _displayChangeMonitorService;
    private readonly IAppLogger _logger;
    private readonly ISnackbarService _snackbarService;
    private bool _allowExit;

    public MainWindow(
        MainViewModel mainViewModel,
        PresetsPage presetsPage,
        SettingsPage settingsPage,
        QuickSwitcherWindow quickSwitcherWindow,
        ISmartSnapService smartSnapService,
        ITitleButtonService titleButtonService,
        IDisplayChangeMonitorService displayChangeMonitorService,
        IAppLogger logger)
    {
        _mainViewModel = mainViewModel;
        _presetsPage = presetsPage;
        _settingsPage = settingsPage;
        _quickSwitcherWindow = quickSwitcherWindow;
        _smartSnapService = smartSnapService;
        _titleButtonService = titleButtonService;
        _displayChangeMonitorService = displayChangeMonitorService;
        _logger = logger;

        InitializeComponent();

        _snackbarService = new SnackbarService();
        _snackbarService.SetSnackbarPresenter(SnackbarPresenter);

        _quickSwitcherWindow.Configure(preset => _mainViewModel.ApplyPresetAsync(preset));
        _mainViewModel.ActiveMainWindowHandleProvider = () => Dispatcher.Invoke(() =>
            IsVisible && WindowState != WindowState.Minimized && IsActive
                ? new WindowInteropHelper(this).Handle
                : nint.Zero);

        _mainViewModel.NotificationRequested += OnNotificationRequested;
        _mainViewModel.PresetsChanged += RebuildTrayMenu;
        _mainViewModel.QuickSwitcherRequested += OnQuickSwitcherRequested;
        Loaded += (_, _) => EnsureTrayRegistered(new WindowInteropHelper(this).Handle);

        ContentFrame.Navigate(_presetsPage);
        RebuildTrayMenu();
    }

    public void InitializeAfterStartup(bool startMinimized)
    {
        _mainViewModel.InitializeHotkeys();
        _smartSnapService.Initialize();
        _titleButtonService.Initialize();
        _displayChangeMonitorService.Initialize();

        nint hwnd = new WindowInteropHelper(this).EnsureHandle();
        EnsureTrayRegistered(hwnd);

        if (startMinimized)
        {
            ShowInTaskbar = false;
            Hide();
        }
        else
        {
            ShowInTaskbar = true;
            Show();
            Activate();
        }
    }

    public void RestoreFromTray()
    {
        ShowInTaskbar = true;
        Show();
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
    }

    private void EnsureTrayRegistered(nint hwnd)
    {
        if (hwnd == nint.Zero || TrayIcon.IsRegistered)
        {
            return;
        }

        TrayIcon.ParentHandle = hwnd;
        TrayIcon.Register();

        if (!TrayIcon.IsRegistered)
        {
            _logger.Warn("Не удалось зарегистрировать иконку DeskCast в системном трее.");
        }
    }

    public void ExitApplication()
    {
        _allowExit = true;
        _displayChangeMonitorService.Dispose();
        _titleButtonService.Dispose();
        _smartSnapService.Dispose();
        _quickSwitcherWindow.ForceClose();
        TrayIcon.Dispose();
        Close();
        Application.Current.Shutdown();
    }

    private void OnQuickSwitcherRequested()
    {
        Dispatcher.Invoke(() =>
        {
            if (_quickSwitcherWindow.IsVisible)
            {
                _quickSwitcherWindow.Hide();
                return;
            }

            _quickSwitcherWindow.ShowAndActivate(
                _mainViewModel.Presets,
                _mainViewModel.Monitors,
                _mainViewModel.SelectedPreset?.Id);
        });
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_allowExit)
        {
            e.Cancel = true;
            Hide();
            ShowInTaskbar = false;
            return;
        }

        base.OnClosing(e);
    }

    private void NavPresetsButton_OnClick(object sender, RoutedEventArgs e)
    {
        NavPresetsButton.Appearance = ControlAppearance.Primary;
        NavSettingsButton.Appearance = ControlAppearance.Transparent;
        ContentFrame.Navigate(_presetsPage);
    }

    private void NavSettingsButton_OnClick(object sender, RoutedEventArgs e)
    {
        NavPresetsButton.Appearance = ControlAppearance.Transparent;
        NavSettingsButton.Appearance = ControlAppearance.Primary;
        ContentFrame.Navigate(_settingsPage);
    }

    private void TrayIcon_OnLeftClick(Wpf.Ui.Tray.Controls.NotifyIcon sender, RoutedEventArgs e)
    {
        if (IsVisible)
        {
            Hide();
            ShowInTaskbar = false;
        }
        else
        {
            RestoreFromTray();
        }
    }

    private void RebuildTrayMenu()
    {
        Dispatcher.Invoke(() =>
        {
            TrayContextMenu.Items.Clear();

            var openItem = new System.Windows.Controls.MenuItem { Header = "Открыть DeskCast" };
            openItem.Click += (_, _) => RestoreFromTray();
            TrayContextMenu.Items.Add(openItem);

            Preset? lastPreset = _mainViewModel.LastAppliedPreset;
            var restoreLastItem = new System.Windows.Controls.MenuItem
            {
                Header = lastPreset is not null
                    ? $"Вернуть последний пресет ({lastPreset.Name})"
                    : "Вернуть последний пресет",
                IsEnabled = lastPreset is not null
            };
            restoreLastItem.Click += async (_, _) => await _mainViewModel.RestoreLastAppliedPresetAsync();
            TrayContextMenu.Items.Add(restoreLastItem);

            if (_mainViewModel.Presets.Count > 0)
            {
                TrayContextMenu.Items.Add(new Separator());
                foreach (Preset preset in _mainViewModel.Presets)
                {
                    string header = preset.Hotkey is { IsValid: true }
                        ? $"{preset.Name} ({preset.Hotkey.DisplayText})"
                        : preset.Name;

                    var presetItem = new System.Windows.Controls.MenuItem { Header = header };
                    Preset captured = preset;
                    presetItem.Click += async (_, _) => await _mainViewModel.ApplyPresetAsync(captured);
                    TrayContextMenu.Items.Add(presetItem);
                }
            }

            TrayContextMenu.Items.Add(new Separator());
            var exitItem = new System.Windows.Controls.MenuItem { Header = "Выход" };
            exitItem.Click += (_, _) => ExitApplication();
            TrayContextMenu.Items.Add(exitItem);
        });
    }

    private void OnNotificationRequested(string title, string message, bool isWarning)
    {
        Dispatcher.Invoke(() =>
        {
            _snackbarService.Show(
                title,
                message,
                isWarning ? ControlAppearance.Caution : ControlAppearance.Success,
                new SymbolIcon(isWarning ? SymbolRegular.Warning24 : SymbolRegular.CheckmarkCircle24),
                TimeSpan.FromSeconds(4));
        });
    }
}
