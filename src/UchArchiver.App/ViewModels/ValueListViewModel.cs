using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace UchArchiver.App.ViewModels;

/// <summary>A multi-value input (actors, tags) with autocomplete suggestions for the text being typed.</summary>
public sealed partial class ValueListViewModel(Func<string, IReadOnlyList<string>> suggest) : ObservableObject
{
    public ObservableCollection<string> Items { get; } = [];

    [ObservableProperty] private string _input = "";
    [ObservableProperty] private IReadOnlyList<string> _suggestions = [];

    partial void OnInputChanged(string value) => Suggestions = suggest(value);

    /// <summary>Adds the typed values (separated by "," or ";"), skipping blanks and duplicates.</summary>
    [RelayCommand]
    private void Add()
    {
        foreach (var raw in Input.Split([',', ';']))
        {
            var value = raw.Trim();
            if (value.Length > 0 && !Items.Contains(value, StringComparer.OrdinalIgnoreCase)) Items.Add(value);
        }
        Input = "";
    }

    [RelayCommand]
    private void Remove(string? item)
    {
        if (item is not null) Items.Remove(item);
    }
}
