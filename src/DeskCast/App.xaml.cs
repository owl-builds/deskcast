using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using DeskCast.Core.Services;
using DeskCast.Core.Services.Interfaces;
using DeskCast.ViewModels;
using DeskCast.Views;
using DeskCast.Views.Pages;
using Microsoft.Extensions.DependencyInjection;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace DeskCast;

/// <summary>
/// Точка входа DeskCast: контроль единственного экземпляра, DI-контейнер и логирование сбоев.
/// </summary>
public partial class App : Application
{
    private const string MutexName = "DeskCast_SingleInstance_Mutex_v1";
    private const string ActivateEventName = "DeskCast_SingleInstance_Activate_v1";

    private Mutex? _singleInstanceMutex;
    private bool _ownsMutex;
    private EventWaitHandle? _activateEvent;
    private RegisteredWaitHandle? _activateWaitHandle;
    private ServiceProvider? _serviceProvider;
    private IAppLogger? _logger;
    private bool _isStartupCompleted;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _logger = new AppLogger();
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnCurrentDomainUnhandledException;

        try
        {
            _singleInstanceMutex = new Mutex(initiallyOwned: true, MutexName, out bool createdNew);
            _ownsMutex = createdNew;

            if (!createdNew)
            {
                _logger.Info("Обнаружен уже запущенный экземпляр DeskCast. Передаём сигнал активации.");
                if (EventWaitHandle.TryOpenExisting(ActivateEventName, out EventWaitHandle? existingEvent))
                {
                    using (existingEvent)
                    {
                        existingEvent.Set();
                    }
                }
                else
                {
                    _logger.Warn("Не удалось открыть EventWaitHandle для активации первого экземпляра.");
                }

                Shutdown(0);
                return;
            }

            _logger.Info("Запуск DeskCast...");

            ApplicationThemeManager.Apply(ApplicationTheme.Dark, WindowBackdropType.Mica, updateAccent: false);
            ApplicationAccentColorManager.Apply(Color.FromRgb(0x25, 0x63, 0xEB), ApplicationTheme.Dark);

            var services = new ServiceCollection();
            ConfigureServices(services, _logger);
            _serviceProvider = services.BuildServiceProvider();

            var storage = _serviceProvider.GetRequiredService<IStorageService>();
            var settings = storage.LoadSettings();

            bool hasMinimizedArg = e.Args.Any(a => string.Equals(a, "--minimized", StringComparison.OrdinalIgnoreCase));
            bool startMinimized = hasMinimizedArg && settings.StartMinimizedToTray;

            var mainWindow = _serviceProvider.GetRequiredService<MainWindow>();
            MainWindow = mainWindow;
            mainWindow.InitializeAfterStartup(startMinimized);

            RegisterSingleInstanceActivation(mainWindow);
            _isStartupCompleted = true;
            _logger.Info($"DeskCast успешно запущен (startMinimized={startMinimized}).");
        }
        catch (Exception ex)
        {
            _logger.Error("Критическая ошибка при запуске DeskCast", ex);
            System.Windows.MessageBox.Show(
                $"Не удалось запустить DeskCast:\n{ex.Message}\n\nПодробности записаны в лог:\n{_logger.LogFilePath}",
                "DeskCast — Ошибка запуска",
                System.Windows.MessageBoxButton.OK,
                System.Windows.MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _activateWaitHandle?.Unregister(null);
        _activateWaitHandle = null;
        _activateEvent?.Dispose();
        _activateEvent = null;

        if (_serviceProvider is not null)
        {
            _serviceProvider.GetService<IDisplayChangeMonitorService>()?.Dispose();
            _serviceProvider.GetService<ITitleButtonService>()?.Dispose();
            _serviceProvider.GetService<ISmartSnapService>()?.Dispose();
            _serviceProvider.GetService<IWindowEventMonitorService>()?.Dispose();
            _serviceProvider.GetService<IHotkeyService>()?.Dispose();
            _logger?.Info("Завершение работы DeskCast.");
            _serviceProvider.Dispose();
            _serviceProvider = null;
        }

        if (_singleInstanceMutex is not null)
        {
            if (_ownsMutex)
            {
                _singleInstanceMutex.ReleaseMutex();
                _ownsMutex = false;
            }

            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = null;
        }

        base.OnExit(e);
    }

    private void RegisterSingleInstanceActivation(MainWindow mainWindow)
    {
        _activateEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ActivateEventName);
        _activateWaitHandle = ThreadPool.RegisterWaitForSingleObject(
            _activateEvent,
            (_, timedOut) =>
            {
                if (timedOut)
                {
                    return;
                }

                Dispatcher.BeginInvoke(() => mainWindow.RestoreFromTray());
            },
            state: null,
            millisecondsTimeOutInterval: Timeout.Infinite,
            executeOnlyOnce: false);
    }

    private static void ConfigureServices(IServiceCollection services, IAppLogger logger)
    {
        services.AddSingleton(logger);
        services.AddSingleton<IStorageService, StorageService>();
        services.AddSingleton<IAutostartService, AutostartService>();
        services.AddSingleton<IMonitorService, MonitorService>();
        services.AddSingleton<IWindowEnumerator, WindowEnumerator>();
        services.AddSingleton<IWindowManipulator, WindowManipulator>();
        services.AddSingleton<IWindowMatcher, WindowMatcher>();
        services.AddSingleton<IAudioDeviceService, AudioDeviceService>();
        services.AddSingleton<IPresetActionRunner, PresetActionRunner>();
        services.AddSingleton<IPresetApplier, PresetApplier>();
        services.AddSingleton<IHotkeyService, HotkeyService>();
        services.AddSingleton<IWindowEventMonitorService, WindowEventMonitorService>();
        services.AddSingleton<ISmartSnapService, SmartSnapService>();
        services.AddSingleton<ITitleButtonService, TitleButtonService>();
        services.AddSingleton<IDisplayChangeMonitorService, DisplayChangeMonitorService>();
        services.AddSingleton<IIconService, IconService>();

        services.AddSingleton<SnapOverlayWindow>();
        services.AddSingleton<TitleButtonWindow>();

        services.AddSingleton<MainViewModel>();
        services.AddSingleton<SettingsViewModel>();
        services.AddSingleton<QuickSwitcherViewModel>();

        services.AddSingleton<PresetsPage>();
        services.AddSingleton<SettingsPage>();
        services.AddSingleton<QuickSwitcherWindow>();
        services.AddSingleton<MainWindow>();
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        _logger?.Error("Необработанное исключение UI-потока", e.Exception);
        System.Windows.MessageBox.Show(
            $"Произошла непредвиденная ошибка:\n{e.Exception.Message}\n\nЛог: {_logger?.LogFilePath}",
            "DeskCast",
            System.Windows.MessageBoxButton.OK,
            System.Windows.MessageBoxImage.Error);
        e.Handled = true;

        if (!_isStartupCompleted)
        {
            Shutdown(1);
        }
    }

    private void OnCurrentDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception ex)
        {
            _logger?.Error("Критическое исключение домена", ex);
        }
    }
}
