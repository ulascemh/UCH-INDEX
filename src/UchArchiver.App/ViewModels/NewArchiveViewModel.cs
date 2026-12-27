using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UchArchiver.App.Services;
using UchArchiver.Core.Archive;
using UchArchiver.Core.Media;
using UchArchiver.Core.Model;

namespace UchArchiver.App.ViewModels;

public sealed record TargetOption(string Root, long Free, bool Enough)
{
    public string Label => Enough ? $"{Root}   ({Format.Bytes(Free)} free)" : $"{Root}   ({Format.Bytes(Free)} free — not enough space)";
}

/// <summary>What the user picks in the wizard; Media becomes Video or Manga.</summary>
public enum WizardType { Media, Resource, Other }

/// <summary>The New Archive window.</summary>
public sealed partial class NewArchiveViewModel : ObservableObject
{
    private readonly AppSession _session;
    private readonly IDialogs _dialogs;
    private readonly IFileRecycler _recycler;
    private readonly Func<string, long> _freeSpace;
    private readonly int _compressionLevel;
    private CancellationTokenSource? _cts;
    private bool _created;
    private IReadOnlyList<string> _mediaFiles = [];
    private string? _tagsFolder;

    public NewArchiveViewModel(AppSession session, IDialogs dialogs, IFileRecycler recycler, Func<string, long> freeSpace,
        int compressionLevel = 9)
    {
        _session = session;
        _dialogs = dialogs;
        _recycler = recycler;
        _freeSpace = freeSpace;
        _compressionLevel = compressionLevel;
        Actors = new ValueListViewModel(p => _session.Index.Suggest(VocabKinds.Actor, p));
        Tags = new ValueListViewModel(p => _session.Index.Suggest(VocabKinds.Tag, p));
    }

    public event Action? Completed;

    public IReadOnlyList<WizardType> Types { get; } = [WizardType.Media, WizardType.Resource, WizardType.Other];
    public IReadOnlyList<ArchiveType> MediaSubtypes { get; } = [ArchiveType.Video, ArchiveType.Manga];
    public ObservableCollection<TargetOption> Targets { get; } = [];
    public ValueListViewModel Actors { get; }
    public ValueListViewModel Tags { get; }

