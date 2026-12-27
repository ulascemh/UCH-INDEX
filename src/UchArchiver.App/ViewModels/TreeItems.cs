using UchArchiver.Core.Archive;
using UchArchiver.Core.Media;
using UchArchiver.Core.Model;

namespace UchArchiver.App.ViewModels;

public sealed class RootItem(RootNode node)
{
    public RootNode Node { get; } = node;
    public string Header { get; } = node.Available ? node.Root : node.Root + " (not connected)";
    public bool Available => Node.Available;
    public IReadOnlyList<ArchiveItem> Children { get; } = node.Archives.Select(a => new ArchiveItem(a, node.Available)).ToList();
}

/// <param name="rootAvailable">Whether the location the archive is listed under is connected.</param>
public sealed class ArchiveItem(LocatedArchive archive, bool rootAvailable = true)
{
    public LocatedArchive Archive { get; } = archive;
    public string Header { get; } = BuildHeader(archive);
    public bool IsOk => Archive.State == ArchiveState.Ok;

    /// <summary>The password is in the vault, so it can be copied even when the archive's drive is offline.</summary>
    public bool CanCopyPassword => Archive.Stored is not null;

    /// <summary>Notes live in the vault, so they can be edited even when the archive's drive is offline.</summary>
    public bool CanEditNotes => Archive.Stored is not null;

    /// <summary>Only for deleted archives: on a location that is not connected the files may still be there.</summary>
    public bool CanRemoveFromVault { get; } = rootAvailable && archive is { Stored: not null, State: ArchiveState.Missing };

    public bool CanChangeNumber => IsOk && Archive.Stored is not null;

    /// <summary>Like the notes, file tags live in the vault only.</summary>
    public bool CanEditFileTags { get; } = archive.Stored is { Record.Type: ArchiveType.Video or ArchiveType.Manga } s
        && s.Files.Any(f => MediaDetector.IsMedia(f.File.RelativePath));

    public static string Title(StoredArchive s) =>
        s.Record.Fields.Name ?? s.Files.FirstOrDefault()?.File.RelativePath ?? "(untitled)";

    private static string BuildHeader(LocatedArchive a)
    {
        var number = ArchiveName.Base(a.Number);
        if (a.Stored is null) return $"{number} · not in vault";
        var text = $"{number} · {a.Stored.Record.Type} · {Title(a.Stored)}";
        return a.State == ArchiveState.Missing ? text + " (missing)" : text;
    }
}

/// <summary>
/// One file of a video or manga archive, with its metadata and thumbnail. The thumbnail is read and decrypted
/// in the background the first time it is asked for; PropertyChanged announces it.
/// </summary>
public sealed class MediaFileItem(StoredFile file, Func<long, byte[]?> loadThumbnail) : System.ComponentModel.INotifyPropertyChanged
{
    private byte[]? _thumbnail;

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    /// <summary>The background load, once started.</summary>
    public Task? ThumbnailLoad { get; private set; }

    public long Id { get; } = file.Id;

    public bool HasThumbnail { get; } = file.HasThumbnail;

    public string Name { get; } = file.File.RelativePath;

    public string Info { get; } = file.File.Video is { } v
        ? string.Join(" · ", Format.Bytes(file.File.Size), Format.Duration(v.DurationSeconds), $"{v.Width}×{v.Height}", v.AspectRatio,
            $"{v.FrameRate.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)} fps")
        : Format.Bytes(file.File.Size);

    /// <summary>The file's own tags; null when it has none.</summary>
    public string? Tags { get; } = file.File.Tags.Count == 0 ? null : string.Join(", ", file.File.Tags);

    public string InfoToolTip => Info + Environment.NewLine + "Click to enlarge";

    public byte[]? Thumbnail
    {
        get
        {
            if (ThumbnailLoad is null && file.HasThumbnail) ThumbnailLoad = LoadAsync();
            return _thumbnail;
        }
    }

    private async Task LoadAsync()
    {
        // Captured here: the UI thread's context, so PropertyChanged is raised back on it.
        var bytes = await Task.Run(() => loadThumbnail(file.Id));
        _thumbnail = bytes;
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(Thumbnail)));
    }
}

/// <summary>A search hit: its tree item (for actions), its details, and the files that matched the query.</summary>
public sealed record SearchResult(ArchiveItem Item, ArchiveDetails Details, IReadOnlyList<string> MatchedFiles)
{
    public const int MaxPreviews = 4;

    /// <summary>Most pictures and names listed when the search is about single files (by their tags).</summary>
    public const int MaxMatches = 20;

