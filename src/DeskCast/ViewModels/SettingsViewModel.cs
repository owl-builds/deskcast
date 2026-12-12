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
public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly IStorageService _storageService;
    private readonly IAutostartService _autostartService;
    private readonly MainViewModel _mainViewModel;
    private readonly ISmartSnapService _smartSnapService;
    private readonly ITitleButtonService _titleButtonService;
    private readonly IDisplayChangeMonitorService _displayChangeMonitorService;
    private readonly IUpdateService _updateService;
    private readonly AppSettings _settings;
    private UpdateInfo? _manualFoundUpdate;
    private bool _isInitializing = true;

    [ObservableProperty]
    private bool _startWithWindows;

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
        IUpdateService updateService)
    {
        _storageService = storageService;
        _autostartService = autostartService;
        _mainViewModel = mainViewModel;
        _smartSnapService = smartSnapService;
        _titleButtonService = titleButtonService;
        _displayChangeMonitorService = displayChangeMonitorService;
        _updateService = updateService;
        _settings = _storageService.LoadSettings();

        _startWithWindows = _autostartService.IsEnabled();
        _startMinimizedToTray = _settings.StartMinimizedToTray;
        _launchTimeoutSeconds = Math.Clamp(_settings.LaunchTimeoutMs / 1000, 2, 60);
        _quickSwitcherHotkey = _settings.QuickSwitcherEnabled
            ? _settings.QuickSwitcherHotkey?.Clone()
            : null;

        _smartSnapEnabled = _settings.SmartSnapEnabled;
        _smartSnapEdgeEnabled = _settings.SmartSnapEdgeEnabled;
        _smartSnapShiftGridEnabled = _settings.SmartSnapShiftGridEnabled;
        _smartSnapGridModifier = _settings.SmartSnapGridModifier;
        _smartSnapGridOpacityPercent = Math.Clamp((int)Math.Round(_settings.SmartSnapGridOpacity * 100), 15, 85);
        _smartSnapShowFullScreen = _settings.SmartSnapShowFullScreen;
        _smartSnapShowHalves = _settings.SmartSnapShowHalves;
        _smartSnapShowQuarters = _settings.SmartSnapShowQuarters;
        _smartSnapShowThirds = _settings.SmartSnapShowThirds;

        InitializeColorSwatches(_settings.SmartSnapGridColorHex);

        _titleButtonEnabled = _settings.TitleButtonEnabled;
        _autoRestoreOnDisplayChange = _settings.AutoRestoreOnDisplayChange;
        _autoCheckUpdatesEnabled = _settings.AutoCheckUpdatesEnabled;
        _updateCheckIntervalHours = AppSettings.AllowedUpdateCheckIntervalsHours.Contains(_settings.UpdateCheckIntervalHours)
            ? _settings.UpdateCheckIntervalHours
            : 6;
        RefreshExcludedProcesses(_settings.TitleButtonExcludedProcesses);

        _titleButtonService.ExcludedProcessesChanged += OnExcludedProcessesChangedFromService;
        _updateService.AvailableUpdateChanged += OnAvailableUpdateChanged;
        SyncUpdateStateFromService();
        _isInitializing = false;
    }

    partial void OnStartWithWindowsChanged(bool value)
    {
        if (_isInitializing) return;
        _settings.StartWithWindows = value;
        _autostartService.SetEnabled(value);
        _storageService.SaveSettings(_settings);
    }

    partial void OnStartMinimizedToTrayChanged(bool value)
    {
        if (_isInitializing) return;
        _settings.StartMinimizedToTray = value;
        _storageService.SaveSettings(_settings);
    }

    partial void OnLaunchTimeoutSecondsChanged(int value)
    {
        if (_isInitializing) return;
        int clamped = Math.Clamp(value, 2, 60);
        _settings.LaunchTimeoutMs = clamped * 1000;
        _storageService.SaveSettings(_settings);
    }

    partial void OnQuickSwitcherHotkeyChanged(HotkeyBinding? value)
    {
        if (_isInitializing) return;

        if (value is null || !value.IsValid)
        {
            QuickSwitcherHotkeyError = null;
            _settings.QuickSwitcherEnabled = false;
            _settings.QuickSwitcherHotkey = null;
            _storageService.SaveSettings(_settings);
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
        _settings.QuickSwitcherEnabled = true;
        _settings.QuickSwitcherHotkey = value.Clone();
        _storageService.SaveSettings(_settings);
    }

    partial void OnSmartSnapEnabledChanged(bool value)
    {
        if (_isInitializing) return;
        _settings.SmartSnapEnabled = value;
        _storageService.SaveSettings(_settings);
        _smartSnapService.ReloadSettings(_settings);
    }

    partial void OnSmartSnapEdgeEnabledChanged(bool value)
    {
        if (_isInitializing) return;
        _settings.SmartSnapEdgeEnabled = value;
        _storageService.SaveSettings(_settings);
        _smartSnapService.ReloadSettings(_settings);
    }

    partial void OnSmartSnapShiftGridEnabledChanged(bool value)
    {
        if (_isInitializing) return;
        _settings.SmartSnapShiftGridEnabled = value;
        _storageService.SaveSettings(_settings);
        _smartSnapService.ReloadSettings(_settings);
    }

    partial void OnSmartSnapGridModifierChanged(SnapGridModifierKey value)
    {
        if (_isInitializing) return;
        _settings.SmartSnapGridModifier = value;
        _storageService.SaveSettings(_settings);
        _smartSnapService.ReloadSettings(_settings);
    }

    partial void OnSmartSnapGridOpacityPercentChanged(int value)
    {
        if (_isInitializing) return;
        int clamped = Math.Clamp(value, 15, 85);
        _settings.SmartSnapGridOpacity = clamped / 100.0;
        _storageService.SaveSettings(_settings);
        _smartSnapService.ReloadSettings(_settings);
    }

    partial void OnSmartSnapShowFullScreenChanged(bool value)
    {
        if (_isInitializing) return;
        _settings.SmartSnapShowFullScreen = value;
        _storageService.SaveSettings(_settings);
        _smartSnapService.ReloadSettings(_settings);
    }

    partial void OnSmartSnapShowHalvesChanged(bool value)
    {
        if (_isInitializing) return;
        _settings.SmartSnapShowHalves = value;
        _storageService.SaveSettings(_settings);
        _smartSnapService.ReloadSettings(_settings);
    }

    partial void OnSmartSnapShowQuartersChanged(bool value)
    {
        if (_isInitializing) return;
        _settings.SmartSnapShowQuarters = value;
        _storageService.SaveSettings(_settings);
        _smartSnapService.ReloadSettings(_settings);
    }

    partial void OnSmartSnapShowThirdsChanged(bool value)
    {
        if (_isInitializing) return;
        _settings.SmartSnapShowThirds = value;
        _storageService.SaveSettings(_settings);
        _smartSnapService.ReloadSettings(_settings);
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

        _settings.SmartSnapGridColorHex = normalized;
        _storageService.SaveSettings(_settings);
        _smartSnapService.ReloadSettings(_settings);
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
        _settings.TitleButtonEnabled = value;
        _storageService.SaveSettings(_settings);
        _titleButtonService.ReloadSettings(_settings);
    }

    partial void OnAutoRestoreOnDisplayChangeChanged(bool value)
    {
        if (_isInitializing) return;
        _settings.AutoRestoreOnDisplayChange = value;
        _storageService.SaveSettings(_settings);
        _displayChangeMonitorService.ReloadSettings(_settings);
    }

    partial void OnAutoCheckUpdatesEnabledChanged(bool value)
    {
        if (_isInitializing) return;
        _settings.AutoCheckUpdatesEnabled = value;
        _storageService.SaveSettings(_settings);
        _updateService.ReloadSettings(_settings);
    }

    partial void OnUpdateCheckIntervalHoursChanged(int value)
    {
        if (_isInitializing) return;
        int normalized = AppSettings.AllowedUpdateCheckIntervalsHours.Contains(value) ? value : 6;
        _settings.UpdateCheckIntervalHours = normalized;
        _storageService.SaveSettings(_settings);
        _updateService.ReloadSettings(_settings);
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

        _settings.TitleButtonExcludedProcesses ??= [];
        if (!TitleButtonVisibilityRules.IsProcessExcluded(normalized, _settings.TitleButtonExcludedProcesses))
        {
            _settings.TitleButtonExcludedProcesses.Add(normalized);
            _storageService.SaveSettings(_settings);
            RefreshExcludedProcesses(_settings.TitleButtonExcludedProcesses);
            _titleButtonService.ReloadSettings(_settings);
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

        _settings.TitleButtonExcludedProcesses ??= [];
        int removed = _settings.TitleButtonExcludedProcesses.RemoveAll(p =>
            string.Equals(TitleButtonVisibilityRules.NormalizeProcessName(p), processName, StringComparison.OrdinalIgnoreCase));

        if (removed > 0)
        {
            _storageService.SaveSettings(_settings);
            RefreshExcludedProcesses(_settings.TitleButtonExcludedProcesses);
            _titleButtonService.ReloadSettings(_settings);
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
        _settings.TitleButtonExcludedProcesses = latest.TitleButtonExcludedProcesses ?? [];
        RefreshExcludedProcesses(_settings.TitleButtonExcludedProcesses);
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
}
