using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DeskCast.Core.Models;
using DeskCast.Core.Services;
using DeskCast.Core.Services.Interfaces;
using Microsoft.Win32;

namespace DeskCast.ViewModels;

/// <summary>
/// Вариант выбора аудиоустройства для пресета.
/// </summary>
public sealed record AudioDeviceOption(string? DeviceId, string DisplayName, string RawName);

/// <summary>
/// Вариант выбора типа дополнительного действия пресета.
/// </summary>
public sealed record PresetActionKindOption(PresetActionKind Kind, string Label, string TargetPlaceholder);

/// <summary>
/// Вариант политики обработки лишних окон для отображения в редакторе.
/// </summary>
public sealed record ExtraWindowsPolicyOption(ExtraWindowsPolicy Value, string Label, string Description);

/// <summary>
/// Элемент списка окон внутри редактора пресета.
/// </summary>
public sealed partial class WindowSnapshotItemViewModel : ObservableObject
{
    public WindowSnapshot Model { get; }
    public ImageSource Icon { get; }

    [ObservableProperty]
    private bool _isEnabled;

    public Guid Id => Model.Id;
    public string ProcessName => Model.ProcessName;
    public string Title => Model.Title;
    public string DisplaySubtitle => !string.IsNullOrWhiteSpace(Model.ExplorerPath) ? Model.ExplorerPath : Model.Title;
    public bool IsUwp => Model.IsUwp;

    public string MonitorLabel
    {
        get
        {
            string orientation = Model.MonitorOrientation == MonitorOrientation.Portrait ? "Верт." : "Гориз.";
            string monitorName = FormatMonitorName(Model.MonitorDeviceName);
            return $"{monitorName} ({orientation})";
        }
    }

    private static string FormatMonitorName(string deviceName)
    {
        if (string.IsNullOrWhiteSpace(deviceName))
        {
            return "Неизвестный монитор";
        }

        const string prefix = @"\\.\DISPLAY";
        if (deviceName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
            int.TryParse(deviceName[prefix.Length..], out int num) &&
            num > 0)
        {
            return $"Монитор {num}";
        }

        return deviceName;
    }

    public string BoundsLabel => Model.WindowState == SavedWindowState.Maximized
        ? "Развёрнуто на весь экран"
        : $"{Model.VisibleBounds.Left}, {Model.VisibleBounds.Top} • {Model.VisibleBounds.Width}×{Model.VisibleBounds.Height}";

    public WindowSnapshotItemViewModel(WindowSnapshot model, ImageSource icon)
    {
        Model = model;
        Icon = icon;
        _isEnabled = model.IsEnabled;
    }

    partial void OnIsEnabledChanged(bool value)
    {
        Model.IsEnabled = value;
    }
}

/// <summary>
/// ViewModel редактора выбранного пресета.
/// </summary>
public sealed partial class PresetEditorViewModel : ObservableObject, IDisposable
{
    public static readonly TimeSpan DefaultNameSaveDebounceDelay = TimeSpan.FromMilliseconds(350);

    private readonly Preset _preset;
    private readonly Func<Preset, bool> _onSaveRequested;
    private readonly Action<Preset>? _onHotkeySaved;
    private readonly Func<Guid, HotkeyBinding?, bool> _hasHotkeyConflict;
    private readonly IAudioDeviceService? _audioDeviceService;
    private readonly TimeSpan _nameSaveDebounceDelay;
    private readonly object _debounceSync = new();
    private Timer? _nameSaveDebounceTimer;
    private bool _hasPendingNameSave;
    private bool _syncingSelection;
    private bool _suppressAudioSave;
    private bool _disposed;

    public static IReadOnlyList<ExtraWindowsPolicyOption> PolicyOptions { get; } =
    [
        new(ExtraWindowsPolicy.Keep, "Оставить", "Окна вне пресета остаются на своих местах."),
        new(ExtraWindowsPolicy.Minimize, "Свернуть", "Сворачивает все остальные открытые окна в панель задач."),
        new(ExtraWindowsPolicy.Close, "Закрыть", "Мягко закрывает лишние программы (несохранённые файлы предложат сохранить).")
    ];

