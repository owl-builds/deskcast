using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;

namespace DeskCast.Core.Models;

/// <summary>
/// Тип дополнительного действия при активации пресета.
/// </summary>
public enum PresetActionKind
{
    OpenUrl,
    RunCommand
}

/// <summary>
/// Дополнительное действие пресета: открытие ссылки или запуск программы/команды.
/// </summary>
public sealed class PresetAction : ObservableObject
{
    private bool _isEnabled = true;
    private PresetActionKind _kind = PresetActionKind.OpenUrl;
    private string _target = string.Empty;
    private string? _arguments;
    private string? _label;

    public Guid Id { get; set; } = Guid.NewGuid();

    public bool IsEnabled
    {
        get => _isEnabled;
        set => SetProperty(ref _isEnabled, value);
    }

    public PresetActionKind Kind
    {
        get => _kind;
        set
        {
            if (SetProperty(ref _kind, value))
            {
                OnPropertyChanged(nameof(KindLabel));
                OnPropertyChanged(nameof(DisplayTitle));
            }
        }
    }

    public string Target
    {
        get => _target;
        set
        {
            if (SetProperty(ref _target, value))
            {
                OnPropertyChanged(nameof(DisplayTitle));
                OnPropertyChanged(nameof(DisplayDetails));
            }
        }
    }

    public string? Arguments
    {
        get => _arguments;
        set
        {
            if (SetProperty(ref _arguments, value))
            {
                OnPropertyChanged(nameof(DisplayDetails));
            }
        }
    }

    public string? Label
    {
        get => _label;
        set
        {
            if (SetProperty(ref _label, value))
            {
                OnPropertyChanged(nameof(DisplayTitle));
            }
        }
    }

    [JsonIgnore]
    public string KindLabel => Kind == PresetActionKind.OpenUrl ? "Сайт" : "Программа";

    [JsonIgnore]
    public string DisplayTitle => !string.IsNullOrWhiteSpace(Label)
        ? Label.Trim()
        : Target;

    [JsonIgnore]
    public string DisplayDetails => string.IsNullOrWhiteSpace(Arguments)
        ? $"{KindLabel} • {Target}"
        : $"{KindLabel} • {Target} {Arguments}";

    public PresetAction CloneWithNewId() => new()
    {
        Id = Guid.NewGuid(),
        IsEnabled = IsEnabled,
        Kind = Kind,
        Target = Target,
        Arguments = Arguments,
        Label = Label
    };
}
