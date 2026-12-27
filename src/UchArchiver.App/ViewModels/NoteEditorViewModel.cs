using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UchArchiver.App.Services;
using UchArchiver.Core.Model;
using UchArchiver.Core.Notes;

namespace UchArchiver.App.ViewModels;

public sealed record MissingPicture(string Source, string Reason);

/// <summary>Edits the notes of one archive (or of one about to be created) and collects their pictures.</summary>
public sealed partial class NoteEditorViewModel : ObservableObject
{
    private readonly HashSet<string> _stored;
    private readonly Func<string, byte[]?> _loadStored;
    private readonly NoteImageFetcher _fetcher;
    private readonly Action<NoteContent> _save;
    private readonly IDialogs _dialogs;
    // Read by the preview's background loads.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte[]> _pictures = new(StringComparer.Ordinal);
    private readonly Func<string, byte[]?> _load;
    private CancellationTokenSource? _cts;

    /// <param name="initial">The current text, and pictures that are not in the vault yet.</param>
    /// <param name="stored">Pictures already in the vault; <paramref name="loadStored"/> reads them.</param>
    /// <param name="save">Stores the result; called on every save.</param>
    public NoteEditorViewModel(string title, NoteContent initial, IEnumerable<string> stored, Func<string, byte[]?> loadStored,
        NoteImageFetcher fetcher, IDialogs dialogs, Action<NoteContent> save)
    {
        Title = title;
        _markdown = initial.Markdown;
        foreach (var (source, bytes) in initial.Images) _pictures[source] = bytes;
        _stored = stored.ToHashSet(StringComparer.Ordinal);
        _loadStored = loadStored;
        _fetcher = fetcher;
        _dialogs = dialogs;
        _save = save;
        _load = source => _pictures.TryGetValue(source, out var bytes) ? bytes : _stored.Contains(source) ? _loadStored(source) : null;
    }

    /// <summary>The notes are saved and complete: the editor can close.</summary>
    public event Action? Completed;

    /// <summary>The bytes behind a link or name changed.</summary>
    public event Action<string>? PictureChanged;

    public string Title { get; }
    public bool HasSaved { get; private set; }
    public bool IsDirty { get; private set; }
    public ObservableCollection<MissingPicture> Missing { get; } = [];
    public ArchiveNote Preview => new(Markdown, _load);

    [ObservableProperty] private string _markdown;
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(SaveCommand))] private bool _isBusy;
    [ObservableProperty] private string _status = "";

    partial void OnMarkdownChanged(string value) => IsDirty = true;

    private bool CanSave => !IsBusy;

    /// <summary>
    /// Fetches the pictures the text uses and that are not here yet, then saves. Pictures that cannot be fetched do
    /// not stop the save; they are listed so the user can add them.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task SaveAsync()
    {
        IsBusy = true;
        _cts = new CancellationTokenSource();
        try
        {
            var (text, embedded) = NoteMarkdown.ExtractDataUris(Markdown, TakenNames());
            foreach (var (name, bytes) in embedded) _pictures[name] = bytes;
            if (text != Markdown) Markdown = text;

            var used = await Task.Run(() => NoteMarkdown.ImageSources(text));
            var failed = await FetchAsync(used.Where(s => !_pictures.ContainsKey(s) && !_stored.Contains(s)).ToList(), _cts.Token);

            _save(new NoteContent(text, used.Where(_pictures.ContainsKey).ToDictionary(s => s, s => _pictures[s], StringComparer.Ordinal)));
            HasSaved = true;
            IsDirty = false;
            Missing.Clear();
            foreach (var m in failed) Missing.Add(m);
            Status = failed.Count == 0 ? "Saved"
                : $"Saved, but {failed.Count} picture(s) are missing. Paste or choose them in the list above, then save again.";
        }
        catch (OperationCanceledException)
        {
            Status = "Not saved: cancelled";
        }
        catch (Exception ex)
        {
            Status = "Not saved";
            _dialogs.Error(ex.Message);
        }
        finally
        {
            IsBusy = false;
            _cts.Dispose();
            _cts = null;
        }
        if (!IsDirty && HasSaved && Missing.Count == 0) Completed?.Invoke();
    }

    private async Task<List<MissingPicture>> FetchAsync(IReadOnlyList<string> sources, CancellationToken ct)
    {
        var done = 0;
        using var slots = new SemaphoreSlim(4);
        async Task<MissingPicture?> One(string source)
        {
            await slots.WaitAsync(ct);
            try
            {
                Status = $"Getting pictures: {done} of {sources.Count}";
                _pictures[source] = await Task.Run(() => _fetcher.FetchAsync(source, ct), ct);
                PictureChanged?.Invoke(source);
                return null;
            }
            catch (NoteImageException ex)
            {
                return new MissingPicture(source, ex.Message);
            }
            finally
            {
                done++;
                slots.Release();
            }
        }
        return (await Task.WhenAll(sources.Select(One))).OfType<MissingPicture>().ToList();
    }

    private IEnumerable<string> TakenNames() => _pictures.Keys.Concat(_stored).Concat(NoteMarkdown.ImageSources(Markdown));

    /// <summary>Adds a pasted or dropped picture. Returns the Markdown to insert for it, or null when it is not a picture.</summary>
    public async Task<string?> AddPictureAsync(Func<NoteImageFetcher, Task<byte[]>> read)
    {
        if (await ReadAsync(read) is not { } bytes) return null;
        var name = NoteMarkdown.NewPictureName(TakenNames());
        _pictures[name] = bytes;
        return $"![]({name})";
    }

    /// <summary>Supplies a picture that could not be fetched.</summary>
    public async Task ReplaceMissingAsync(MissingPicture missing, Func<NoteImageFetcher, Task<byte[]>> read)
    {
        if (await ReadAsync(read) is not { } bytes) return;
        _pictures[missing.Source] = bytes;
        Missing.Remove(missing);
        IsDirty = true;
        Status = Missing.Count == 0 ? "All pictures are here. Save to keep them." : Status;
        PictureChanged?.Invoke(missing.Source);
    }

    private async Task<byte[]?> ReadAsync(Func<NoteImageFetcher, Task<byte[]>> read)
    {
        try { return await read(_fetcher); }
        catch (NoteImageException ex)
        {
            _dialogs.Error(ex.Message);
            return null;
        }
    }

    /// <summary>Asked before the window closes: stops a running save, and warns about unsaved text.</summary>
    public bool CanClose()
    {
        if (IsBusy)
        {
            _cts?.Cancel();
            return false;
        }
        return !IsDirty || _dialogs.Confirm("Close without saving your changes to the notes?");
    }
}
