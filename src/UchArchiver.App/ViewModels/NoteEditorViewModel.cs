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
    // What the vault holds now; replaced as a whole because background loads read it.
    private volatile HashSet<string> _stored;
    private readonly Func<string, byte[]?> _loadStored;
    private readonly NoteImageFetcher _fetcher;
    private readonly Func<NoteContent, Task> _save;
    private readonly IDialogs _dialogs;
    // Read by the preview's background loads.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte[]> _pictures = new(StringComparer.Ordinal);
    private readonly Func<string, byte[]?> _load;
    private CancellationTokenSource? _cts;

    /// <param name="initial">The current text, and pictures that are not in the vault yet.</param>
    /// <param name="stored">Pictures already in the vault; <paramref name="loadStored"/> reads them.</param>
    /// <param name="save">Stores the result; called on every save.</param>
    public NoteEditorViewModel(string title, NoteContent initial, IEnumerable<string> stored, Func<string, byte[]?> loadStored,
        NoteImageFetcher fetcher, IDialogs dialogs, Func<NoteContent, Task> save)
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

    partial void OnMarkdownChanged(string value)
    {
        IsDirty = true;
        if (IsBusy || Missing.Count == 0) return;
        // A picture whose line was deleted or corrected is no longer missing.
        var used = NoteMarkdown.ImageSources(value);
        var gone = Missing.Where(m => !used.Contains(m.Source)).ToList();
        if (gone.Count == 0) return;
        foreach (var m in gone) Missing.Remove(m);
        Status = Missing.Count == 0 ? "" : MissingStatus(Missing.Count);
    }

    private static string MissingStatus(int count) =>
        $"Saved, but {count} picture(s) are missing. Paste, choose or remove them in the list above, then save again.";

    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(SaveCommand))] private int _adding;

    private bool CanSave => !IsBusy && Adding == 0;

    /// <summary>Holds back saving while pictures are being pasted, dropped or chosen. Dispose when they are in the text.</summary>
    public IDisposable BeginAdding()
    {
        Adding++;
        Status = "Adding pictures…";
        return new AddingScope(this);
    }

    private sealed class AddingScope(NoteEditorViewModel vm) : IDisposable
    {
        public void Dispose()
        {
            if (--vm.Adding == 0 && vm.Status == "Adding pictures…") vm.Status = "";
        }
    }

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
            var failed = new List<MissingPicture>();
            foreach (var (name, bytes) in embedded)
            {
                try { _pictures[name] = await Task.Run(() => _fetcher.NormalizeAsync(bytes, _cts.Token)); }
                catch (NoteImageException ex) { failed.Add(new MissingPicture(name, ex.Message)); }
            }
            if (text != Markdown) Markdown = text;

            var used = await Task.Run(() => NoteMarkdown.ImageSources(text));
            var known = failed.Select(f => f.Source).ToHashSet(StringComparer.Ordinal);
            failed.AddRange(await FetchAsync(used.Where(s => !_pictures.ContainsKey(s) && !_stored.Contains(s) && !known.Contains(s)).ToList(), _cts.Token));

            // Saving deletes the pictures the text no longer uses. Keep them here in case the user puts them back.
            foreach (var source in _stored.Except(used).Where(s => !_pictures.ContainsKey(s)).ToList())
            {
                try { if (await Task.Run(() => _loadStored(source)) is { } bytes) _pictures[source] = bytes; }
                catch (System.Security.Cryptography.CryptographicException) { }
            }

            await _save(new NoteContent(text, used.Where(_pictures.ContainsKey).ToDictionary(s => s, s => _pictures[s], StringComparer.Ordinal)));
            _stored = used.Where(s => _pictures.ContainsKey(s) || _stored.Contains(s)).ToHashSet(StringComparer.Ordinal);
            HasSaved = true;
            IsDirty = false;
            Missing.Clear();
            foreach (var m in failed) Missing.Add(m);
            Status = failed.Count == 0 ? "Saved"
                : MissingStatus(failed.Count);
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
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                // Whatever went wrong with one picture must not cost the user the rest of the note.
                return new MissingPicture(source, $"It could not be fetched ({ex.Message}).");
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
        using var adding = BeginAdding();
        if (await ReadAsync(read) is not { } bytes) return;
        _pictures[missing.Source] = bytes;
        Missing.Remove(missing);
        IsDirty = true;
        Status = Missing.Count == 0 ? "All pictures are here. Save to keep them." : Status;
        PictureChanged?.Invoke(missing.Source);
    }

    /// <summary>Gives up on a picture that could not be fetched: takes it out of the text.</summary>
    public void RemoveMissing(MissingPicture missing)
    {
        Markdown = NoteMarkdown.RemoveImage(Markdown, missing.Source);
        Missing.Remove(missing);
        if (Missing.Count == 0) Status = "";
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
        return (!IsDirty && Adding == 0) || _dialogs.Confirm("Close without saving your changes to the notes?");
    }
}
