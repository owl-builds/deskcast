using System.IO;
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
    private bool _preparedForUpdateRestart;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _logger = new AppLogger();
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnCurrentDomainUnhandledException;

        bool isUpdated = e.Args.Any(a => string.Equals(a, "--updated", StringComparison.OrdinalIgnoreCase));
        bool hasMinimizedArg = e.Args.Any(a => string.Equals(a, "--minimized", StringComparison.OrdinalIgnoreCase));
        bool hasDebugArg = e.Args.Any(a => string.Equals(a, "--debug", StringComparison.OrdinalIgnoreCase));
        if (hasDebugArg)
        {
            _logger.VerboseEnabled = true;
        }

        try
        {
            if (!AcquireSingleInstanceMutex(waitForRelease: isUpdated))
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

            _logger.Info($"Запуск DeskCast (isUpdated={isUpdated})...");

            CleanupUpdateArtifactsInBackground(Environment.ProcessPath, _logger);

            var services = new ServiceCollection();
            ConfigureServices(services, _logger);
            _serviceProvider = services.BuildServiceProvider();

            var storage = _serviceProvider.GetRequiredService<IStorageService>();
            var settings = storage.LoadSettings();
            _serviceProvider.GetRequiredService<IThemeService>().Initialize(settings);
            _logger.VerboseEnabled = hasDebugArg || settings.VerboseLoggingEnabled || _logger.VerboseEnabled;
            storage.SettingsChanged += updated =>
            {
                if (_logger is not null)
                {
                    _logger.VerboseEnabled = hasDebugArg || updated.VerboseLoggingEnabled;
                }
            };

            bool startMinimized = hasMinimizedArg && settings.StartMinimizedToTray;

            var mainWindow = _serviceProvider.GetRequiredService<MainWindow>();
            MainWindow = mainWindow;
            mainWindow.InitializeAfterStartup(startMinimized, isUpdated);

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

    /// <summary>
    /// Останавливает фоновые сервисы и освобождает Single-Instance Mutex перед перезапуском после автообновления.
    /// Должен вызываться на UI-потоке.
    /// </summary>
    public void PrepareForUpdateRestart()
    {
        if (_preparedForUpdateRestart)
        {
            return;
        }

        _preparedForUpdateRestart = true;
        _logger?.Info("Подготовка к перезапуску после обновления: остановка сервисов и освобождение Mutex.");
        ReleaseResourcesForExit();
    }

    private bool AcquireSingleInstanceMutex(bool waitForRelease)
    {
        _singleInstanceMutex = new Mutex(initiallyOwned: true, MutexName, out bool createdNew);
        _ownsMutex = createdNew;
        if (createdNew)
        {
            return true;
        }

        if (!waitForRelease)
        {
            return false;
        }

        // После самозамены старый процесс может завершаться ещё 1-2 секунды.
        var deadline = Environment.TickCount64 + 5000;
        while (Environment.TickCount64 < deadline)
        {
            try
            {
                if (_singleInstanceMutex.WaitOne(150))
                {
                    _ownsMutex = true;
                    return true;
                }
            }
            catch (AbandonedMutexException)
            {
                _ownsMutex = true;
                return true;
            }
        }

        return false;
    }

    private static void CleanupUpdateArtifactsInBackground(string? processPath, IAppLogger logger)
    {
        if (string.IsNullOrWhiteSpace(processPath))
        {
            return;
        }

        string? directory = Path.GetDirectoryName(processPath);
        string exeFileName = Path.GetFileName(processPath);
        string newPath = processPath + ".new";

        _ = Task.Run(async () =>
        {
            if (File.Exists(newPath))
            {
                try
                {
                    File.Delete(newPath);
                }
                catch (Exception ex)
                {
                    logger.Warn($"Не удалось удалить осиротевший файл обновления {Path.GetFileName(newPath)}: {ex.Message}");
                }
            }

            if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
            {
                return;
            }

            var cleanupTargets = new List<string>();
            string primaryOldPath = processPath + ".old";
            if (File.Exists(primaryOldPath))
            {
                cleanupTargets.Add(primaryOldPath);
            }

            try
            {
                foreach (string extraBackup in Directory.EnumerateFiles(directory, $"{exeFileName}.old.*"))
                {
                    cleanupTargets.Add(extraBackup);
                }

                foreach (string failedTarget in Directory.EnumerateFiles(directory, $"{exeFileName}.failed.*"))
                {
                    cleanupTargets.Add(failedTarget);
                }
            }
            catch (Exception ex)
            {
                logger.Warn($"Не удалось перечислить временные файлы обновления: {ex.Message}");
            }

            foreach (string targetPath in cleanupTargets)
            {
                for (int attempt = 0; attempt < 15; attempt++)
                {
                    try
                    {
                        if (File.Exists(targetPath))
                        {
                            File.Delete(targetPath);
                            logger.Info($"Временный файл обновления {Path.GetFileName(targetPath)} успешно удалён.");
                        }

                        break;
                    }
                    catch (Exception) when (attempt < 14)
                    {
                        await Task.Delay(200).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        logger.Warn($"Не удалось удалить {Path.GetFileName(targetPath)}: {ex.Message}");
                    }
                }
            }
        });
    }

    protected override void OnExit(ExitEventArgs e)
    {
        ReleaseResourcesForExit();
        base.OnExit(e);
    }

    private void ReleaseResourcesForExit()
    {
        _activateWaitHandle?.Unregister(null);
        _activateWaitHandle = null;
        _activateEvent?.Dispose();
        _activateEvent = null;

        if (_serviceProvider is not null)
        {
            _serviceProvider.GetService<SettingsViewModel>()?.Dispose();
            _serviceProvider.GetService<MainViewModel>()?.Dispose();
            _serviceProvider.GetService<IUpdateService>()?.Dispose();
            _serviceProvider.GetService<ITrayNotificationService>()?.Dispose();
            _serviceProvider.GetService<IDisplayChangeMonitorService>()?.Dispose();
            _serviceProvider.GetService<ITitleButtonService>()?.Dispose();
            _serviceProvider.GetService<ISmartSnapService>()?.Dispose();
            _serviceProvider.GetService<IWindowEventMonitorService>()?.Dispose();
            _serviceProvider.GetService<IThemeService>()?.Dispose();
            _serviceProvider.GetService<IHotkeyService>()?.Dispose();
            _logger?.Info("Завершение работы DeskCast.");
            _serviceProvider.Dispose();
            _serviceProvider = null;
        }

        if (_singleInstanceMutex is not null)
        {
            if (_ownsMutex)
            {
                try
                {
                    _singleInstanceMutex.ReleaseMutex();
                }
                catch (ApplicationException ex)
                {
                    _logger?.Warn($"Не удалось освободить SingleInstanceMutex: {ex.Message}");
                }

                _ownsMutex = false;
            }

            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = null;
        }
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
        services.AddSingleton<IUiDispatcher, WpfUiDispatcher>();
        services.AddSingleton<IThemeService, ThemeService>();
        services.AddSingleton<IWindowInputProbe>(NativeWindowInputProbe.Instance);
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
        services.AddSingleton<ITrayNotificationService, TrayNotificationService>();
        services.AddSingleton<IUpdateService, UpdateService>();
        services.AddSingleton<IIconService, IconService>();

        services.AddSingleton<SnapOverlayWindow>();
        services.AddSingleton<ISnapOverlayView>(sp => sp.GetRequiredService<SnapOverlayWindow>());
        services.AddSingleton<TitleButtonWindow>();
        services.AddSingleton<ITitleButtonView>(sp => sp.GetRequiredService<TitleButtonWindow>());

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
