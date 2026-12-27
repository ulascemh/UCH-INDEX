using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UchArchiver.App.Services;
using UchArchiver.Core.Storage;

namespace UchArchiver.App.ViewModels;

/// <summary>One file of the tag window.</summary>
public sealed partial class TaggedFileItem(string path, IReadOnlyList<string> tags) : ObservableObject
{
    public string Path { get; } = path;

    [ObservableProperty] private bool _isSelected;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TagsText))]
    private IReadOnlyList<string> _tags = tags;

    public string TagsText => string.Join(", ", Tags);
}

/// <summary>A tag of the selected files and how many of them have it.</summary>
public sealed record SelectedTag(string Tag, int Count)
{
    public string Label => $"{Tag} ({Count})";
}

/// <summary>Gives the files of one media archive their own tags, several files at a time.</summary>
public sealed partial class FileTagsViewModel : ObservableObject
{
    private readonly Func<string, IReadOnlyList<string>> _suggest;
    private readonly IDialogs _dialogs;
    private readonly Func<IReadOnlyDictionary<string, IReadOnlyList<string>>, Task> _save;
    private bool _changed;
    private bool _selectingMany;

    /// <param name="save">Receives the tags of every file, by relative path.</param>
    public FileTagsViewModel(string title, IEnumerable<(string Path, IReadOnlyList<string> Tags)> files,
        Func<string, IReadOnlyList<string>> suggest, IDialogs dialogs, Func<IReadOnlyDictionary<string, IReadOnlyList<string>>, Task> save)
    {
        Title = title;
        _suggest = suggest;
        _dialogs = dialogs;
        _save = save;
        Files = files.Select(f => new TaggedFileItem(f.Path, f.Tags)).ToList();
        if (Files.Count == 1) Files[0].IsSelected = true;
        foreach (var f in Files)
            f.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(TaggedFileItem.IsSelected)) SelectionChanged(); };
        SelectionChanged();
    }

    /// <summary>Raised once the tags are saved.</summary>
    public event Action? Completed;

    public string Title { get; }
    public IReadOnlyList<TaggedFileItem> Files { get; }
    public bool HasSaved { get; private set; }

    [ObservableProperty] private IReadOnlyList<SelectedTag> _selectedTags = [];
    [ObservableProperty] private string _selectionText = "";
    [ObservableProperty] private string _input = "";
    [ObservableProperty] private IReadOnlyList<string> _suggestions = [];
    [ObservableProperty] private string _message = "";
    [ObservableProperty] private bool _isBusy;

    private List<TaggedFileItem> Selected => Files.Where(f => f.IsSelected).ToList();

    /// <summary>Known tags, and those used in this list that are not saved yet.</summary>
    partial void OnInputChanged(string value)
    {
        var typed = value.Trim();
        Suggestions = typed.Length == 0 ? [] : _suggest(value)
            .Concat(Files.SelectMany(f => f.Tags).Where(t => MemoryIndex.Normalize(t).StartsWith(MemoryIndex.Normalize(typed), StringComparison.Ordinal)))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private void SelectionChanged()
    {
        if (_selectingMany) return;
        var selected = Selected;
        SelectionText = selected.Count switch
        {
            0 => "Select the files to tag",
            1 => "Tags for 1 selected file",
            var n => $"Tags for {n:N0} selected files",
        };
        SelectedTags = selected.SelectMany(f => f.Tags).GroupBy(t => t, StringComparer.OrdinalIgnoreCase)
            .Select(g => new SelectedTag(g.Key, g.Count())).ToList();
        Message = "";
    }

    [RelayCommand] private void SelectAll() => SelectMany(true);

    [RelayCommand] private void SelectNone() => SelectMany(false);

    private void SelectMany(bool selected)
    {
        _selectingMany = true;
        foreach (var f in Files) f.IsSelected = selected;
        _selectingMany = false;
        SelectionChanged();
    }

    /// <summary>Adds the typed tags (separated by "," or ";") to every selected file.</summary>
    [RelayCommand]
    private void Add()
    {
        var tags = Input.Split([',', ';'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (tags.Length > 0)
        {
            var selected = Selected;
            if (selected.Count == 0)
            {
                Message = "Select at least one file for this tag first.";
                return;
            }
            foreach (var f in selected)
            {
                var all = f.Tags.Concat(tags).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if (all.Count == f.Tags.Count) continue;
                f.Tags = all;
                _changed = true;
            }
            SelectionChanged();
        }
        Input = "";
    }

    /// <summary>Takes a tag from every selected file.</summary>
    [RelayCommand]
    private void Remove(SelectedTag? tag)
    {
        if (tag is null) return;
        foreach (var f in Selected)
            f.Tags = f.Tags.Where(t => !t.Equals(tag.Tag, StringComparison.OrdinalIgnoreCase)).ToList();
        _changed = true;
        SelectionChanged();
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (IsBusy) return;
        // Typed but not added yet.
        Add();
        if (Input.Length > 0) return;
        IsBusy = true;
        try
        {
            await _save(Files.ToDictionary(f => f.Path, f => f.Tags, StringComparer.Ordinal));
            _changed = false;
            HasSaved = true;
        }
        catch (Exception ex)
        {
            _dialogs.Error(ex.Message);
            return;
        }
        finally
        {
            IsBusy = false;
        }
        Completed?.Invoke();
    }

    /// <summary>Asks before unsaved changes are lost; false keeps the window open.</summary>
    public bool CanClose() => !IsBusy
        && (!(_changed || !string.IsNullOrWhiteSpace(Input)) || _dialogs.Confirm("Close without saving the changed tags?"));
}
