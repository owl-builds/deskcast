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
    private readonly List<Preset> _allPresets = [];

    public IIconService IconService { get; }

    public ObservableCollection<QuickSwitcherPresetItem> Items { get; } = [];

    [ObservableProperty]
    private QuickSwitcherPresetItem? _selectedItem;

    [ObservableProperty]
    private IReadOnlyList<MonitorInfo> _monitors = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSearchActive))]
    private string _searchQuery = string.Empty;

    public bool IsSearchActive => !string.IsNullOrWhiteSpace(SearchQuery);

    public string EmptyStateText => _allPresets.Count == 0
        ? "Нет сохранённых пресетов"
        : "Ничего не найдено";

    public QuickSwitcherViewModel(IIconService iconService)
    {
        IconService = iconService;
    }

    partial void OnSearchQueryChanged(string value)
    {
        ApplyFilter(SelectedItem?.Preset.Id);
    }

    public void Refresh(IEnumerable<Preset> presets, IReadOnlyList<MonitorInfo> monitors, Guid? preferredPresetId = null)
    {
        Monitors = monitors;
        _allPresets.Clear();
        _allPresets.AddRange(presets);

        if (!string.IsNullOrEmpty(SearchQuery))
        {
            SearchQuery = string.Empty;
        }
        else
        {
            ApplyFilter(preferredPresetId);
        }

        if (preferredPresetId.HasValue)
        {
            SelectedItem = Items.FirstOrDefault(i => i.Preset.Id == preferredPresetId.Value) ?? Items.FirstOrDefault();
        }
        else
        {
            SelectedItem = Items.FirstOrDefault();
        }

        OnPropertyChanged(nameof(EmptyStateText));
    }

    private void ApplyFilter(Guid? preferredPresetId)
    {
        string query = SearchQuery.Trim();
        Items.Clear();

        int index = 1;
        foreach (Preset preset in _allPresets)
        {
            if (!MatchesQuery(preset, query))
            {
                continue;
            }

            Items.Add(new QuickSwitcherPresetItem(index++, preset));
        }

        SelectedItem = preferredPresetId.HasValue
            ? Items.FirstOrDefault(i => i.Preset.Id == preferredPresetId.Value) ?? Items.FirstOrDefault()
            : Items.FirstOrDefault();

        OnPropertyChanged(nameof(EmptyStateText));
    }

    private static bool MatchesQuery(Preset preset, string query)
    {
        if (string.IsNullOrEmpty(query))
        {
            return true;
        }

        if (preset.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return preset.Windows.Any(w =>
            !string.IsNullOrWhiteSpace(w.ProcessName) &&
            w.ProcessName.Contains(query, StringComparison.OrdinalIgnoreCase));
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
