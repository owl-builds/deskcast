using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DeskCast.Core.Models;
using DeskCast.Core.Services;
using DeskCast.Core.Services.Interfaces;
using Microsoft.Win32;

namespace DeskCast.ViewModels;

/// <summary>
/// Вариант выбора клавиши-модификатора для показа сетки зон.
/// </summary>
public sealed record SnapModifierOption(SnapGridModifierKey Key, string Label);

/// <summary>
/// Вариант выбора интервала автоматической проверки обновлений.
/// </summary>
public sealed record UpdateIntervalOption(int Hours, string Label);

/// <summary>
/// Вариант выбора режима темы оформления.
/// </summary>
public sealed record ThemeModeOption(AppThemeMode Mode, string Label);

/// <summary>
/// Элемент палитры выбора цвета сетки привязки окон.
/// </summary>
public sealed partial class SnapColorSwatchViewModel : ObservableObject
{
    public string Hex { get; }
    public string Name { get; }
    public bool IsAuto { get; }
    public Brush Brush { get; }

    [ObservableProperty]
    private bool _isSelected;

    public SnapColorSwatchViewModel(string hex, string name, bool isSelected, bool isAuto = false)
    {
        Hex = hex;
        Name = name;
        IsAuto = isAuto;
        _isSelected = isSelected;

        Color color = isAuto
            ? SystemAccentColorResolver.GetSystemAccentColor()
            : SystemAccentColorResolver.ResolveAccentColor(hex);

        Brush = new SolidColorBrush(color);
        Brush.Freeze();
    }
}

/// <summary>
/// ViewModel страницы настроек приложения.
/// </summary>
public sealed partial class SettingsViewModel : ObservableObject, IDisposable
{
    private readonly IStorageService _storageService;
    private readonly IAutostartService _autostartService;
    private readonly MainViewModel _mainViewModel;
    private readonly ISmartSnapService _smartSnapService;
    private readonly ITitleButtonService _titleButtonService;
    private readonly IDisplayChangeMonitorService _displayChangeMonitorService;
    private readonly IUpdateService _updateService;
    private readonly IThemeService? _themeService;
    private readonly IAppLogger? _logger;
    private UpdateInfo? _manualFoundUpdate;
    private bool _isInitializing = true;
    private bool _disposed;

    [ObservableProperty]
    private bool _startWithWindows;

    [ObservableProperty]
    private AppThemeMode _selectedThemeMode;

    [ObservableProperty]
    private bool _useSystemAccentColor;

    [ObservableProperty]
    private bool _startMinimizedToTray;

    [ObservableProperty]
    private int _launchTimeoutSeconds;

    [ObservableProperty]
    private HotkeyBinding? _quickSwitcherHotkey;

    [ObservableProperty]
    private string? _quickSwitcherHotkeyError;

    [ObservableProperty]
    private bool _smartSnapEnabled;

    [ObservableProperty]
    private bool _smartSnapEdgeEnabled;

    [ObservableProperty]
    private bool _smartSnapShiftGridEnabled;

