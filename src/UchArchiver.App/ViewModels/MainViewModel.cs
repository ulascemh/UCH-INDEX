using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UchArchiver.App.Services;
using UchArchiver.Core.Archive;

namespace UchArchiver.App.ViewModels;

public sealed partial class MainViewModel : ObservableObject
{
    private readonly AppSession _session;
    private readonly IDialogs _dialogs;
    private readonly SecretClipboard _clipboard;
    private readonly IProcessLauncher _launcher;

    public MainViewModel(AppSession session, IDialogs dialogs, SecretClipboard clipboard, IProcessLauncher launcher, ConsoleViewModel console)
    {
        _session = session;
        _dialogs = dialogs;
        _clipboard = clipboard;
        _launcher = launcher;
        Console = console;
        Refresh();
    }

    public ConsoleViewModel Console { get; }
    public AppSession Session => _session;
    public ObservableCollection<RootItem> Roots { get; } = [];
    public ObservableCollection<SearchResult> SearchResults { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEditNotes), nameof(EditNotesText), nameof(CanEditFileTags))]
    private ArchiveItem? _selected;

    public bool CanEditNotes => Selected?.CanEditNotes == true;
    public bool CanEditFileTags => Selected?.CanEditFileTags == true;
    public string EditNotesText => Selected?.Archive.Stored?.Note is null ? "Add notes…" : "Edit notes…";

    [ObservableProperty] private ArchiveDetails? _details;
    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private bool _isSearching;

    [RelayCommand]
    public void Refresh()
    {
        var selectedNumber = Selected?.Archive.Number;
        Roots.Clear();
        var nodes = ArchiveLocator.Locate(_session.Settings.Roots, _session.Archives);
        foreach (var node in nodes)
            Roots.Add(new RootItem(node));
        // Numbers are global: whenever a location is visible, make sure new archives number past it.
        var highest = ArchiveLocator.HighestNumberOnDisk(nodes);
        if (highest > 0 && highest < ArchiveName.Max) _session.Vault.EnsureNextArchiveNumberAtLeast(highest + 1);
        foreach (var node in nodes.Where(n => !n.Available))
            _session.Log.Warn($"Archive location {node.Root} is not connected");
        if (selectedNumber is int n)
            Selected = Roots.SelectMany(r => r.Children).FirstOrDefault(c => c.Archive.Number == n);
        if (IsSearching) RunSearch();
    }

    /// <summary>Delay used before clearing a copied password (replaceable in tests).</summary>
    public Func<TimeSpan, Task> ClipboardDelay { get => _clipboard.Delay; set => _clipboard.Delay = value; }

    /// <summary>The most recent scheduled clipboard clear.</summary>
    public Task? PendingClipboardClear => _clipboard.Pending;

    private static bool CanAct(ArchiveItem? item) => item?.IsOk == true;

    private static bool CanCopyPassword(ArchiveItem? item) => item?.Archive.Stored is not null;

    [RelayCommand(CanExecute = nameof(CanAct))]
    private void Extract(ArchiveItem? item)
    {
        if (!CanAct(item)) return;
        var a = item!.Archive;
        var target = _dialogs.PickFolder($"Extract archive {ArchiveName.Base(a.Number)} to");
        if (target is null) return;
        Try(() =>
        {
            var password = _session.Repo.GetPassword(a.Stored!.Id);
            _launcher.Start(SevenZipGui.Extract(ToolPaths.SevenZipGuiExe(), a.FirstVolumePath!, password, target));
            _session.Log.Info($"Extracting {ArchiveName.Base(a.Number)} to {target}");
        });
    }

    [RelayCommand(CanExecute = nameof(CanAct))]
    private void OpenIn7Zip(ArchiveItem? item)
    {
        if (!CanAct(item)) return;
        var a = item!.Archive;
        Try(() =>
        {
            CopySecret(_session.Repo.GetPassword(a.Stored!.Id));
            _launcher.Start(SevenZipGui.Open(ToolPaths.SevenZipFmExe(), a.FirstVolumePath!));
            _session.Log.Info($"Opened {ArchiveName.Base(a.Number)} in 7-Zip; password is on the clipboard for 60 seconds");
        });
    }

    [RelayCommand(CanExecute = nameof(CanCopyPassword))]
    private void CopyPassword(ArchiveItem? item)
    {
        if (!CanCopyPassword(item)) return;
        var a = item!.Archive;
        Try(() =>
        {
            CopySecret(_session.Repo.GetPassword(a.Stored!.Id));
            _session.Log.Info($"Password of {ArchiveName.Base(a.Number)} copied to the clipboard for 60 seconds");
        });
    }

    private void CopySecret(string secret) => _clipboard.Copy(secret);

    private void Try(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            _session.Log.Error(ex.Message);
            _dialogs.Error(ex.Message);
        }
    }

    partial void OnSelectedChanged(ArchiveItem? value)
    {
        Details = value is null ? null
            : value.Archive.Stored is { } s ? ArchiveDetails.From(s, value.Archive, _session.Repo.LoadThumbnail) with
            {
                Note = s.Note is null ? null : new ArchiveNote(s.Note, source => _session.Repo.LoadNoteImage(s.Id, source)),
            }
            : ArchiveDetails.Unknown(value.Archive);
    }

    partial void OnSearchTextChanged(string value) => RunSearch();

    private void RunSearch()
    {
        SearchResults.Clear();
        IsSearching = !string.IsNullOrWhiteSpace(SearchText);
        if (!IsSearching) return;
        var items = Roots.SelectMany(r => r.Children).Where(c => c.Archive.Stored is not null)
            .ToDictionary(c => c.Archive.Stored!.Id);
        // A word that finds most files of most archives must not fill the page with thousands of pictures.
        var picturesLeft = 100;
        foreach (var hit in _session.Index.Search(SearchText))
        {
            // Every vault archive appears in the tree (under its recorded root when not found on disk).
            if (!items.TryGetValue(hit.Id, out var item)) continue;
            var matched = _session.Index.FilesFor(hit, SearchText);
            var tagged = hit.Files.Any(f => f.File.Tags.Count > 0);
            var previews = SearchResult.PreviewsFor(hit, matched, _session.Repo.LoadThumbnail,
                tagged ? Math.Min(SearchResult.MaxMatches, picturesLeft) : SearchResult.MaxPreviews);
            picturesLeft = Math.Max(0, picturesLeft - previews.Count);
            var more = matched.Count - SearchResult.MaxMatches;
            SearchResults.Add(new SearchResult(item, ArchiveDetails.From(hit, item.Archive), matched.Take(SearchResult.MaxMatches).ToList())
            {
                Previews = previews,
                MoreText = more > 0 ? $"…and {more:N0} more file(s)" : null,
            });
        }
    }

    /// <summary>An editor for the notes of an archive in the vault, or null. Call <see cref="NotesClosedAsync"/> when it closes.</summary>
    public async Task<NoteEditorViewModel?> CreateNoteEditorAsync(ArchiveItem item)
    {
        if (item.Archive.Stored is not { } s) return null;
        // Notes that cannot be decrypted are replaced, not edited.
        var text = s.Note is null or Core.Storage.VaultRepository.UnreadableNote ? "" : s.Note;
        // In the background, like the save: a running backup keeps the vault busy for a while.
        var stored = await Task.Run(() => _session.Repo.NoteImageSources(s.Id));
        return new NoteEditorViewModel($"Notes · {ArchiveName.Base(s.Record.Number)} · {ArchiveItem.Title(s)}",
            new Core.Model.NoteContent(text, new Dictionary<string, byte[]>()), stored,
            source => _session.Repo.LoadNoteImage(s.Id, source), _session.NoteImages, _dialogs, async note =>
            {
                await Task.Run(() => _session.Repo.SaveNote(s.Id, note));
                _session.Log.Info($"Notes of {ArchiveName.Base(s.Record.Number)} saved");
            });
    }

    /// <summary>Shows and backs up what was saved.</summary>
    public Task NotesClosedAsync(NoteEditorViewModel editor) => editor.HasSaved ? ShowSavedAsync() : Task.CompletedTask;

    /// <summary>An editor for the tags of an archive's files, or null. Call <see cref="FileTagsClosedAsync"/> when it closes.</summary>
    public FileTagsViewModel? CreateFileTagsEditor(ArchiveItem item)
    {
        if (!item.CanEditFileTags || item.Archive.Stored is not { } s) return null;
        var name = ArchiveName.Base(s.Record.Number);
        return new FileTagsViewModel($"File tags · {name} · {ArchiveItem.Title(s)}",
            s.Files.Where(f => Core.Media.MediaDetector.IsMedia(f.File.RelativePath)).Select(f => (f.File.RelativePath, f.File.Tags)),
            p => _session.Index.Suggest(Core.Model.VocabKinds.Tag, p), _dialogs, async tags =>
            {
                await Task.Run(() => _session.Repo.SaveFileTags(s.Id, tags));
                _session.Log.Info($"File tags of {name} saved");
            });
    }

    /// <summary>Shows and backs up what was saved.</summary>
    public Task FileTagsClosedAsync(FileTagsViewModel editor) => editor.HasSaved ? ShowSavedAsync() : Task.CompletedTask;

    private async Task ShowSavedAsync()
    {
        await Task.Run(_session.Reload);
        Refresh();
        if (!string.IsNullOrWhiteSpace(_session.Settings.BackupFolder)) await _session.BackupAsync();
    }

    /// <summary>True while an archive is being removed or renamed; the app must not close then.</summary>
    [ObservableProperty] private bool _isChangingArchive;

    /// <summary>Whether an archive opens with a password (replaceable in tests).</summary>
    public Func<string, string, bool> ArchiveOpens { get; set; } = (path, password) =>
        new SevenZip(ToolPaths.SevenZipExe()).OpensAsync(path, password, CancellationToken.None).GetAwaiter().GetResult();

    /// <summary>After a confirmation, forgets an archive whose files were deleted; its number becomes free.</summary>
    public Task RemoveFromVaultAsync(ArchiveItem item)
    {
        if (!item.CanRemoveFromVault || item.Archive.Stored is not { } s) return Task.CompletedTask;
        return ChangeArchiveAsync(s.Id, async (numbers, roots) =>
        {
            var usage = await Task.Run(() => numbers.Usage(roots));
            var notChecked = usage.Unavailable.Count == 0 ? ""
                : $"\n\nNot connected, so not checked: {string.Join(", ", usage.Unavailable)}. If you moved the archive there, choose No.";
            if (!_dialogs.Confirm($"Remove {ArchiveName.Base(s.Record.Number)} · {ArchiveItem.Title(s)} from the vault?\n\n"
                    + "Its password, details, pictures and notes are deleted and cannot be brought back. "
                    + "If you still have its files somewhere, they cannot be opened without the password." + notChecked))
                return false;
            await Task.Run(() => numbers.Remove(s.Id, roots));
            return true;
        });
    }

    /// <summary>Asks for a free number and renames the archive's files to it.</summary>
    public Task ChangeNumberAsync(ArchiveItem item)
    {
        if (!item.CanChangeNumber || item.Archive.Stored is not { } s) return Task.CompletedTask;
        return ChangeArchiveAsync(s.Id, async (numbers, roots) =>
        {
            var usage = await Task.Run(() => numbers.Usage(roots));
            if (usage.Unavailable.Count > 0)
                throw new InvalidOperationException("To change a number, all archive locations must be connected, because the number may "
                    + $"already be used there. Not connected: {string.Join(", ", usage.Unavailable)}");
            if (_dialogs.AskNumber(new ChangeNumberViewModel(s.Record.Number, ArchiveItem.Title(s), usage)) is not { } number) return false;
            await Task.Run(() => numbers.Change(s.Id, number, roots));
            return true;
        });
    }

    /// <summary>Runs a change (false: cancelled), then shows and backs up the result. Also refreshes after a failure: the tree was out of date.</summary>
    private async Task ChangeArchiveAsync(long id, Func<ArchiveNumbers, IReadOnlyList<string>, Task<bool>> change)
    {
        if (IsChangingArchive) return;
        IsChangingArchive = true;
        var changed = false;
        try
        {
            changed = await change(new ArchiveNumbers(_session.Repo, _session.Log, ArchiveOpens), _session.Settings.Roots);
            if (!changed) return;
            await Task.Run(_session.Reload);
        }
        catch (Exception ex)
        {
            _session.Log.Error(ex.Message);
            _dialogs.Error(ex.Message);
        }
        finally
        {
            IsChangingArchive = false;
        }
        Refresh();
        Selected = Roots.SelectMany(r => r.Children).FirstOrDefault(c => c.Archive.Stored?.Id == id);
        if (changed && !string.IsNullOrWhiteSpace(_session.Settings.BackupFolder)) await _session.BackupAsync();
    }

    /// <summary>A viewer opened at this file's picture, over all pictures of its archive; null when it has none.</summary>
    public ImageViewerViewModel? CreateViewer(MediaFileItem item)
    {
        if (!item.HasThumbnail) return null;
        var archive = _session.Archives.FirstOrDefault(a => a.Files.Any(f => f.Id == item.Id));
        if (archive is null) return null;
        var pictures = archive.Files.Where(f => f.HasThumbnail).Select(f => new ViewerPicture(f.Id, f.File.RelativePath)).ToList();
        return new ImageViewerViewModel(pictures, pictures.FindIndex(p => p.Id == item.Id), _session.Repo.LoadImage);
    }

    /// <summary>Leaves the search and shows the archive in the tree and the details panel.</summary>
    [RelayCommand]
    private void ShowDetails(SearchResult? result)
    {
        if (result is null) return;
        SearchText = "";
        Selected = Roots.SelectMany(r => r.Children).FirstOrDefault(c => c.Archive.Number == result.Item.Archive.Number);
    }
}