    public static IReadOnlyList<PresetActionKindOption> ActionKindOptions { get; } =
    [
        new(PresetActionKind.OpenUrl, "Открыть сайт", "Например, https://github.com"),
        new(PresetActionKind.RunCommand, "Запустить файл", "Путь к .exe, скрипту или команде")
    ];

    [ObservableProperty]
    private string _name;

    [ObservableProperty]
    private HotkeyBinding? _hotkey;

    [ObservableProperty]
    private string? _hotkeyConflictMessage;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ExtraWindowsPolicyDescription))]
    private ExtraWindowsPolicy _extraWindowsPolicy;

    [ObservableProperty]
    private WindowSnapshotItemViewModel? _selectedWindow;

    [ObservableProperty]
    private Guid? _selectedWindowId;

    [ObservableProperty]
    private int _minimapRefreshToken;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsMinimapTabSelected))]
    [NotifyPropertyChangedFor(nameof(IsWindowsListTabSelected))]
    [NotifyPropertyChangedFor(nameof(IsActionsTabSelected))]
    private int _activeTabIndex;

    public bool IsMinimapTabSelected => ActiveTabIndex == 0;
    public bool IsWindowsListTabSelected => ActiveTabIndex == 1;
    public bool IsActionsTabSelected => ActiveTabIndex == 2;
    public string WindowsTabTitle => $"Список окон · {Windows.Count}";

    public string ActionsTabTitle
    {
        get
        {
            int count = Actions.Count + (string.IsNullOrWhiteSpace(SelectedAudioDeviceId) ? 0 : 1);
            return count > 0 ? $"Действия · {count}" : "Действия";
        }
    }

    [ObservableProperty]
    private string? _selectedAudioDeviceId;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NewActionTargetPlaceholder))]
    private PresetActionKind _newActionKind = PresetActionKind.OpenUrl;

    [ObservableProperty]
    private string _newActionTarget = string.Empty;

    [ObservableProperty]
    private string _newActionArguments = string.Empty;

    [ObservableProperty]
    private string _newActionLabel = string.Empty;

    [ObservableProperty]
    private string? _newActionError;

    public string NewActionTargetPlaceholder =>
        ActionKindOptions.FirstOrDefault(o => o.Kind == NewActionKind)?.TargetPlaceholder ?? "Адрес или путь";

    partial void OnNewActionKindChanged(PresetActionKind value)
    {
        NewActionError = null;
    }

    partial void OnNewActionTargetChanged(string value)
    {
        NewActionError = null;
    }

    [RelayCommand]
    private void SelectMinimapTab() => ActiveTabIndex = 0;

    [RelayCommand]
    private void SelectWindowsListTab() => ActiveTabIndex = 1;

    [RelayCommand]
    private void SelectActionsTab() => ActiveTabIndex = 2;

    public Guid PresetId => _preset.Id;
    public ObservableCollection<WindowSnapshotItemViewModel> Windows { get; } = [];
    public ObservableCollection<AudioDeviceOption> AudioDeviceOptions { get; } = [];
    public ObservableCollection<PresetAction> Actions { get; } = [];
    public IReadOnlyList<WindowSnapshot> WindowSnapshots => _preset.Windows;

    public string ExtraWindowsPolicyDescription =>
        PolicyOptions.FirstOrDefault(o => o.Value == ExtraWindowsPolicy)?.Description ?? string.Empty;

    public PresetEditorViewModel(
        Preset preset,
        IIconService iconService,
        Func<Preset, bool> onSaveRequested,
        Func<Guid, HotkeyBinding?, bool> hasHotkeyConflict,
        IAudioDeviceService? audioDeviceService = null,
        Action<Preset>? onHotkeySaved = null,
        TimeSpan? nameSaveDebounceDelay = null)
    {
        _preset = preset;
        _onSaveRequested = onSaveRequested;
        _onHotkeySaved = onHotkeySaved;
        _hasHotkeyConflict = hasHotkeyConflict;
        _audioDeviceService = audioDeviceService;
        _nameSaveDebounceDelay = nameSaveDebounceDelay ?? DefaultNameSaveDebounceDelay;
        _name = preset.Name;
        _hotkey = preset.Hotkey?.Clone();
        _extraWindowsPolicy = preset.ExtraWindowsPolicy;

        foreach (WindowSnapshot win in preset.Windows)
        {
            var item = new WindowSnapshotItemViewModel(win, iconService.GetIcon(win));
            item.PropertyChanged += OnWindowItemPropertyChanged;
            Windows.Add(item);
        }

        _preset.Actions ??= [];
        foreach (PresetAction action in _preset.Actions)
        {
            action.PropertyChanged += OnActionPropertyChanged;
            Actions.Add(action);
        }

        RefreshAudioDevices();
        SelectedWindow = Windows.FirstOrDefault();
    }

    private void OnWindowItemPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        if (e.PropertyName == nameof(WindowSnapshotItemViewModel.IsEnabled))
        {
            MinimapRefreshToken++;
        }

        SaveMetadataOnly();
    }

    private void OnActionPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        if (e.PropertyName == nameof(PresetAction.IsEnabled))
        {
            _preset.NotifyMetadataIndicatorsChanged();
        }

        SaveMetadataOnly();
    }

    partial void OnNameChanged(string value)
    {
        if (_disposed)
        {
            return;
        }

        _preset.Name = string.IsNullOrWhiteSpace(value) ? "Без названия" : value.Trim();
        ScheduleDebouncedNameSave();
    }

    public void NormalizeNameOnBlur()
    {
        if (_disposed)
        {
            return;
        }

        string normalized = string.IsNullOrWhiteSpace(Name) ? "Без названия" : Name.Trim();
        if (!string.Equals(Name, normalized, StringComparison.Ordinal))
        {
            Name = normalized;
        }

        FlushPendingSave();
    }

    public void FlushPendingSave()
    {
        bool shouldSave;
        lock (_debounceSync)
        {
            _nameSaveDebounceTimer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            shouldSave = _hasPendingNameSave && !_disposed;
            _hasPendingNameSave = false;
        }

        if (shouldSave)
        {
            SaveMetadataOnly();
        }
    }

    private void ScheduleDebouncedNameSave()
    {
        if (_nameSaveDebounceDelay <= TimeSpan.Zero)
        {
            SaveMetadataOnly();
            return;
        }

        lock (_debounceSync)
        {
            if (_disposed)
            {
                return;
            }

            _hasPendingNameSave = true;
            if (_nameSaveDebounceTimer is null)
            {
                _nameSaveDebounceTimer = new Timer(
                    OnNameSaveDebounceElapsed,
                    null,
                    _nameSaveDebounceDelay,
                    Timeout.InfiniteTimeSpan);
            }
            else
            {
                _nameSaveDebounceTimer.Change(_nameSaveDebounceDelay, Timeout.InfiniteTimeSpan);
            }
        }
    }

    private void OnNameSaveDebounceElapsed(object? state)
    {
        if (_disposed)
        {
            return;
        }

        Dispatcher? dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is not null && !dispatcher.HasShutdownStarted && !dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(FlushPendingSave);
            return;
        }

        FlushPendingSave();
    }

    partial void OnHotkeyChanged(HotkeyBinding? value)
    {
        if (_disposed)
        {
            return;
        }

        if (value is not null && value.IsValid && _hasHotkeyConflict(_preset.Id, value))
        {
            HotkeyConflictMessage = $"Комбинация {value.DisplayText} уже назначена другому пресету или быстрому выбору.";
            return;
        }

        HotkeyConflictMessage = null;
        _preset.Hotkey = value?.Clone();
        SaveHotkey();
    }

    partial void OnExtraWindowsPolicyChanged(ExtraWindowsPolicy value)
    {
        if (_disposed)
        {
            return;
        }

        _preset.ExtraWindowsPolicy = value;
        SaveMetadataOnly();
    }

    partial void OnSelectedAudioDeviceIdChanged(string? value)
    {
        if (_suppressAudioSave || _disposed)
        {
            return;
        }

        AudioDeviceOption? chosen = AudioDeviceOptions.FirstOrDefault(o =>
            string.Equals(o.DeviceId, value, StringComparison.OrdinalIgnoreCase));

        _preset.AudioOutputDeviceId = string.IsNullOrWhiteSpace(value) ? null : value;
        _preset.AudioOutputDeviceName = string.IsNullOrWhiteSpace(value) ? null : chosen?.RawName;
        _preset.NotifyMetadataIndicatorsChanged();
        OnPropertyChanged(nameof(ActionsTabTitle));
        SaveMetadataOnly();
    }

    [RelayCommand]
    private void RefreshAudioDevices()
    {
        _suppressAudioSave = true;
        try
        {
            AudioDeviceOptions.Clear();
            AudioDeviceOptions.Add(new AudioDeviceOption(null, "Не менять", string.Empty));

            IReadOnlyList<AudioDeviceInfo> devices = _audioDeviceService?.GetPlaybackDevices() ?? [];
            foreach (AudioDeviceInfo dev in devices)
            {
                string label = dev.IsDefault ? $"{dev.Name} (по умолчанию)" : dev.Name;
                AudioDeviceOptions.Add(new AudioDeviceOption(dev.Id, label, dev.Name));
            }

            if (!string.IsNullOrWhiteSpace(_preset.AudioOutputDeviceId) &&
                !devices.Any(d => string.Equals(d.Id, _preset.AudioOutputDeviceId, StringComparison.OrdinalIgnoreCase)))
            {
                string savedName = string.IsNullOrWhiteSpace(_preset.AudioOutputDeviceName)
                    ? "Сохранённое устройство"
                    : _preset.AudioOutputDeviceName;
                AudioDeviceOptions.Add(new AudioDeviceOption(
                    _preset.AudioOutputDeviceId,
                    $"{savedName} (отключено)",
                    savedName));
            }

            SelectedAudioDeviceId = _preset.AudioOutputDeviceId;
        }
        finally
        {
            _suppressAudioSave = false;
        }

        OnPropertyChanged(nameof(ActionsTabTitle));
    }

    [RelayCommand]
    private void BrowseActionTarget()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Выберите программу, скрипт или файл",
            Filter = "Программы и скрипты (*.exe;*.bat;*.cmd;*.ps1;*.lnk)|*.exe;*.bat;*.cmd;*.ps1;*.lnk|Все файлы (*.*)|*.*"
        };

        if (dialog.ShowDialog() != true)
        {
            return;
        }

        NewActionTarget = dialog.FileName;
        if (string.IsNullOrWhiteSpace(NewActionLabel))
        {
            NewActionLabel = Path.GetFileNameWithoutExtension(dialog.FileName);
        }
    }

    [RelayCommand]
    private void AddAction()
    {
        NewActionError = null;
        string target;

        if (NewActionKind == PresetActionKind.OpenUrl)
        {
            if (!PresetActionRunner.TryNormalizeHttpUrl(NewActionTarget, out string normalizedUrl, out string? urlError))
            {
                NewActionError = urlError;
                return;
            }

            target = normalizedUrl;
        }
        else
        {
            if (!PresetActionRunner.TryValidateCommandTarget(NewActionTarget, out string cmdTarget, out string? cmdError))
            {
                NewActionError = cmdError;
                return;
            }

            target = cmdTarget;
        }

        var action = new PresetAction
        {
            Id = Guid.NewGuid(),
            IsEnabled = true,
            Kind = NewActionKind,
            Target = target,
            Label = string.IsNullOrWhiteSpace(NewActionLabel) ? null : NewActionLabel.Trim(),
            Arguments = NewActionKind == PresetActionKind.RunCommand && !string.IsNullOrWhiteSpace(NewActionArguments)
                ? NewActionArguments.Trim()
                : null
        };

        action.PropertyChanged += OnActionPropertyChanged;
        _preset.Actions.Add(action);
        Actions.Add(action);
        _preset.NotifyMetadataIndicatorsChanged();

        NewActionTarget = string.Empty;
        NewActionArguments = string.Empty;
        NewActionLabel = string.Empty;
        OnPropertyChanged(nameof(ActionsTabTitle));
        SaveMetadataOnly();
    }

    [RelayCommand]
    private void RemoveAction(PresetAction? action)
    {
        if (action is null)
        {
            return;
        }

        if (Actions.Remove(action))
        {
            action.PropertyChanged -= OnActionPropertyChanged;
            _preset.Actions.Remove(action);
            _preset.NotifyMetadataIndicatorsChanged();
            OnPropertyChanged(nameof(ActionsTabTitle));
            SaveMetadataOnly();
        }
    }

    partial void OnSelectedWindowChanged(WindowSnapshotItemViewModel? value)
    {
        if (_syncingSelection) return;
        _syncingSelection = true;
        try
        {
            SelectedWindowId = value?.Id;
        }
        finally
        {
            _syncingSelection = false;
        }
    }

    partial void OnSelectedWindowIdChanged(Guid? value)
    {
        if (_syncingSelection) return;
        _syncingSelection = true;
        try
        {
            SelectedWindow = value.HasValue
                ? Windows.FirstOrDefault(w => w.Id == value.Value)
                : null;
        }
        finally
        {
            _syncingSelection = false;
        }
    }

    public void RemoveWindow(WindowSnapshotItemViewModel item)
    {
        if (Windows.Remove(item))
        {
            item.PropertyChanged -= OnWindowItemPropertyChanged;
            _preset.Windows.Remove(item.Model);
            _preset.NotifyWindowsCountChanged();
            if (SelectedWindow?.Id == item.Id)
            {
                SelectedWindow = Windows.FirstOrDefault();
            }
            MinimapRefreshToken++;
            OnPropertyChanged(nameof(WindowsTabTitle));
            SaveMetadataOnly();
        }
    }

    private void SaveMetadataOnly()
    {
        if (_disposed)
        {
            return;
        }

        CancelPendingNameSaveTimer();
        _preset.UpdatedAtUtc = DateTime.UtcNow;
        _onSaveRequested(_preset);
    }

    private void SaveHotkey()
    {
        if (_disposed)
        {
            return;
        }

        CancelPendingNameSaveTimer();
        _preset.UpdatedAtUtc = DateTime.UtcNow;
        _onSaveRequested(_preset);
        _onHotkeySaved?.Invoke(_preset);
    }

    private void CancelPendingNameSaveTimer()
    {
        lock (_debounceSync)
        {
            _hasPendingNameSave = false;
            _nameSaveDebounceTimer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        // Сначала сбрасываем отложенное сохранение имени, чтобы не потерять правку при смене пресета.
        FlushPendingSave();

        lock (_debounceSync)
        {
            _disposed = true;
            _hasPendingNameSave = false;
            _nameSaveDebounceTimer?.Dispose();
            _nameSaveDebounceTimer = null;
        }

        foreach (WindowSnapshotItemViewModel item in Windows)
        {
            item.PropertyChanged -= OnWindowItemPropertyChanged;
        }

        foreach (PresetAction action in Actions)
        {
            action.PropertyChanged -= OnActionPropertyChanged;
        }
    }
}