    [ObservableProperty]
    private SnapGridModifierKey _smartSnapGridModifier;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SmartSnapGridOpacityPercentText))]
    private int _smartSnapGridOpacityPercent;

    public string SmartSnapGridOpacityPercentText => $"{SmartSnapGridOpacityPercent}%";

    [ObservableProperty]
    private bool _smartSnapShowFullScreen;

    [ObservableProperty]
    private bool _smartSnapShowHalves;

    [ObservableProperty]
    private bool _smartSnapShowQuarters;

    [ObservableProperty]
    private bool _smartSnapShowThirds;

    [ObservableProperty]
    private bool _titleButtonEnabled;

    [ObservableProperty]
    private bool _autoRestoreOnDisplayChange;

    [ObservableProperty]
    private bool _verboseLoggingEnabled;

    [ObservableProperty]
    private string _newExcludedProcessName = string.Empty;

    [ObservableProperty]
    private bool _autoCheckUpdatesEnabled;

    [ObservableProperty]
    private int _updateCheckIntervalHours;

    [ObservableProperty]
    private string _updateStatusText = "Проверка не выполнялась";

    [ObservableProperty]
    private bool _isCheckingUpdates;

    [ObservableProperty]
    private bool _hasUpdateAction;

    [ObservableProperty]
    private string _updateActionButtonText = string.Empty;

    public string CurrentVersionText => $"Версия {_updateService.CurrentVersion}";

    public IReadOnlyList<UpdateIntervalOption> UpdateIntervalOptions { get; } =
    [
        new(3, "Каждые 3 часа"),
        new(6, "Каждые 6 часов"),
        new(12, "Каждые 12 часов"),
        new(24, "Раз в сутки")
    ];

    public IReadOnlyList<ThemeModeOption> ThemeModeOptions { get; } =
    [
        new(AppThemeMode.System, "Как в Windows"),
        new(AppThemeMode.Dark, "Тёмная"),
        new(AppThemeMode.Light, "Светлая")
    ];

    public event Action<UpdateInfo>? UpdateDialogRequested;

    public IReadOnlyList<SnapModifierOption> GridModifierOptions { get; } =
    [
        new(SnapGridModifierKey.Shift, "Shift"),
        new(SnapGridModifierKey.Control, "Ctrl"),
        new(SnapGridModifierKey.Alt, "Alt")
    ];

    public ObservableCollection<SnapColorSwatchViewModel> GridColorSwatches { get; } = [];
    public ObservableCollection<string> ExcludedProcesses { get; } = [];

    public string DataDirectory => _storageService.DataDirectory;

    public SettingsViewModel(
        IStorageService storageService,
        IAutostartService autostartService,
        MainViewModel mainViewModel,
        ISmartSnapService smartSnapService,
        ITitleButtonService titleButtonService,
        IDisplayChangeMonitorService displayChangeMonitorService,
        IUpdateService updateService,
        IThemeService? themeService = null,
        IAppLogger? logger = null)
    {
        _storageService = storageService;
        _autostartService = autostartService;
        _mainViewModel = mainViewModel;
        _smartSnapService = smartSnapService;
        _titleButtonService = titleButtonService;
        _displayChangeMonitorService = displayChangeMonitorService;
        _updateService = updateService;
        _themeService = themeService;
        _logger = logger;
        AppSettings initial = _storageService.LoadSettings();

        _selectedThemeMode = initial.ThemeMode;
        _useSystemAccentColor = initial.UseSystemAccentColor;
        _startWithWindows = _autostartService.IsEnabled();
        _startMinimizedToTray = initial.StartMinimizedToTray;
        _launchTimeoutSeconds = Math.Clamp(initial.LaunchTimeoutMs / 1000, 2, 60);
        _quickSwitcherHotkey = initial.QuickSwitcherEnabled
            ? initial.QuickSwitcherHotkey?.Clone()
            : null;

        _smartSnapEnabled = initial.SmartSnapEnabled;
        _smartSnapEdgeEnabled = initial.SmartSnapEdgeEnabled;
        _smartSnapShiftGridEnabled = initial.SmartSnapShiftGridEnabled;
        _smartSnapGridModifier = initial.SmartSnapGridModifier;
        _smartSnapGridOpacityPercent = Math.Clamp((int)Math.Round(initial.SmartSnapGridOpacity * 100), 15, 85);
        _smartSnapShowFullScreen = initial.SmartSnapShowFullScreen;
        _smartSnapShowHalves = initial.SmartSnapShowHalves;
        _smartSnapShowQuarters = initial.SmartSnapShowQuarters;
        _smartSnapShowThirds = initial.SmartSnapShowThirds;

        InitializeColorSwatches(initial.SmartSnapGridColorHex);

        _titleButtonEnabled = initial.TitleButtonEnabled;
        _autoRestoreOnDisplayChange = initial.AutoRestoreOnDisplayChange;
        _verboseLoggingEnabled = initial.VerboseLoggingEnabled;
        _autoCheckUpdatesEnabled = initial.AutoCheckUpdatesEnabled;
        _updateCheckIntervalHours = AppSettings.AllowedUpdateCheckIntervalsHours.Contains(initial.UpdateCheckIntervalHours)
            ? initial.UpdateCheckIntervalHours
            : 6;
        RefreshExcludedProcesses(initial.TitleButtonExcludedProcesses);

        _titleButtonService.ExcludedProcessesChanged += OnExcludedProcessesChangedFromService;
        _updateService.AvailableUpdateChanged += OnAvailableUpdateChanged;
        SyncUpdateStateFromService();
        _isInitializing = false;
    }

    partial void OnSelectedThemeModeChanged(AppThemeMode value)
    {
        if (_isInitializing) return;
        _storageService.UpdateSettings(s => s.ThemeMode = value);
        _themeService?.Apply(value, UseSystemAccentColor);
    }

    partial void OnUseSystemAccentColorChanged(bool value)
    {
        if (_isInitializing) return;
        _storageService.UpdateSettings(s => s.UseSystemAccentColor = value);
        _themeService?.Apply(SelectedThemeMode, value);
    }

    partial void OnStartWithWindowsChanged(bool value)
    {
        if (_isInitializing) return;
        _autostartService.SetEnabled(value);
        _storageService.UpdateSettings(s => s.StartWithWindows = value);
    }

    partial void OnStartMinimizedToTrayChanged(bool value)
    {
        if (_isInitializing) return;
        _storageService.UpdateSettings(s => s.StartMinimizedToTray = value);
    }

    partial void OnLaunchTimeoutSecondsChanged(int value)
    {
        if (_isInitializing) return;
        int clamped = Math.Clamp(value, 2, 60);
        _storageService.UpdateSettings(s => s.LaunchTimeoutMs = clamped * 1000);
    }

    partial void OnQuickSwitcherHotkeyChanged(HotkeyBinding? value)
    {
        if (_isInitializing) return;

        if (value is null || !value.IsValid)
        {
            QuickSwitcherHotkeyError = null;
            _storageService.UpdateSettings(s =>
            {
                s.QuickSwitcherEnabled = false;
                s.QuickSwitcherHotkey = null;
            });
            _mainViewModel.RegisterQuickSwitcherHotkey(null, false, out _);
            return;
        }

        if (_mainViewModel.HasQuickSwitcherHotkeyConflict(value))
        {
            QuickSwitcherHotkeyError = $"Комбинация {value.DisplayText} уже используется.";
            return;
        }

        if (!_mainViewModel.RegisterQuickSwitcherHotkey(value, true, out string? error))
        {
            QuickSwitcherHotkeyError = error ?? "Не удалось зарегистрировать комбинацию.";
            return;
        }

        QuickSwitcherHotkeyError = null;
        HotkeyBinding cloned = value.Clone();
        _storageService.UpdateSettings(s =>
        {
            s.QuickSwitcherEnabled = true;
            s.QuickSwitcherHotkey = cloned;
        });
    }

    partial void OnSmartSnapEnabledChanged(bool value)
    {
        if (_isInitializing) return;
        AppSettings updated = _storageService.UpdateSettings(s => s.SmartSnapEnabled = value);
        _smartSnapService.ReloadSettings(updated);
    }

    partial void OnSmartSnapEdgeEnabledChanged(bool value)
    {
        if (_isInitializing) return;
        AppSettings updated = _storageService.UpdateSettings(s => s.SmartSnapEdgeEnabled = value);
        _smartSnapService.ReloadSettings(updated);
    }

    partial void OnSmartSnapShiftGridEnabledChanged(bool value)
    {
        if (_isInitializing) return;
        AppSettings updated = _storageService.UpdateSettings(s => s.SmartSnapShiftGridEnabled = value);
        _smartSnapService.ReloadSettings(updated);
    }

    partial void OnSmartSnapGridModifierChanged(SnapGridModifierKey value)
    {
        if (_isInitializing) return;
        AppSettings updated = _storageService.UpdateSettings(s => s.SmartSnapGridModifier = value);
        _smartSnapService.ReloadSettings(updated);
    }

    partial void OnSmartSnapGridOpacityPercentChanged(int value)
    {
        if (_isInitializing) return;
        int clamped = Math.Clamp(value, 15, 85);
        AppSettings updated = _storageService.UpdateSettings(s => s.SmartSnapGridOpacity = clamped / 100.0);
        _smartSnapService.ReloadSettings(updated);
    }

    partial void OnSmartSnapShowFullScreenChanged(bool value)
    {
        if (_isInitializing) return;
        AppSettings updated = _storageService.UpdateSettings(s => s.SmartSnapShowFullScreen = value);
        _smartSnapService.ReloadSettings(updated);
    }

    partial void OnSmartSnapShowHalvesChanged(bool value)
    {
        if (_isInitializing) return;
        AppSettings updated = _storageService.UpdateSettings(s => s.SmartSnapShowHalves = value);
        _smartSnapService.ReloadSettings(updated);
    }

    partial void OnSmartSnapShowQuartersChanged(bool value)
    {
        if (_isInitializing) return;
        AppSettings updated = _storageService.UpdateSettings(s => s.SmartSnapShowQuarters = value);
        _smartSnapService.ReloadSettings(updated);
    }

    partial void OnSmartSnapShowThirdsChanged(bool value)
    {
        if (_isInitializing) return;
        AppSettings updated = _storageService.UpdateSettings(s => s.SmartSnapShowThirds = value);
        _smartSnapService.ReloadSettings(updated);
    }

    [RelayCommand]
    private void SelectGridColor(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex))
        {
            return;
        }

        string normalized = hex.Trim();
        foreach (SnapColorSwatchViewModel swatch in GridColorSwatches)
        {
            swatch.IsSelected = string.Equals(swatch.Hex, normalized, StringComparison.OrdinalIgnoreCase);
        }

        AppSettings updated = _storageService.UpdateSettings(s => s.SmartSnapGridColorHex = normalized);
        _smartSnapService.ReloadSettings(updated);
    }

    private void InitializeColorSwatches(string? selectedHex)
    {
        GridColorSwatches.Clear();
        (string Hex, string Name, bool IsAuto)[] presets =
        [
            (AppSettings.AutoGridColorValue, "Как в Windows", true),
            ("#EF4444", "Красный", false),
            ("#EC4899", "Розовый", false),
            ("#8B5CF6", "Фиолетовый", false),
            ("#6366F1", "Индиго", false),
            ("#2563EB", "Синий", false),
            ("#06B6D4", "Голубой", false),
            ("#14B8A6", "Бирюзовый", false),
            ("#10B981", "Зелёный", false),
            ("#84CC16", "Салатовый", false),
            ("#EAB308", "Жёлтый", false),
            ("#F97316", "Оранжевый", false),
            ("#94A3B8", "Серый", false)
        ];

        string target = string.IsNullOrWhiteSpace(selectedHex)
            ? AppSettings.AutoGridColorValue
            : selectedHex.Trim();
        bool anyMatched = presets.Any(p => string.Equals(p.Hex, target, StringComparison.OrdinalIgnoreCase));
        if (!anyMatched)
        {
            target = AppSettings.AutoGridColorValue;
        }

        foreach ((string hex, string name, bool isAuto) in presets)
        {
            GridColorSwatches.Add(new SnapColorSwatchViewModel(
                hex,
                name,
                string.Equals(hex, target, StringComparison.OrdinalIgnoreCase),
                isAuto));
        }
    }

    partial void OnTitleButtonEnabledChanged(bool value)
    {
        if (_isInitializing) return;
        AppSettings updated = _storageService.UpdateSettings(s => s.TitleButtonEnabled = value);
        _titleButtonService.ReloadSettings(updated);
    }

    partial void OnAutoRestoreOnDisplayChangeChanged(bool value)
    {
        if (_isInitializing) return;
        AppSettings updated = _storageService.UpdateSettings(s => s.AutoRestoreOnDisplayChange = value);
        _displayChangeMonitorService.ReloadSettings(updated);
    }

    partial void OnVerboseLoggingEnabledChanged(bool value)
    {
        if (_isInitializing) return;
        _storageService.UpdateSettings(s => s.VerboseLoggingEnabled = value);
        if (_logger is not null)
        {
            _logger.VerboseEnabled = value;
        }
    }

    [RelayCommand]
    private async Task PreviewSnapGridAsync()
    {
        await _smartSnapService.ShowGridPreviewAsync(TimeSpan.FromSeconds(2));
    }

    partial void OnAutoCheckUpdatesEnabledChanged(bool value)
    {
        if (_isInitializing) return;
        AppSettings updated = _storageService.UpdateSettings(s => s.AutoCheckUpdatesEnabled = value);
        _updateService.ReloadSettings(updated);
    }

    partial void OnUpdateCheckIntervalHoursChanged(int value)
    {
        if (_isInitializing) return;
        int normalized = AppSettings.AllowedUpdateCheckIntervalsHours.Contains(value) ? value : 6;
        AppSettings updated = _storageService.UpdateSettings(s => s.UpdateCheckIntervalHours = normalized);
        _updateService.ReloadSettings(updated);
    }

    [RelayCommand]
    private async Task CheckForUpdatesAsync()
    {
        if (IsCheckingUpdates)
        {
            return;
        }

        IsCheckingUpdates = true;
        UpdateStatusText = "Проверка...";

        try
        {
            UpdateCheckResult result = await _updateService.CheckForUpdatesAsync(isManual: true);
            switch (result.Status)
            {
                case UpdateCheckStatus.UpdateAvailable when result.Update is not null:
                    _manualFoundUpdate = result.Update;
                    UpdateStatusText = $"Доступна версия {result.Update.Version}";
                    HasUpdateAction = true;
                    UpdateActionButtonText = $"Обновить до {result.Update.DisplayVersion}";
                    break;
                case UpdateCheckStatus.UpToDate:
                case UpdateCheckStatus.NotModified:
                    _manualFoundUpdate = null;
                    UpdateStatusText = "Установлена актуальная версия";
                    HasUpdateAction = false;
                    UpdateActionButtonText = string.Empty;
                    break;
                default:
                    UpdateStatusText = result.ErrorMessage ?? "Не удалось проверить обновления";
                    break;
            }
        }
        finally
        {
            IsCheckingUpdates = false;
        }
    }

    [RelayCommand]
    private void OpenUpdateDialog()
    {
        UpdateInfo? target = _manualFoundUpdate ?? _updateService.AvailableUpdate;
        if (target is not null)
        {
            UpdateDialogRequested?.Invoke(target);
        }
    }

    private void OnAvailableUpdateChanged()
    {
        System.Windows.Application.Current?.Dispatcher.BeginInvoke(SyncUpdateStateFromService);
    }

    private void SyncUpdateStateFromService()
    {
        UpdateInfo? available = _updateService.AvailableUpdate;
        if (available is not null && _updateService.HasVisibleUpdate)
        {
            _manualFoundUpdate = available;
            UpdateStatusText = $"Доступна версия {available.Version}";
            HasUpdateAction = true;
            UpdateActionButtonText = $"Обновить до {available.DisplayVersion}";
        }
        else if (available is null)
        {
            _manualFoundUpdate = null;
            HasUpdateAction = false;
            UpdateActionButtonText = string.Empty;
            if (!IsCheckingUpdates && UpdateStatusText.StartsWith("Доступна версия", StringComparison.Ordinal))
            {
                UpdateStatusText = "Установлена актуальная версия";
            }
        }
        else
        {
            // Версия пропущена пользователем, но при ручной проверке _manualFoundUpdate остаётся доступным.
            HasUpdateAction = false;
            UpdateActionButtonText = string.Empty;
            if (!IsCheckingUpdates)
            {
                UpdateStatusText = "Установлена актуальная версия";
            }
        }
    }

    [RelayCommand]
    private void AddExcludedProcess()
    {
        string normalized = TitleButtonVisibilityRules.NormalizeProcessName(NewExcludedProcessName);
        if (string.IsNullOrWhiteSpace(normalized))
        {
            return;
        }

        bool added = false;
        AppSettings updated = _storageService.UpdateSettings(s =>
        {
            s.TitleButtonExcludedProcesses ??= [];
            if (!TitleButtonVisibilityRules.IsProcessExcluded(normalized, s.TitleButtonExcludedProcesses))
            {
                s.TitleButtonExcludedProcesses.Add(normalized);
                added = true;
            }
        });

        if (added)
        {
            RefreshExcludedProcesses(updated.TitleButtonExcludedProcesses);
            _titleButtonService.ReloadSettings(updated);
        }

        NewExcludedProcessName = string.Empty;
    }

    [RelayCommand]
    private void RemoveExcludedProcess(string? processName)
    {
        if (string.IsNullOrWhiteSpace(processName))
        {
            return;
        }

        int removed = 0;
        AppSettings updated = _storageService.UpdateSettings(s =>
        {
            s.TitleButtonExcludedProcesses ??= [];
            removed = s.TitleButtonExcludedProcesses.RemoveAll(p =>
                string.Equals(TitleButtonVisibilityRules.NormalizeProcessName(p), processName, StringComparison.OrdinalIgnoreCase));
        });

        if (removed > 0)
        {
            RefreshExcludedProcesses(updated.TitleButtonExcludedProcesses);
            _titleButtonService.ReloadSettings(updated);
        }
    }

    [RelayCommand]
    private async Task ExportPresetsAsync()
    {
        if (_mainViewModel.Presets.Count == 0)
        {
            _mainViewModel.NotifyUser("Экспорт пресетов", "Список пресетов пуст — нечего сохранять.", isWarning: true);
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = "Экспорт пресетов DeskCast",
            Filter = "Пресеты DeskCast (*.json)|*.json|Все файлы (*.*)|*.*",
            DefaultExt = ".json",
            FileName = $"deskcast-presets-{DateTime.Now:yyyy-MM-dd}.json"
        };

        if (dialog.ShowDialog() != true)
        {
            return;
        }

        try
        {
            await _storageService.ExportPresetsAsync(dialog.FileName, _mainViewModel.Presets);
            _mainViewModel.NotifyUser(
                "Экспорт завершён",
                $"Сохранено пресетов: {_mainViewModel.Presets.Count}.");
        }
        catch (Exception ex)
        {
            _mainViewModel.NotifyUser("Ошибка экспорта", ex.Message, isWarning: true);
        }
    }

    [RelayCommand]
    private async Task ImportPresetsAsync()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Импорт пресетов DeskCast",
            Filter = "Пресеты DeskCast (*.json)|*.json|Все файлы (*.*)|*.*",
            DefaultExt = ".json"
        };

        if (dialog.ShowDialog() != true)
        {
            return;
        }

        try
        {
            IReadOnlyList<Preset> imported = await _storageService.ImportPresetsAsync(dialog.FileName);
            int addedCount = _mainViewModel.ImportAndMergePresets(imported);
            _mainViewModel.NotifyUser(
                "Импорт завершён",
                $"Добавлено пресетов: {addedCount}. Существующие пресеты сохранены.");
        }
        catch (Exception ex)
        {
            _mainViewModel.NotifyUser("Ошибка импорта", ex.Message, isWarning: true);
        }
    }

    [RelayCommand]
    private void OpenDataFolder()
    {
        Process.Start(new ProcessStartInfo
        {
            FileName = "explorer.exe",
            Arguments = $"\"{DataDirectory}\"",
            UseShellExecute = true
        });
    }

    private void OnExcludedProcessesChangedFromService()
    {
        AppSettings latest = _storageService.LoadSettings();
        RefreshExcludedProcesses(latest.TitleButtonExcludedProcesses);
    }

    private void RefreshExcludedProcesses(IEnumerable<string>? items)
    {
        ExcludedProcesses.Clear();
        if (items is null)
        {
            return;
        }

        foreach (string item in items
                     .Where(p => !string.IsNullOrWhiteSpace(p))
                     .Select(TitleButtonVisibilityRules.NormalizeProcessName)
                     .Distinct(StringComparer.OrdinalIgnoreCase)
                     .OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            ExcludedProcesses.Add(item);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _titleButtonService.ExcludedProcessesChanged -= OnExcludedProcessesChangedFromService;
        _updateService.AvailableUpdateChanged -= OnAvailableUpdateChanged;
    }
}
