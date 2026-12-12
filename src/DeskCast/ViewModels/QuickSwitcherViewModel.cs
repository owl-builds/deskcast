using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using DeskCast.Core.Models;
using DeskCast.Core.Services.Interfaces;

namespace DeskCast.ViewModels;

/// <summary>
/// Элемент списка пресетов в оверлее Quick Switcher.
/// </summary>
public sealed class QuickSwitcherPresetItem
{
    public int Number { get; }
    public string NumberLabel => Number <= 9 ? Number.ToString() : "•";
    public Preset Preset { get; }

    public QuickSwitcherPresetItem(int number, Preset preset)
    {
        Number = number;
        Preset = preset;
    }
}

/// <summary>
/// ViewModel быстрого оверлея переключения пресетов (Quick Switcher).
/// </summary>
public sealed partial class QuickSwitcherViewModel : ObservableObject
{
    public IIconService IconService { get; }

    public ObservableCollection<QuickSwitcherPresetItem> Items { get; } = [];

    [ObservableProperty]
    private QuickSwitcherPresetItem? _selectedItem;

    [ObservableProperty]
    private IReadOnlyList<MonitorInfo> _monitors = [];

    public QuickSwitcherViewModel(IIconService iconService)
    {
        IconService = iconService;
    }

    public void Refresh(IEnumerable<Preset> presets, IReadOnlyList<MonitorInfo> monitors, Guid? preferredPresetId = null)
    {
        Monitors = monitors;
        Items.Clear();

        int index = 1;
        foreach (Preset preset in presets)
        {
            Items.Add(new QuickSwitcherPresetItem(index++, preset));
        }

        SelectedItem = preferredPresetId.HasValue
            ? Items.FirstOrDefault(i => i.Preset.Id == preferredPresetId.Value) ?? Items.FirstOrDefault()
            : Items.FirstOrDefault();
    }

    public void MoveSelection(int delta)
    {
        if (Items.Count == 0)
        {
            return;
        }

        int currentIndex = SelectedItem is not null ? Items.IndexOf(SelectedItem) : -1;
        int nextIndex = currentIndex < 0
            ? 0
            : (currentIndex + delta + Items.Count) % Items.Count;

        SelectedItem = Items[nextIndex];
    }

    public Preset? GetPresetByNumber(int number)
    {
        if (number is < 1 or > 9)
        {
            return null;
        }

        return Items.FirstOrDefault(i => i.Number == number)?.Preset;
    }
}
