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
public sealed partial class MainViewModel : ObservableObject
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

    private CancellationTokenSource? _applyCts;

    public IIconService IconService { get; }
    public ObservableCollection<Preset> Presets { get; } = [];
    public ObservableCollection<MonitorInfo> Monitors { get; } = [];

    [ObservableProperty]
    private Preset? _selectedPreset;

    [ObservableProperty]
    private PresetEditorViewModel? _selectedEditor;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotApplying))]
    private bool _isApplying;

    public bool IsNotApplying => !IsApplying;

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

    partial void OnSelectedPresetChanged(Preset? value)
    {
        SelectedEditor = value is null
            ? null
            : new PresetEditorViewModel(value, IconService, SaveEditedPreset, HasHotkeyConflict, _audioDeviceService);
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

            SelectedEditor = new PresetEditorViewModel(SelectedPreset, IconService, SaveEditedPreset, HasHotkeyConflict, _audioDeviceService);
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

    [RelayCommand]
    private void DeleteSelectedPreset()
    {
        if (SelectedPreset is null)
        {
            return;
        }

        Preset toRemove = SelectedPreset;
        _hotkeyService.Unregister(PresetActionPrefix + toRemove.Id);
        Presets.Remove(toRemove);
        if (LastAppliedPresetId == toRemove.Id)
        {
            SetLastAppliedPresetId(null);
        }
        SelectedPreset = Presets.FirstOrDefault();

        PersistPresets();
        PresetsChanged?.Invoke();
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

    public async Task ApplyPresetAsync(Preset preset)
    {
        _applyCts?.Cancel();
        _applyCts?.Dispose();
        _applyCts = new CancellationTokenSource();
        CancellationToken ct = _applyCts.Token;

        IsApplying = true;
        _titleButtonService.SetSuspended(true);
        StatusMessage = $"Применение «{preset.Name}»...";

        try
        {
            nint anchorHwnd = ActiveMainWindowHandleProvider?.Invoke() ?? nint.Zero;
            PresetApplyResult result = await _presetApplier.ApplyAsync(preset, ct, anchorHwnd);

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
            // Отмена не требует сохранения текста в нижней строке.
        }
        catch (Exception ex)
        {
            _logger.Error($"Ошибка при применении пресета «{preset.Name}»", ex);
            NotificationRequested?.Invoke("Ошибка применения пресета", ex.Message, true);
        }
        finally
        {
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

    private async void OnDisplayConfigurationSettled()
    {
        RefreshMonitorsSummary();
        if (IsApplying)
        {
            return;
        }

        await RestoreLastAppliedPresetAsync();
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
    }

    private void SetLastAppliedPresetId(Guid? presetId)
    {
        if (LastAppliedPresetId == presetId)
        {
            return;
        }

        LastAppliedPresetId = presetId;
        AppSettings settings = _storageService.LoadSettings();
        settings.LastAppliedPresetId = presetId;
        _storageService.SaveSettings(settings);
        PresetsChanged?.Invoke();
    }

    private void LoadPresets()
    {
        Presets.Clear();
        PresetsFile file = _storageService.LoadPresets();
        foreach (Preset preset in file.Presets)
        {
            Presets.Add(preset);
        }

        SelectedPreset = Presets.FirstOrDefault();
    }

    private bool SaveEditedPreset(Preset preset)
    {
        PersistPresets();
        RegisterPresetHotkey(preset);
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
}