    /// <summary>The matched files as listed: with their tags, unless those are shown under a picture.</summary>
    public IReadOnlyList<string> MatchedLines => MatchedFiles.Select(path =>
        Previews.All(p => p.Name != path) && Item.Archive.Stored?.Files.FirstOrDefault(f => f.File.RelativePath == path) is { File.Tags.Count: > 0 } file
            ? $"{path}  ·  {string.Join(", ", file.File.Tags)}" : path).ToList();

    /// <summary>"…and 12 more files", or null when all matching files are listed.</summary>
    public string? MoreText { get; init; }

    /// <summary>Thumbnails shown on the card: the matched media files when they have one, else the archive's first.</summary>
    public IReadOnlyList<MediaFileItem> Previews { get; init; } = [];

    public static IReadOnlyList<MediaFileItem> PreviewsFor(StoredArchive archive, IReadOnlyList<string> matchedFiles,
        Func<long, byte[]?> loadThumbnail, int maxMatches = MaxPreviews)
    {
        if (archive.Record.Type is not (ArchiveType.Video or ArchiveType.Manga)) return [];
        var withThumb = archive.Files.Where(f => f.HasThumbnail);
        var matched = matchedFiles.ToHashSet(StringComparer.Ordinal);
        var preferred = withThumb.Where(f => matched.Contains(f.File.RelativePath)).Take(Math.Max(maxMatches, MaxPreviews)).ToList();
        // With file tags the search is about these files: a cover of another file would mislead.
        var exact = matched.Count > 0 && archive.Files.Any(f => f.File.Tags.Count > 0);
        var chosen = preferred.Count > 0 || exact ? preferred : withThumb.Take(MaxPreviews).ToList();
        return chosen.Select(f => new MediaFileItem(f, loadThumbnail)).ToList();
    }
}

/// <summary>What the center panel shows for one archive.</summary>
public sealed record ArchiveDetails(string Title, IReadOnlyList<KeyValuePair<string, string>> Lines, IReadOnlyList<string> Files,
    LocatedArchive? Located)
{
    public const int MaxFiles = 500;
    public const int MaxMedia = 50;

    /// <summary>Video/manga files with metadata and thumbnails; empty for other archives and search results.</summary>
    public IReadOnlyList<MediaFileItem> Media { get; init; } = [];

    /// <summary>The user's notes; null when there are none and in search results.</summary>
    public ArchiveNote? Note { get; init; }

    /// <param name="loadThumbnail">Thumbnail loader by file id; null leaves <see cref="Media"/> empty.</param>
    public static ArchiveDetails From(StoredArchive s, LocatedArchive? located, Func<long, byte[]?>? loadThumbnail = null)
    {
        var r = s.Record;
        var f = r.Fields;
        var lines = new List<KeyValuePair<string, string>>
        {
            new("Type", r.Type.ToString()),
            new("Location", r.Root),
            new("Status", located?.State switch { ArchiveState.Ok => "Available", ArchiveState.Missing => "Missing", _ => "Not found" }),
            new("Size", Format.Bytes(r.TotalBytes)),
            new("Volumes", r.Volumes.ToString()),
            new("Created", r.Created.ToLocalTime().ToString("yyyy-MM-dd HH:mm")),
        };
        void Add(string key, string? value) { if (!string.IsNullOrWhiteSpace(value)) lines.Add(new(key, value)); }
        Add("Category", f.Category);
        Add("Studio", f.Studio);
        Add("Artist", f.Artist);
        Add("Actors", string.Join(", ", f.Actors));
        Add("Tags", string.Join(", ", f.Tags));
        Add("Description", f.Description);
        lines.Add(new("Files", s.Files.Count.ToString("N0")));
        var isMedia = r.Type is ArchiveType.Video or ArchiveType.Manga && loadThumbnail is not null;
        if (isMedia && s.Files.Count > MaxMedia) lines.Add(new("Shown", $"First {MaxMedia} of {s.Files.Count:N0} files"));
        return new ArchiveDetails($"{ArchiveName.Base(r.Number)} · {ArchiveItem.Title(s)}", lines,
            isMedia ? [] : s.Files.Take(MaxFiles).Select(x => x.File.RelativePath).ToList(), located)
        {
            Media = isMedia ? s.Files.Take(MaxMedia).Select(x => new MediaFileItem(x, loadThumbnail!)).ToList() : [],
        };
    }

    public static ArchiveDetails Unknown(LocatedArchive a) =>
        new($"{ArchiveName.Base(a.Number)} · not in vault",
            [new("Location", a.FirstVolumePath ?? a.Root), new("Status", "This archive is not recorded in the vault.")], [], a);
}
