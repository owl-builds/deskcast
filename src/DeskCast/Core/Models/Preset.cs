using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;

namespace DeskCast.Core.Models;

/// <summary>
/// Политика обработки лишних окон, не входящих в пресет (Этап 2).
/// </summary>
public enum ExtraWindowsPolicy
{
    Keep,
    Minimize,
    Close
}

/// <summary>
/// Пресет раскладки окон.
/// </summary>
public sealed class Preset : ObservableObject
{
    private string _name = "Новый пресет";
    private HotkeyBinding? _hotkey;
    private ExtraWindowsPolicy _extraWindowsPolicy = ExtraWindowsPolicy.Keep;
    private List<WindowSnapshot> _windows = [];
    private string? _audioOutputDeviceId;
    private string? _audioOutputDeviceName;
    private ObservableCollection<PresetAction> _actions = [];
    private bool _isLastApplied;

    public Guid Id { get; set; } = Guid.NewGuid();

    public string Name
    {
        get => _name;
        set => SetProperty(ref _name, value);
    }

    public HotkeyBinding? Hotkey
    {
        get => _hotkey;
        set => SetProperty(ref _hotkey, value);
    }

    public ExtraWindowsPolicy ExtraWindowsPolicy
    {
        get => _extraWindowsPolicy;
        set
        {
            if (SetProperty(ref _extraWindowsPolicy, value))
            {
                OnPropertyChanged(nameof(ExtraWindowsPolicyLabel));
            }
        }
    }

    [System.Text.Json.Serialization.JsonIgnore]
    public string ExtraWindowsPolicyLabel => ExtraWindowsPolicy switch
    {
        ExtraWindowsPolicy.Minimize => "Свернуть лишние",
        ExtraWindowsPolicy.Close => "Закрыть лишние",
        _ => "Оставить лишние"
    };
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;

    public string? AudioOutputDeviceId
    {
        get => _audioOutputDeviceId;
        set
        {
            if (SetProperty(ref _audioOutputDeviceId, value))
            {
                OnPropertyChanged(nameof(HasAudioDevice));
            }
        }
    }

    public string? AudioOutputDeviceName
    {
        get => _audioOutputDeviceName;
        set => SetProperty(ref _audioOutputDeviceName, value);
    }

    public ObservableCollection<PresetAction> Actions
    {
        get => _actions;
        set
        {
            if (SetProperty(ref _actions, value ?? []))
            {
                OnPropertyChanged(nameof(HasEnabledActions));
            }
        }
    }

    public List<WindowSnapshot> Windows
    {
        get => _windows;
        set
        {
            if (SetProperty(ref _windows, value))
            {
                OnPropertyChanged(nameof(WindowsCountLabel));
            }
        }
    }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool HasAudioDevice => !string.IsNullOrWhiteSpace(AudioOutputDeviceId);

    [System.Text.Json.Serialization.JsonIgnore]
    public bool HasEnabledActions => Actions is not null && Actions.Any(a => a.IsEnabled);

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsLastApplied
    {
        get => _isLastApplied;
        set => SetProperty(ref _isLastApplied, value);
    }

    public void NotifyMetadataIndicatorsChanged()
    {
        OnPropertyChanged(nameof(HasAudioDevice));
        OnPropertyChanged(nameof(HasEnabledActions));
    }

    [System.Text.Json.Serialization.JsonIgnore]
    public string WindowsCountLabel => FormatWindowsCount(Windows.Count);

    public void NotifyWindowsCountChanged()
    {
        OnPropertyChanged(nameof(Windows));
        OnPropertyChanged(nameof(WindowsCountLabel));
    }

    public static string FormatWindowsCount(int count)
    {
        int abs = Math.Abs(count);
        int mod100 = abs % 100;
        if (mod100 is >= 11 and <= 14)
        {
            return $"{count} окон";
        }

        return (abs % 10) switch
        {
            1 => $"{count} окно",
            >= 2 and <= 4 => $"{count} окна",
            _ => $"{count} окон"
        };
    }
}

/// <summary>
/// Корневая модель файла presets.json.
/// </summary>
public sealed class PresetsFile
{
    public int SchemaVersion { get; set; } = 1;
    public List<Preset> Presets { get; set; } = [];
}
