using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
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
    private readonly SettingsViewModel _settingsViewModel;
    private readonly PresetsPage _presetsPage;
    private readonly SettingsPage _settingsPage;
    private readonly QuickSwitcherWindow _quickSwitcherWindow;
    private readonly ISmartSnapService _smartSnapService;
    private readonly ITitleButtonService _titleButtonService;
    private readonly IDisplayChangeMonitorService _displayChangeMonitorService;
    private readonly IUpdateService _updateService;
    private readonly ITrayNotificationService _trayNotificationService;
    private readonly IAppLogger _logger;
    private readonly ISnackbarService _snackbarService;
    private UpdateDialogWindow? _updateDialogWindow;
    private UpdateInfo? _manuallyRevealedUpdate;
    private bool _isManualFooterCheckRunning;
    private bool _allowExit;

    public MainWindow(
        MainViewModel mainViewModel,
        SettingsViewModel settingsViewModel,
        PresetsPage presetsPage,
        SettingsPage settingsPage,
        QuickSwitcherWindow quickSwitcherWindow,
        ISmartSnapService smartSnapService,
        ITitleButtonService titleButtonService,
        IDisplayChangeMonitorService displayChangeMonitorService,
        IUpdateService updateService,
        ITrayNotificationService trayNotificationService,
        IAppLogger logger)
    {
        _mainViewModel = mainViewModel;
        _settingsViewModel = settingsViewModel;
        _presetsPage = presetsPage;
        _settingsPage = settingsPage;
        _quickSwitcherWindow = quickSwitcherWindow;
        _smartSnapService = smartSnapService;
        _titleButtonService = titleButtonService;
        _displayChangeMonitorService = displayChangeMonitorService;
        _updateService = updateService;
        _trayNotificationService = trayNotificationService;
        _logger = logger;

        InitializeComponent();

        _snackbarService = new SnackbarService();
        _snackbarService.SetSnackbarPresenter(SnackbarPresenter);
        VersionFooterText.Text = $"v{_updateService.CurrentVersion}";

        _quickSwitcherWindow.Configure(preset => _mainViewModel.ApplyPresetAsync(preset));
        _mainViewModel.ActiveMainWindowHandleProvider = () => Dispatcher.Invoke(() =>
            IsVisible && WindowState != WindowState.Minimized && IsActive
                ? new WindowInteropHelper(this).Handle
                : nint.Zero);

        _mainViewModel.NotificationRequested += OnNotificationRequested;
        _mainViewModel.PresetsChanged += RebuildTrayMenu;
        _mainViewModel.QuickSwitcherRequested += OnQuickSwitcherRequested;
        _updateService.AvailableUpdateChanged += OnAvailableUpdateChanged;
        _updateService.TrayNotificationRequested += OnUpdateTrayNotificationRequested;
        _settingsViewModel.UpdateDialogRequested += ShowUpdateDialog;
        Loaded += (_, _) => EnsureTrayRegistered(new WindowInteropHelper(this).Handle);

        ContentFrame.Navigate(_presetsPage);
        RefreshUpdateIndicator();
        RebuildTrayMenu();
    }

    public void InitializeAfterStartup(bool startMinimized, bool isUpdated = false)
    {
        _mainViewModel.InitializeHotkeys();
        _smartSnapService.Initialize();
        _titleButtonService.Initialize();
        _displayChangeMonitorService.Initialize();
        _updateService.StartScheduler();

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

        if (isUpdated)
        {
            string updatedMessage = $"DeskCast обновлён до версии {_updateService.CurrentVersion}";
            if (startMinimized)
            {
                _trayNotificationService.ShowNotification(
                    "DeskCast обновлён",
                    updatedMessage,
                    RestoreFromTray);
            }
            else
            {
                OnNotificationRequested("Обновление завершено", updatedMessage, false);
            }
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

    private async void CheckUpdatesButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (_isManualFooterCheckRunning)
        {
            return;
        }

        _isManualFooterCheckRunning = true;
        CheckUpdatesButton.IsEnabled = false;

        var spinAnimation = new DoubleAnimation(0, 360, TimeSpan.FromMilliseconds(900))
        {
            RepeatBehavior = RepeatBehavior.Forever
        };
        CheckUpdatesIconRotate.BeginAnimation(RotateTransform.AngleProperty, spinAnimation);

        try
        {
            UpdateCheckResult result = await _updateService.CheckForUpdatesAsync(isManual: true);
            switch (result.Status)
            {
                case UpdateCheckStatus.UpdateAvailable when result.Update is not null:
                    _manuallyRevealedUpdate = result.Update;
                    RefreshUpdateIndicator();
                    OnNotificationRequested(
                        "Доступно обновление",
                        $"Доступна новая версия {result.Update.DisplayVersion}",
                        isWarning: false);
                    break;
                case UpdateCheckStatus.UpToDate:
                case UpdateCheckStatus.NotModified:
                    _manuallyRevealedUpdate = null;
                    RefreshUpdateIndicator();
                    OnNotificationRequested(
                        "Обновления",
                        $"Установлена актуальная версия (v{_updateService.CurrentVersion})",
                        isWarning: false);
                    break;
                default:
                    OnNotificationRequested(
                        "Обновления",
                        "Не удалось проверить обновления",
                        isWarning: true);
                    break;
            }
        }
        finally
        {
            CheckUpdatesIconRotate.BeginAnimation(RotateTransform.AngleProperty, null);
            CheckUpdatesIconRotate.Angle = 0;
            CheckUpdatesButton.IsEnabled = true;
            _isManualFooterCheckRunning = false;
        }
    }

    private void UpdateAvailableButton_OnClick(object sender, RoutedEventArgs e)
    {
        UpdateInfo? target = _manuallyRevealedUpdate ?? _updateService.AvailableUpdate;
        if (target is not null)
        {
            ShowUpdateDialog(target);
        }
    }

    private void OnAvailableUpdateChanged()
    {
        Dispatcher.BeginInvoke(() =>
        {
            _manuallyRevealedUpdate = null;
            RefreshUpdateIndicator();
            RebuildTrayMenu();
        });
    }

    private void RefreshUpdateIndicator()
    {
        UpdateInfo? target = _manuallyRevealedUpdate
            ?? (_updateService.HasVisibleUpdate ? _updateService.AvailableUpdate : null);

        if (target is not null)
        {
            VersionFooterRow.Visibility = Visibility.Collapsed;
            UpdateAvailableButton.Content = $"Обновить до {target.DisplayVersion}";
            UpdateAvailableButton.Visibility = Visibility.Visible;
        }
        else
        {
            UpdateAvailableButton.Visibility = Visibility.Collapsed;
            VersionFooterRow.Visibility = Visibility.Visible;
        }
    }

    private void OnUpdateTrayNotificationRequested(UpdateInfo update)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (!_trayNotificationService.CanShowNotifications())
            {
                return;
            }

            _updateService.MarkVersionNotified(update.Version);
            _trayNotificationService.ShowNotification(
                $"Доступно обновление DeskCast {update.DisplayVersion}",
                "Нажмите, чтобы посмотреть изменения и установить обновление.",
                () => ShowUpdateDialog(update));
        });
    }

    private void ShowUpdateDialog(UpdateInfo update)
    {
        if (_updateDialogWindow is not null)
        {
            _updateDialogWindow.Activate();
            return;
        }

        _updateDialogWindow = new UpdateDialogWindow(
            _updateService,
            update,
            () => !IsVisible || WindowState == WindowState.Minimized,
            PrepareForUpdateRestartAsync);
        _updateDialogWindow.Closed += (_, _) => _updateDialogWindow = null;
        _updateDialogWindow.Show();
        _updateDialogWindow.Activate();
    }

    private Task PrepareForUpdateRestartAsync()
    {
        _allowExit = true;
        _quickSwitcherWindow.ForceClose();
        TrayIcon.Dispose();
        Hide();

        if (Application.Current is App app)
        {
            app.PrepareForUpdateRestart();
        }

        return Task.CompletedTask;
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

            if (_updateService.HasVisibleUpdate && _updateService.AvailableUpdate is { } availableUpdate)
            {
                var updateItem = new System.Windows.Controls.MenuItem
                {
                    Header = $"Обновить до {availableUpdate.DisplayVersion}..."
                };
                UpdateInfo capturedUpdate = availableUpdate;
                updateItem.Click += (_, _) => ShowUpdateDialog(capturedUpdate);
                TrayContextMenu.Items.Add(updateItem);
                TrayContextMenu.Items.Add(new Separator());
            }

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
