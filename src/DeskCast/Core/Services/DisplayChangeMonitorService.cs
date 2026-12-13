using DeskCast.Core.Models;
using DeskCast.Core.Services.Interfaces;
using Microsoft.Win32;

namespace DeskCast.Core.Services;

/// <summary>
/// Монитор топологии дисплеев и режима питания (SystemEvents.DisplaySettingsChanged / PowerModeChanged / UserPreferenceChanged).
/// Всегда поддерживает актуальность кэша MonitorService и разделяет события обновления UI и автовосстановления пресета.
/// </summary>
public sealed class DisplayChangeMonitorService : IDisplayChangeMonitorService
{
    private const int TopologyDebounceMs = 300;
    private const int NormalSettleDebounceMs = 1500;
    private const int ResumeSettleDebounceMs = 3500;

    private readonly IStorageService _storageService;
    private readonly IMonitorService _monitorService;
    private readonly IUiDispatcher _uiDispatcher;
    private readonly IAppLogger _logger;
    private readonly IUiTimer _topologyTimer;
    private readonly IUiTimer _settleTimer;

    private bool _initialized;
    private bool _autoRestoreEnabled;
    private bool _isSubscribed;
    private bool _isPowerSuspended;
    private int _currentSettleDebounceMs = NormalSettleDebounceMs;
    private bool _disposed;

    public event Action? DisplayTopologyChanged;
    public event Action? DisplayConfigurationSettled;

    public DisplayChangeMonitorService(
        IStorageService storageService,
        IMonitorService monitorService,
        IUiDispatcher uiDispatcher,
        IAppLogger logger)
    {
        _storageService = storageService;
        _monitorService = monitorService;
        _uiDispatcher = uiDispatcher;
        _logger = logger;

        _topologyTimer = _uiDispatcher.CreateTimer(TimeSpan.FromMilliseconds(TopologyDebounceMs), OnTopologyDebounceTick);
        _settleTimer = _uiDispatcher.CreateTimer(TimeSpan.FromMilliseconds(NormalSettleDebounceMs), OnSettleDebounceTick);
    }

    public void Initialize()
    {
        if (_initialized || _disposed)
        {
            return;
        }

        _initialized = true;
        EnsureSystemSubscriptions();
        ReloadSettings(_storageService.LoadSettings());
    }

    public void ReloadSettings(AppSettings settings)
    {
        if (_disposed)
        {
            return;
        }

        bool wasEnabled = _autoRestoreEnabled;
        _autoRestoreEnabled = settings.AutoRestoreOnDisplayChange;

        if (!_autoRestoreEnabled)
        {
            _uiDispatcher.BeginInvoke(() =>
            {
                if (!_disposed)
                {
                    _settleTimer.Stop();
                }
            });
        }

        if (wasEnabled != _autoRestoreEnabled)
        {
            _logger.Info(_autoRestoreEnabled
                ? "Автовосстановление пресета при смене мониторов включено."
                : "Автовосстановление пресета при смене мониторов отключено.");
        }
    }

    private void EnsureSystemSubscriptions()
    {
        if (_isSubscribed || _disposed)
        {
            return;
        }

        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        _isSubscribed = true;
        _logger.Info("Мониторинг топологии мониторов и режима питания активирован.");
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        _monitorService.InvalidateCache();

        if (_isPowerSuspended)
        {
            return;
        }

        _uiDispatcher.BeginInvoke(RestartTimersAfterDisplayChange);
    }

    private void OnUserPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        if (_disposed || e.Category != UserPreferenceCategory.Desktop)
        {
            return;
        }

        // Изменение положения/высоты панели задач меняет WorkArea мониторов.
        _monitorService.InvalidateCache();
        if (!_isPowerSuspended)
        {
            _uiDispatcher.BeginInvoke(RestartTopologyTimerOnly);
        }
    }

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        switch (e.Mode)
        {
            case PowerModes.Suspend:
                _isPowerSuspended = true;
                _uiDispatcher.BeginInvoke(() =>
                {
                    if (_disposed)
                    {
                        return;
                    }

                    _topologyTimer.Stop();
                    _settleTimer.Stop();
                });
                _logger.Info("Переход системы в сон (Suspend): мониторинг автовосстановления на паузе.");
                break;

            case PowerModes.Resume:
                _isPowerSuspended = false;
                _currentSettleDebounceMs = ResumeSettleDebounceMs;
                _monitorService.InvalidateCache();
                _uiDispatcher.BeginInvoke(RestartTimersAfterDisplayChange);
                _logger.Info($"Выход системы из сна (Resume): окно стабилизации мониторов увеличено до {ResumeSettleDebounceMs} мс.");
                break;
        }
    }

    private void RestartTopologyTimerOnly()
    {
        if (_disposed || _isPowerSuspended)
        {
            return;
        }

        _topologyTimer.Stop();
        _topologyTimer.Start();
    }

    private void RestartTimersAfterDisplayChange()
    {
        if (_disposed || _isPowerSuspended)
        {
            return;
        }

        _topologyTimer.Stop();
        _topologyTimer.Start();

        if (_autoRestoreEnabled)
        {
            _settleTimer.Stop();
            _settleTimer.Interval = TimeSpan.FromMilliseconds(_currentSettleDebounceMs);
            _settleTimer.Start();
        }
    }

    private void OnTopologyDebounceTick()
    {
        _topologyTimer.Stop();
        if (_disposed || _isPowerSuspended)
        {
            return;
        }

        _monitorService.InvalidateCache();
        DisplayTopologyChanged?.Invoke();
    }

    private void OnSettleDebounceTick()
    {
        _settleTimer.Stop();
        _currentSettleDebounceMs = NormalSettleDebounceMs;

        if (_disposed || _isPowerSuspended)
        {
            return;
        }

        _monitorService.InvalidateCache();
        DisplayTopologyChanged?.Invoke();

        if (!_autoRestoreEnabled)
        {
            return;
        }

        _logger.Info("Конфигурация мониторов стабилизировалась — проверка автовосстановления пресета.");
        DisplayConfigurationSettled?.Invoke();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _topologyTimer.Dispose();
        _settleTimer.Dispose();

        if (_isSubscribed)
        {
            SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
            _isSubscribed = false;
        }
    }
}
