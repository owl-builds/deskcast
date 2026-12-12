using System.Windows;
using System.Windows.Threading;
using DeskCast.Core.Models;
using DeskCast.Core.Services.Interfaces;
using Microsoft.Win32;

namespace DeskCast.Core.Services;

/// <summary>
/// Монитор изменения конфигурации дисплеев (SystemEvents.DisplaySettingsChanged) с дебаунсом 1500 мс.
/// </summary>
public sealed class DisplayChangeMonitorService : IDisplayChangeMonitorService
{
    private const int DebounceMs = 1500;

    private readonly IStorageService _storageService;
    private readonly IAppLogger _logger;
    private readonly DispatcherTimer _debounceTimer;

    private bool _initialized;
    private bool _isEnabled;
    private bool _isSubscribed;
    private bool _disposed;

    public event Action? DisplayConfigurationSettled;

    public DisplayChangeMonitorService(IStorageService storageService, IAppLogger logger)
    {
        _storageService = storageService;
        _logger = logger;

        _debounceTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(DebounceMs)
        };
        _debounceTimer.Tick += OnDebounceTick;
    }

    public void Initialize()
    {
        if (_initialized || _disposed)
        {
            return;
        }

        _initialized = true;
        ReloadSettings(_storageService.LoadSettings());
    }

    public void ReloadSettings(AppSettings settings)
    {
        if (_disposed)
        {
            return;
        }

        _isEnabled = settings.AutoRestoreOnDisplayChange;
        if (_isEnabled && !_isSubscribed)
        {
            SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
            _isSubscribed = true;
            _logger.Info("Подписка на изменение конфигурации мониторов включена.");
        }
        else if (!_isEnabled && _isSubscribed)
        {
            _debounceTimer.Stop();
            SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
            _isSubscribed = false;
            _logger.Info("Подписка на изменение конфигурации мониторов отключена.");
        }
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        if (_disposed || !_isEnabled)
        {
            return;
        }

        Dispatcher? dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            RestartDebounceTimer();
            return;
        }

        dispatcher.BeginInvoke(RestartDebounceTimer);
    }

    private void RestartDebounceTimer()
    {
        if (_disposed || !_isEnabled)
        {
            return;
        }

        _debounceTimer.Stop();
        _debounceTimer.Start();
    }

    private void OnDebounceTick(object? sender, EventArgs e)
    {
        _debounceTimer.Stop();
        if (_disposed || !_isEnabled)
        {
            return;
        }

        _logger.Info("Обнаружено изменение конфигурации мониторов — запуск автовосстановления пресета.");
        DisplayConfigurationSettled?.Invoke();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _debounceTimer.Stop();
        _debounceTimer.Tick -= OnDebounceTick;

        if (_isSubscribed)
        {
            SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
            _isSubscribed = false;
        }
    }
}