    [ObservableProperty] private string? _sourceFolder;
    [ObservableProperty] private long _sourceBytes;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsMedia), nameof(IsResourceLike), nameof(ShowVideoFields), nameof(ShowMangaFields), nameof(CanTagFiles))]
    [NotifyCanExecuteChangedFor(nameof(CreateCommand))]
    private WizardType _type = WizardType.Resource;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MediaMessage), nameof(ShowSubtypePicker))]
    private MediaKind _detectedMedia;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowVideoFields), nameof(ShowMangaFields))]
    [NotifyCanExecuteChangedFor(nameof(CreateCommand))]
    private ArchiveType? _mediaSubtype;

    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(CreateCommand))] private string _name = "";
    [ObservableProperty] private string _category = "";
    [ObservableProperty] private string _description = "";
    [ObservableProperty] private string _studio = "";
    [ObservableProperty] private string _artist = "";
    [ObservableProperty] private bool _preventDuplicates;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(NoteSummary))] private NoteContent? _note;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(FileTagsSummary))] private IReadOnlyDictionary<string, IReadOnlyList<string>> _fileTags = new Dictionary<string, IReadOnlyList<string>>();
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(CreateCommand))] private TargetOption? _target;
    [ObservableProperty] private IReadOnlyList<string> _categorySuggestions = [];
    [ObservableProperty] private IReadOnlyList<string> _studioSuggestions = [];
    [ObservableProperty] private IReadOnlyList<string> _artistSuggestions = [];
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(CreateCommand))] private bool _isBusy;
    [ObservableProperty] private string _stage = "";
    [ObservableProperty] private int _percent;

    public string SourceSummary => SourceFolder is null ? "No folder selected" : $"{SourceFolder}   ({Format.Bytes(SourceBytes)})";

    public string NoteSummary => Note is null ? "No notes" : $"{Core.Notes.NoteMarkdown.PlainText(Note.Markdown).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length:N0} words, {Note.Images.Count:N0} picture(s)";

    /// <summary>An editor for the notes of the archive being prepared. They reach the vault together with the archive.</summary>
    public NoteEditorViewModel CreateNoteEditor() =>
        new("Notes for the new archive", Note ?? new NoteContent("", new Dictionary<string, byte[]>()), [], _ => null, _session.NoteImages, _dialogs,
            note =>
            {
                Note = string.IsNullOrWhiteSpace(note.Markdown) ? null : note;
                return Task.CompletedTask;
            });

    /// <summary>The videos and .cbz files of the folder can have tags of their own.</summary>
    public bool CanTagFiles => IsMedia && _mediaFiles.Count > 0;

    public string FileTagsSummary => $"{FileTags.Count(t => t.Value.Count > 0):N0} of {_mediaFiles.Count:N0} file(s) have their own tags";

    public FileTagsViewModel CreateFileTagsEditor() =>
        new("Tag files of the new archive", _mediaFiles.Select(p => (p, FileTags.GetValueOrDefault(p) ?? [])),
            p => _session.Index.Suggest(VocabKinds.Tag, p), _dialogs, tags =>
            {
                FileTags = tags;
                return Task.CompletedTask;
            });

    public bool IsMedia => Type == WizardType.Media;
    public bool IsResourceLike => !IsMedia;
    public bool ShowSubtypePicker => DetectedMedia == MediaKind.Both;
    public bool ShowVideoFields => IsMedia && MediaSubtype == ArchiveType.Video;
    public bool ShowMangaFields => IsMedia && MediaSubtype == ArchiveType.Manga;

    public string MediaMessage => SourceFolder is null ? "Choose a folder: the media type is detected from its files." : DetectedMedia switch
    {
        MediaKind.Video => "Video archive",
        MediaKind.Manga => "Manga archive",
        MediaKind.Both => "This folder has both videos and .cbz files: choose Video or Manga.",
        _ => "This folder has no video or .cbz files.",
    };

    [RelayCommand]
    private async Task PickFolderAsync()
    {
        var folder = _dialogs.PickFolder("Choose the folder to archive");
        if (folder is null) return;
        var sameFolder = string.Equals(folder, _tagsFolder, StringComparison.OrdinalIgnoreCase);
        if (!sameFolder && HasFileTags && !_dialogs.Confirm("The tags given to the files of the current folder will be lost. Choose another folder?"))
            return;
        SourceFolder = folder;
        SetMediaFiles([]);
        Stage = "Measuring folder";
        IsBusy = true;
        try
        {
            var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0 };
            var (bytes, kind, media) = await Task.Run(() =>
            {
                var files = new DirectoryInfo(folder).EnumerateFiles("*", options).ToList();
                return (files.Sum(f => f.Length), MediaDetector.Detect(files.Select(f => f.Name)),
                    files.Where(f => MediaDetector.IsMedia(f.Name)).Select(f => Path.GetRelativePath(folder, f.FullName).Replace('\\', '/'))
                        .Order(StringComparer.OrdinalIgnoreCase).ToList());
            });
            SetMediaFiles(media);
            // Choosing the same folder again, for example after adding a file, keeps the tags.
            FileTags = sameFolder ? FileTags.Where(t => media.Contains(t.Key)).ToDictionary()
                : new Dictionary<string, IReadOnlyList<string>>();
            _tagsFolder = folder;
            SourceBytes = bytes;
            DetectedMedia = kind;
            MediaSubtype = kind switch { MediaKind.Video => ArchiveType.Video, MediaKind.Manga => ArchiveType.Manga, _ => null };
        }
        catch (Exception ex)
        {
            _dialogs.Error(ex.Message);
            SourceFolder = null;
            return;
        }
        finally
        {
            IsBusy = false;
            Stage = "";
        }
        if (string.IsNullOrWhiteSpace(Name)) Name = Path.GetFileName(Path.TrimEndingDirectorySeparator(folder));
        OnPropertyChanged(nameof(SourceSummary));
        OnPropertyChanged(nameof(MediaMessage));
        RebuildTargets();
    }

    private bool HasFileTags => FileTags.Any(t => t.Value.Count > 0);

    /// <summary>Asks before file tags are lost with the window; false keeps it open.</summary>
    public bool CanClose() => _created || !HasFileTags || _dialogs.Confirm("Close without creating the archive? The file tags will be lost.");

    private void SetMediaFiles(IReadOnlyList<string> files)
    {
        _mediaFiles = files;
        OnPropertyChanged(nameof(CanTagFiles));
        OnPropertyChanged(nameof(FileTagsSummary));
    }

    private void RebuildTargets()
    {
        var required = VolumePlanner.RequiredFreeBytes(SourceBytes);
        Targets.Clear();
        foreach (var root in _session.Settings.Roots.Where(Directory.Exists))
        {
            long free;
            try { free = _freeSpace(root); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { free = 0; }
            Targets.Add(new TargetOption(root, free, free >= required));
        }
        Target = Targets.FirstOrDefault(t => t.Enough);
        CreateCommand.NotifyCanExecuteChanged();
    }

    partial void OnCategoryChanged(string value) => CategorySuggestions = _session.Index.Suggest(VocabKinds.Category, value);
    partial void OnStudioChanged(string value) => StudioSuggestions = _session.Index.Suggest(VocabKinds.Studio, value);
    partial void OnArtistChanged(string value) => ArtistSuggestions = _session.Index.Suggest(VocabKinds.Artist, value);

    private bool CanCreate() =>
        !IsBusy && !_created && SourceFolder is not null && !string.IsNullOrWhiteSpace(Name) && Target is { Enough: true }
        && (!IsMedia || MediaSubtype is not null);

    private ArchiveType ArchiveTypeToCreate => Type switch
    {
        WizardType.Media => MediaSubtype!.Value,
        WizardType.Resource => ArchiveType.Resource,
        _ => ArchiveType.Other,
    };

    private ArchiveFields BuildFields(ArchiveType type)
    {
        static string? Opt(string s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
        // Media archives have no name box: their name is always the chosen folder's name.
        if (IsMedia) Name = Path.GetFileName(Path.TrimEndingDirectorySeparator(SourceFolder!));
        Actors.AddCommand.Execute(null);
        Tags.AddCommand.Execute(null);
        return type switch
        {
            ArchiveType.Video => new ArchiveFields
            {
                Name = Name.Trim(), Actors = [.. Actors.Items], Studio = Opt(Studio), Tags = [.. Tags.Items], Description = Opt(Description),
            },
            ArchiveType.Manga => new ArchiveFields { Name = Name.Trim(), Artist = Opt(Artist), Tags = [.. Tags.Items] },
            _ => new ArchiveFields { Name = Name.Trim(), Category = Opt(Category), Description = Opt(Description) },
        };
    }

    [RelayCommand(CanExecute = nameof(CanCreate))]
    private async Task CreateAsync()
    {
        IsBusy = true;
        _cts = new CancellationTokenSource();
        var type = ArchiveTypeToCreate;
        var request = new ArchiveRequest(SourceFolder!, Target!.Root, type, BuildFields(type),
            CompressionLevel: _compressionLevel, KnownRoots: _session.Settings.Roots,
            CheckDuplicates: IsResourceLike && PreventDuplicates, Note: Note)
        {
            FileTags = IsMedia ? FileTags : null,
        };
        var progress = new Progress<JobProgress>(p => { Stage = p.Stage; Percent = p.Percent; });

        try
        {
            var job = new ArchiveJob(_session.Vault, _session.Repo, new SevenZip(ToolPaths.SevenZipExe()), _session.Log, _freeSpace);
            var token = _cts.Token;
            var scan = await Task.Run(() => job.ScanAsync(request, progress, token), token);

            DuplicateDecision? decision = null;
            if (scan.Duplicates.Count > 0)
            {
                decision = _dialogs.ResolveDuplicates(scan.Duplicates);
                if (decision is null)
                {
                    _session.Log.Info("Archive cancelled at the duplicates check");
                    return;
                }
                request = request with { ExcludedRelativePaths = decision.Excluded };
            }

            var result = await Task.Run(() => job.RunAsync(request, progress, token, scan), token);
            _session.Reload();
            _created = true;
            await _session.BackupAsync();
            if (decision is { RecycleExcluded: true }) RecycleExcluded(request.SourceFolder, decision.Excluded);
            IsBusy = false;
            _dialogs.ShowPassword(result.Number, result.Password);
            Completed?.Invoke();
        }
        catch (OperationCanceledException)
        {
            Stage = "Cancelled";
        }
        catch (Exception ex)
        {
            _dialogs.Error(ex.Message);
        }
        finally
        {
            IsBusy = false;
            _cts.Dispose();
            _cts = null;
        }
    }

    /// <summary>Only called after the new archive is committed to the vault.</summary>
    private void RecycleExcluded(string sourceFolder, IReadOnlySet<string> excluded)
    {
        foreach (var rel in excluded.Order(StringComparer.Ordinal))
        {
            var path = Path.Combine(sourceFolder, rel.Replace('/', Path.DirectorySeparatorChar));
            try
            {
                _recycler.Recycle(path);
                _session.Log.Info($"Sent to Recycle Bin: {path}");
            }
            catch (Exception ex)
            {
                _session.Log.Warn($"Could not send {path} to the Recycle Bin: {ex.Message}");
            }
        }
    }

    [RelayCommand]
    private void Cancel() => _cts?.Cancel();
}
