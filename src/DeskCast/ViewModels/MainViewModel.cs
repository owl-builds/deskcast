using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DeskCast.Core.Models;
using DeskCast.Core.Services;
using DeskCast.Core.Services.Interfaces;

namespace DeskCast.ViewModels;

/// <summary>
/// Главная ViewModel управления пресетами, снятием раскладок и глобальными хоткеями.
/// </summary>
public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private const string PresetActionPrefix = "preset:";
    public const string QuickSwitcherActionId = "system:quick_switcher";

    private readonly IStorageService _storageService;
    private readonly IWindowEnumerator _windowEnumerator;
    private readonly IPresetApplier _presetApplier;
    private readonly IHotkeyService _hotkeyService;
    private readonly IMonitorService _monitorService;
    private readonly ITitleButtonService _titleButtonService;
    private readonly IAudioDeviceService _audioDeviceService;
    private readonly IDisplayChangeMonitorService _displayChangeMonitorService;
    private readonly IAppLogger _logger;

    private sealed record DeletedPresetUndoEntry(Preset Preset, int OriginalIndex, bool WasLastApplied);

    private CancellationTokenSource? _applyCts;
    private bool _isUserCancelRequested;
    private DeletedPresetUndoEntry? _pendingUndoDelete;
    private Timer? _undoExpireTimer;
    private readonly object _undoSync = new();
    private bool _disposed;

    public IIconService IconService { get; }
    public ObservableCollection<Preset> Presets { get; } = [];
    public ObservableCollection<Preset> FilteredPresets { get; } = [];
    public ObservableCollection<MonitorInfo> Monitors { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedPreset))]
    [NotifyPropertyChangedFor(nameof(CanDeleteSelectedPreset))]
    private Preset? _selectedPreset;

    [ObservableProperty]
    private PresetEditorViewModel? _selectedEditor;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotApplying))]
    [NotifyPropertyChangedFor(nameof(CanDeleteSelectedPreset))]
    [NotifyPropertyChangedFor(nameof(CanDragDropPresets))]
    private bool _isApplying;

    public bool IsNotApplying => !IsApplying;
    public bool HasSelectedPreset => SelectedPreset is not null;
    public bool CanDeleteSelectedPreset => HasSelectedPreset && IsNotApplying;
    public bool CanDragDropPresets => !IsSearchActive && IsNotApplying;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSearchActive))]
    [NotifyPropertyChangedFor(nameof(IsSearchBoxVisible))]
    [NotifyPropertyChangedFor(nameof(CanDragDropPresets))]
    private string _searchQuery = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSearchBoxVisible))]
    private bool _isSearchExplicitlyOpened;

    public bool IsSearchActive => !string.IsNullOrWhiteSpace(SearchQuery);
    public bool IsSearchBoxVisible => Presets.Count >= 6 || IsSearchExplicitlyOpened || IsSearchActive;

    [ObservableProperty]
    private bool _canUndoDelete;

    [ObservableProperty]
    private string _undoDeleteMessage = string.Empty;

    [ObservableProperty]
    private string _applyProgressText = string.Empty;

    [ObservableProperty]
    private string _statusMessage = string.Empty;

    [ObservableProperty]
    private string _monitorsSummary = string.Empty;

    [ObservableProperty]
    private string _monitorsCountBadge = string.Empty;

    [ObservableProperty]
    private string _monitorsTooltipText = string.Empty;

    [ObservableProperty]
    private Guid? _lastAppliedPresetId;

    public Preset? LastAppliedPreset =>
        LastAppliedPresetId.HasValue
            ? Presets.FirstOrDefault(p => p.Id == LastAppliedPresetId.Value)
            : null;

    public event Action<string, string, bool>? NotificationRequested;
    public event Action? PresetsChanged;
    public event Action? QuickSwitcherRequested;
    public Func<nint>? ActiveMainWindowHandleProvider { get; set; }

    public MainViewModel(
        IStorageService storageService,
        IWindowEnumerator windowEnumerator,
        IPresetApplier presetApplier,
        IHotkeyService hotkeyService,
        IMonitorService monitorService,
        ITitleButtonService titleButtonService,
        IAudioDeviceService audioDeviceService,
        IDisplayChangeMonitorService displayChangeMonitorService,
        IIconService iconService,
        IAppLogger logger)
    {
        _storageService = storageService;
        _windowEnumerator = windowEnumerator;
        _presetApplier = presetApplier;
        _hotkeyService = hotkeyService;
        _monitorService = monitorService;
        _titleButtonService = titleButtonService;
        _audioDeviceService = audioDeviceService;
        _displayChangeMonitorService = displayChangeMonitorService;
        IconService = iconService;
        _logger = logger;

        _hotkeyService.HotkeyPressed += OnHotkeyPressed;
        _displayChangeMonitorService.DisplayTopologyChanged += OnDisplayTopologyChanged;
        _displayChangeMonitorService.DisplayConfigurationSettled += OnDisplayConfigurationSettled;
        LoadPresets();
        LoadLastAppliedPresetId();
        RefreshMonitorsSummary();
    }

    public void InitializeHotkeys()
    {
        _hotkeyService.Initialize();
        RegisterAllHotkeys();
    }

    public void RefreshMonitorsSummary()
    {
        var monitors = _monitorService.GetMonitors();
        Monitors.Clear();
        foreach (MonitorInfo monitor in monitors)
        {
            Monitors.Add(monitor);
        }

        MonitorsSummary = monitors.Count == 0
            ? "Мониторы не обнаружены"
            : $"Мониторов: {monitors.Count} ({string.Join(" | ", monitors.Select(m => m.DisplayLabel))})";

        MonitorsCountBadge = FormatMonitorsCount(monitors.Count);
        MonitorsTooltipText = monitors.Count == 0
            ? "Мониторы не обнаружены"
            : string.Join(
                Environment.NewLine,
                monitors.Select(m => m.IsPrimary ? $"{m.BadgeLabel} (Основной)" : m.BadgeLabel));
    }

    private static string FormatMonitorsCount(int count)
    {
        if (count <= 0)
        {
            return "Нет мониторов";
        }

        int mod100 = count % 100;
        if (mod100 is >= 11 and <= 14)
        {
            return $"{count} мониторов";
        }

        return (count % 10) switch
        {
            1 => $"{count} монитор",
            >= 2 and <= 4 => $"{count} монитора",
            _ => $"{count} мониторов"
        };
    }

    partial void OnSelectedEditorChanged(PresetEditorViewModel? oldValue, PresetEditorViewModel? newValue)
    {
        oldValue?.Dispose();
    }

    partial void OnSelectedPresetChanged(Preset? value)
    {
        SelectedEditor = value is null
            ? null
            : new PresetEditorViewModel(
                value,
                IconService,
                SaveEditedPresetMetadata,
                HasHotkeyConflict,
                _audioDeviceService,
                onHotkeySaved: RegisterPresetHotkey);
    }

    [RelayCommand]
    private void CapturePreset()
    {
        StatusMessage = "Снятие пресета...";
        try
        {
            RefreshMonitorsSummary();
            string defaultName = $"Пресет {Presets.Count + 1}";
            Preset captured = _windowEnumerator.CapturePreset(defaultName);

            if (captured.Windows.Count == 0)
            {
                NotificationRequested?.Invoke("Снимок не создан", "Нет открытых несвёрнутых окон.", true);
                return;
            }

            captured.Hotkey = FindNextAvailableStockHotkey();

            Presets.Add(captured);
            RefreshFilteredPresets();
            SelectedPreset = captured;
            PersistPresets();
            RegisterPresetHotkey(captured);
            PresetsChanged?.Invoke();

            string countLabel = Preset.FormatWindowsCount(captured.Windows.Count);
            NotificationRequested?.Invoke("Пресет сохранён", $"Захвачено: {countLabel}.", false);
        }
        finally
        {
            StatusMessage = string.Empty;
        }
    }

    private HotkeyBinding? FindNextAvailableStockHotkey()
    {
        const HotkeyModifiers stockModifiers = HotkeyModifiers.Control | HotkeyModifiers.Alt;
        for (int digit = 1; digit <= 9; digit++)
        {
            int virtualKey = 0x30 + digit;
            var candidate = new HotkeyBinding
            {
                Modifiers = stockModifiers,
                VirtualKey = virtualKey,
                DisplayText = HotkeyBinding.FormatDisplayText(stockModifiers, virtualKey)
            };

            bool isTaken = Presets.Any(p => p.Hotkey is not null && p.Hotkey.Equals(candidate));
            if (!isTaken)
            {
                return candidate;
            }
        }

        return null;
    }

    [RelayCommand]
    private void RecaptureSelectedPreset()
    {
        if (SelectedPreset is null)
        {
            return;
        }

        StatusMessage = $"Переснятие «{SelectedPreset.Name}»...";
        try
        {
            RefreshMonitorsSummary();
            Preset captured = _windowEnumerator.CapturePreset(SelectedPreset.Name);
            if (captured.Windows.Count == 0)
            {
                NotificationRequested?.Invoke("Переснятие отменено", "Нет открытых несвёрнутых окон.", true);
                return;
            }

            SelectedPreset.Windows = captured.Windows;
            SelectedPreset.UpdatedAtUtc = DateTime.UtcNow;
            SelectedPreset.NotifyWindowsCountChanged();

            SelectedEditor = new PresetEditorViewModel(
                SelectedPreset,
                IconService,
                SaveEditedPresetMetadata,
                HasHotkeyConflict,
                _audioDeviceService,
                onHotkeySaved: RegisterPresetHotkey);
            PersistPresets();
            PresetsChanged?.Invoke();

            string countLabel = Preset.FormatWindowsCount(SelectedPreset.Windows.Count);
            NotificationRequested?.Invoke("Пресет обновлён", $"Захвачено: {countLabel}.", false);
        }
        finally
        {
            StatusMessage = string.Empty;
        }
    }

    [RelayCommand]
    private async Task ApplySelectedPresetAsync()
    {
        if (SelectedPreset is null)
        {
            return;
        }

        await ApplyPresetAsync(SelectedPreset);
    }

    partial void OnSearchQueryChanged(string value)
    {
        RefreshFilteredPresets();
    }

    public void OpenSearch()
    {
        IsSearchExplicitlyOpened = true;
        OnPropertyChanged(nameof(IsSearchBoxVisible));
    }

    [RelayCommand]
    private void ClearSearch()
    {
        SearchQuery = string.Empty;
        IsSearchExplicitlyOpened = false;
    }

    private void RefreshFilteredPresets()
    {
        Preset? previousSelection = SelectedPreset;
        string query = SearchQuery.Trim();

        FilteredPresets.Clear();
        foreach (Preset preset in Presets)
        {
            if (string.IsNullOrEmpty(query) ||
                preset.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                FilteredPresets.Add(preset);
            }
        }

        if (previousSelection is not null && FilteredPresets.Contains(previousSelection))
        {
            SelectedPreset = previousSelection;
        }
        else if (SelectedPreset is not null && !FilteredPresets.Contains(SelectedPreset))
        {
            SelectedPreset = FilteredPresets.FirstOrDefault();
        }

        OnPropertyChanged(nameof(IsSearchBoxVisible));
        OnPropertyChanged(nameof(IsSearchActive));
        OnPropertyChanged(nameof(CanDragDropPresets));
    }

    public bool MovePreset(int oldIndex, int newIndex)
    {
        if (IsSearchActive || IsApplying ||
            oldIndex < 0 || oldIndex >= Presets.Count ||
            newIndex < 0 || newIndex >= Presets.Count ||
            oldIndex == newIndex)
        {
            return false;
        }

        Preset moved = Presets[oldIndex];
        Presets.Move(oldIndex, newIndex);
        FilteredPresets.Move(oldIndex, newIndex);
        SelectedPreset = moved;
        PersistPresets();
        PresetsChanged?.Invoke();
        return true;
    }

    [RelayCommand]
    private void DeleteSelectedPreset()
    {
        if (SelectedPreset is null || IsApplying)
        {
            return;
        }

        Preset toRemove = SelectedPreset;
        int originalIndex = Presets.IndexOf(toRemove);
        bool wasLastApplied = LastAppliedPresetId == toRemove.Id;

        _hotkeyService.Unregister(PresetActionPrefix + toRemove.Id);
        Presets.Remove(toRemove);
        if (wasLastApplied)
        {
            SetLastAppliedPresetId(null);
        }

        RefreshFilteredPresets();
        SelectedPreset = FilteredPresets.FirstOrDefault() ?? Presets.FirstOrDefault();

        PersistPresets();
        PresetsChanged?.Invoke();

        lock (_undoSync)
        {
            _pendingUndoDelete = new DeletedPresetUndoEntry(toRemove, originalIndex, wasLastApplied);
            _undoExpireTimer?.Dispose();
            _undoExpireTimer = new Timer(
                OnUndoExpireElapsed,
                null,
                TimeSpan.FromSeconds(5),
                Timeout.InfiniteTimeSpan);
        }

        UndoDeleteMessage = $"Пресет «{toRemove.Name}» удалён";
        CanUndoDelete = true;
    }

    private void OnUndoExpireElapsed(object? state)
    {
        if (_disposed)
        {
            return;
        }

        System.Windows.Threading.Dispatcher? dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is not null && !dispatcher.HasShutdownStarted && !dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(DismissUndoDelete);
            return;
        }

        DismissUndoDelete();
    }

    [RelayCommand]
    private void UndoDeletePreset()
    {
        DeletedPresetUndoEntry? entry;
        lock (_undoSync)
        {
            entry = _pendingUndoDelete;
            _pendingUndoDelete = null;
            _undoExpireTimer?.Dispose();
            _undoExpireTimer = null;
        }

        CanUndoDelete = false;
        UndoDeleteMessage = string.Empty;

        if (entry is null)
        {
            return;
        }

        int insertIndex = Math.Clamp(entry.OriginalIndex, 0, Presets.Count);
        Presets.Insert(insertIndex, entry.Preset);
        if (entry.WasLastApplied)
        {
            SetLastAppliedPresetId(entry.Preset.Id);
        }

        RefreshFilteredPresets();
        SelectedPreset = entry.Preset;
        PersistPresets();
        RegisterPresetHotkey(entry.Preset);
        PresetsChanged?.Invoke();
    }

    [RelayCommand]
    private void DismissUndoDelete()
    {
        lock (_undoSync)
        {
            _pendingUndoDelete = null;
            _undoExpireTimer?.Dispose();
            _undoExpireTimer = null;
        }

        CanUndoDelete = false;
        UndoDeleteMessage = string.Empty;
    }

    [RelayCommand]
    private void CancelApply()
    {
        if (!IsApplying)
        {
            return;
        }

        _isUserCancelRequested = true;
        ApplyProgressText = "Отмена...";
        StatusMessage = "Отмена применения...";
        _applyCts?.Cancel();
    }

    [RelayCommand]
    private void RemoveWindowFromPreset(WindowSnapshotItemViewModel? item)
    {
        if (item is null || SelectedEditor is null)
        {
            return;
        }

        SelectedEditor.RemoveWindow(item);
    }

    public async Task ApplyPresetAsync(Preset preset, bool launchMissingApps = true)
    {
        _applyCts?.Cancel();
        _applyCts?.Dispose();
        _applyCts = new CancellationTokenSource();
        _isUserCancelRequested = false;
        CancellationToken ct = _applyCts.Token;

        int enabledCount = preset.Windows.Count(w => w.IsEnabled);
        IsApplying = true;
        _titleButtonService.SetSuspended(true);
        ApplyProgressText = enabledCount > 0
            ? $"Применение: 0 из {enabledCount}..."
            : $"Применение «{preset.Name}»...";
        StatusMessage = $"Применение «{preset.Name}»...";

        var progress = new Progress<(int Done, int Total)>(p =>
        {
            if (p.Total > 0)
            {
                ApplyProgressText = $"Применение: {p.Done} из {p.Total}...";
                StatusMessage = $"Применение «{preset.Name}»: {p.Done} из {p.Total}...";
            }
        });

        try
        {
            nint anchorHwnd = ActiveMainWindowHandleProvider?.Invoke() ?? nint.Zero;
            PresetApplyResult result = await _presetApplier.ApplyAsync(
                preset,
                ct,
                anchorHwnd,
                progress: progress,
                launchMissingApps: launchMissingApps);

            var details = new List<string>
            {
                $"перемещено: {result.AppliedCount}",
                $"запущено: {result.LaunchedCount}"
            };

            if (result.ExtraMinimizedCount > 0)
            {
                details.Add($"свёрнуто лишних: {result.ExtraMinimizedCount}");
            }

            if (result.ExtraClosedCount > 0)
            {
                details.Add($"закрыто лишних: {result.ExtraClosedCount}");
            }

            if (result.AudioSwitched)
            {
                details.Add(string.IsNullOrWhiteSpace(result.AudioDeviceName)
                    ? "звук переключён"
                    : $"звук: {result.AudioDeviceName}");
            }

            if (result.ActionsExecutedCount > 0)
            {
                details.Add($"действий: {result.ActionsExecutedCount}");
            }

            if (result.SkippedElevatedCount > 0)
            {
                details.Add($"UIPI (админ): {result.SkippedElevatedCount}");
            }

            if (result.SkippedHungCount > 0)
            {
                details.Add($"зависших: {result.SkippedHungCount}");
            }

            string summary = string.Join(", ", details);
            SetLastAppliedPresetId(preset.Id);

            bool hasWarnings = result.SkippedElevatedCount > 0 || result.SkippedHungCount > 0 || result.FailedItems.Count > 0;
            if (hasWarnings)
            {
                string warnText = summary;
                if (result.FailedItems.Count > 0)
                {
                    warnText += $"\nОшибки: {string.Join("; ", result.FailedItems.Take(3))}";
                }
                NotificationRequested?.Invoke($"Пресет «{preset.Name}» применён с предупреждениями", warnText, true);
            }
            else
            {
                NotificationRequested?.Invoke($"Пресет «{preset.Name}» применён", summary, false);
            }
        }
        catch (OperationCanceledException)
        {
            if (_isUserCancelRequested)
            {
                NotificationRequested?.Invoke("Применение отменено", $"Применение пресета «{preset.Name}» остановлено.", true);
            }
        }
        catch (Exception ex)
        {
            _logger.Error($"Ошибка при применении пресета «{preset.Name}»", ex);
            NotificationRequested?.Invoke("Ошибка применения пресета", ex.Message, true);
        }
        finally
        {
            ApplyProgressText = string.Empty;
            _isUserCancelRequested = false;
            StatusMessage = string.Empty;
            _titleButtonService.SetSuspended(false);
            IsApplying = false;
        }
    }

    public void NotifyUser(string title, string message, bool isWarning = false)
    {
        NotificationRequested?.Invoke(title, message, isWarning);
    }

    public int ImportAndMergePresets(IEnumerable<Preset> importedPresets)
    {
        AppSettings settings = _storageService.LoadSettings();
        HotkeyBinding? qsHotkey = settings.QuickSwitcherEnabled ? settings.QuickSwitcherHotkey : null;
        IReadOnlyList<Preset> merged = StorageService.MergeImportedPresets(Presets, importedPresets, qsHotkey);

        foreach (Preset preset in merged)
        {
            Presets.Add(preset);
            RegisterPresetHotkey(preset);
        }

        if (merged.Count > 0)
        {
            RefreshFilteredPresets();
            SyncLastAppliedFlags();
            SelectedPreset ??= merged[0];
            PersistPresets();
            PresetsChanged?.Invoke();
        }

        return merged.Count;
    }

    public async Task RestoreLastAppliedPresetAsync()
    {
        Preset? target = LastAppliedPreset;
        if (target is null)
        {
            return;
        }

        await ApplyPresetAsync(target);
    }

    /// <summary>
    /// Проверяет, что все требуемые мониторы пресета присутствуют в текущей топологии (предохранитель от DisplayPort-сна).
    /// </summary>
    public static bool AreRequiredMonitorsPresent(Preset preset, IReadOnlyList<MonitorInfo> currentMonitors)
    {
        var enabledWindows = preset.Windows.Where(w => w.IsEnabled).ToList();
        if (enabledWindows.Count == 0)
        {
            return true;
        }

        if (currentMonitors.Count == 0)
        {
            return false;
        }

        var requiredDeviceIds = enabledWindows
            .Select(w => w.MonitorDeviceId)
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (requiredDeviceIds.Count > 0)
        {
            var availableIds = new HashSet<string>(
                currentMonitors.Select(m => m.DeviceId).Where(id => !string.IsNullOrWhiteSpace(id)),
                StringComparer.OrdinalIgnoreCase);

            return requiredDeviceIds.All(availableIds.Contains);
        }

        var requiredDeviceNames = enabledWindows
            .Select(w => w.MonitorDeviceName)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (requiredDeviceNames.Count > 1)
        {
            var availableNames = new HashSet<string>(
                currentMonitors.Select(m => m.DeviceName).Where(name => !string.IsNullOrWhiteSpace(name)),
                StringComparer.OrdinalIgnoreCase);

            return requiredDeviceNames.All(availableNames.Contains);
        }

        return true;
    }

    private void OnDisplayTopologyChanged()
    {
        if (_disposed)
        {
            return;
        }

        RefreshMonitorsSummary();
    }

    private async void OnDisplayConfigurationSettled()
    {
        try
        {
            if (_disposed)
            {
                return;
            }

            RefreshMonitorsSummary();
            if (IsApplying)
            {
                return;
            }

            Preset? target = LastAppliedPreset;
            if (target is null)
            {
                return;
            }

            if (!AreRequiredMonitorsPresent(target, Monitors))
            {
                _logger.Info(
                    $"Автовосстановление пресета «{target.Name}» пропущено: не все мониторы пресета активны " +
                    $"(обнаружено мониторов: {Monitors.Count}).");
                return;
            }

            // При автовосстановлении после смены дисплеев перемещаем только уже открытые окна без запуска закрытых.
            await ApplyPresetAsync(target, launchMissingApps: false);
        }
        catch (Exception ex)
        {
            _logger.Error("Ошибка при автовосстановлении пресета после смены конфигурации мониторов", ex);
        }
    }

    private void LoadLastAppliedPresetId()
    {
        AppSettings settings = _storageService.LoadSettings();
        if (settings.LastAppliedPresetId.HasValue &&
            Presets.Any(p => p.Id == settings.LastAppliedPresetId.Value))
        {
            LastAppliedPresetId = settings.LastAppliedPresetId;
        }
        else
        {
            LastAppliedPresetId = null;
        }

        SyncLastAppliedFlags();
    }

    private void SetLastAppliedPresetId(Guid? presetId)
    {
        if (LastAppliedPresetId == presetId)
        {
            return;
        }

        LastAppliedPresetId = presetId;
        SyncLastAppliedFlags();
        _storageService.UpdateSettings(s => s.LastAppliedPresetId = presetId);
        PresetsChanged?.Invoke();
    }

    private void SyncLastAppliedFlags()
    {
        foreach (Preset preset in Presets)
        {
            preset.IsLastApplied = LastAppliedPresetId.HasValue && preset.Id == LastAppliedPresetId.Value;
        }
    }

    private void LoadPresets()
    {
        Presets.Clear();
        PresetsFile file = _storageService.LoadPresets();
        foreach (Preset preset in file.Presets)
        {
            Presets.Add(preset);
        }

        RefreshFilteredPresets();
        SelectedPreset = FilteredPresets.FirstOrDefault() ?? Presets.FirstOrDefault();
    }

    private bool SaveEditedPresetMetadata(Preset preset)
    {
        PersistPresets();
        PresetsChanged?.Invoke();
        return true;
    }

    private void PersistPresets()
    {
        var file = new PresetsFile
        {
            SchemaVersion = 1,
            Presets = Presets.ToList()
        };
        _storageService.SavePresets(file);
    }

    private bool HasHotkeyConflict(Guid currentPresetId, HotkeyBinding? binding)
    {
        if (binding is null || !binding.IsValid)
        {
            return false;
        }

        if (Presets.Any(p => p.Id != currentPresetId && p.Hotkey is not null && p.Hotkey.Equals(binding)))
        {
            return true;
        }

        AppSettings settings = _storageService.LoadSettings();
        return settings.QuickSwitcherEnabled &&
               settings.QuickSwitcherHotkey is { IsValid: true } qsHotkey &&
               qsHotkey.Equals(binding);
    }

    public bool HasQuickSwitcherHotkeyConflict(HotkeyBinding? binding)
    {
        if (binding is null || !binding.IsValid)
        {
            return false;
        }

        return Presets.Any(p => p.Hotkey is not null && p.Hotkey.Equals(binding));
    }

    public bool RegisterQuickSwitcherHotkey(HotkeyBinding? binding, bool enabled, out string? errorMessage)
    {
        errorMessage = null;
        _hotkeyService.Unregister(QuickSwitcherActionId);

        if (!enabled || binding is null || !binding.IsValid)
        {
            return true;
        }

        return _hotkeyService.Register(QuickSwitcherActionId, binding, out errorMessage);
    }

    private void RegisterAllHotkeys()
    {
        _hotkeyService.UnregisterAll();
        foreach (Preset preset in Presets)
        {
            RegisterPresetHotkey(preset);
        }

        AppSettings settings = _storageService.LoadSettings();
        if (settings.QuickSwitcherEnabled &&
            settings.QuickSwitcherHotkey is { IsValid: true } qsHotkey &&
            !RegisterQuickSwitcherHotkey(qsHotkey, true, out string? error) &&
            !string.IsNullOrWhiteSpace(error))
        {
            NotificationRequested?.Invoke("Конфликт хоткея быстрого выбора", error, true);
        }
    }

    private void RegisterPresetHotkey(Preset preset)
    {
        string actionId = PresetActionPrefix + preset.Id;
        _hotkeyService.Unregister(actionId);

        if (preset.Hotkey is null || !preset.Hotkey.IsValid)
        {
            return;
        }

        if (!_hotkeyService.Register(actionId, preset.Hotkey, out string? error) && !string.IsNullOrWhiteSpace(error))
        {
            NotificationRequested?.Invoke("Конфликт горячей клавиши", error, true);
        }
    }

    private async void OnHotkeyPressed(string actionId)
    {
        if (string.Equals(actionId, QuickSwitcherActionId, StringComparison.Ordinal))
        {
            RefreshMonitorsSummary();
            QuickSwitcherRequested?.Invoke();
            return;
        }

        if (!actionId.StartsWith(PresetActionPrefix, StringComparison.Ordinal))
        {
            return;
        }

        if (Guid.TryParse(actionId[PresetActionPrefix.Length..], out Guid presetId))
        {
            Preset? preset = Presets.FirstOrDefault(p => p.Id == presetId);
            if (preset is not null)
            {
                await ApplyPresetAsync(preset);
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _hotkeyService.HotkeyPressed -= OnHotkeyPressed;
        _displayChangeMonitorService.DisplayTopologyChanged -= OnDisplayTopologyChanged;
        _displayChangeMonitorService.DisplayConfigurationSettled -= OnDisplayConfigurationSettled;

        SelectedEditor = null;

        _applyCts?.Cancel();
        _applyCts?.Dispose();
        _applyCts = null;

        lock (_undoSync)
        {
            _pendingUndoDelete = null;
            _undoExpireTimer?.Dispose();
            _undoExpireTimer = null;
        }
    }
}
