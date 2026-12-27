namespace UchArchiver.Core.Model;

/// <summary>A hashed source file. RelativePath uses '/' separators and is relative to the source root.</summary>
public sealed record HashedFile(string RelativePath, long Size, byte[] Sha3)
{
    /// <summary>Video metadata, for video files in video archives (null otherwise or when it could not be read).</summary>
    public VideoInfo? Video { get; init; }

    /// <summary>The file's own tags, on top of those of its archive.</summary>
    public IReadOnlyList<string> Tags { get; init; } = [];
}

/// <summary>AspectRatio is display aspect ratio like "16:9".</summary>
public sealed record VideoInfo(double DurationSeconds, double FrameRate, int Width, int Height, string AspectRatio);

/// <summary>A file that is already stored in one or more archives.</summary>
public sealed record DuplicateFile(HashedFile File, IReadOnlyList<int> ArchiveNumbers);

/// <summary>Folder hashing progress.</summary>
public sealed record HashProgress(int FilesDone, int FilesTotal, long BytesDone, long BytesTotal);

public enum ArchiveType { Video, Manga, Resource, Other }

/// <summary>User-entered archive information. Which fields apply depends on the archive type.</summary>
public sealed record ArchiveFields
{
    public string? Name { get; init; }
    public string? Category { get; init; }
    public string? Description { get; init; }
    public string? Studio { get; init; }
    public string? Artist { get; init; }
    public IReadOnlyList<string> Actors { get; init; } = [];
    public IReadOnlyList<string> Tags { get; init; } = [];
}

/// <summary>EmptyDirectories: relative paths ('/' separators) of empty folders stored in the archive.</summary>
public sealed record ArchiveRecord(int Number, ArchiveType Type, string Root, long TotalBytes, int Volumes,
    DateTimeOffset Created, ArchiveFields Fields)
{
    public IReadOnlyList<string> EmptyDirectories { get; init; } = [];
}

public sealed record StoredFile(long Id, HashedFile File)
{
    public bool HasThumbnail { get; init; }
}

public sealed record StoredArchive(long Id, ArchiveRecord Record, IReadOnlyList<StoredFile> Files)
{
    /// <summary>The user's notes as Markdown, or null.</summary>
    public string? Note { get; init; }
}

/// <summary>
/// Notes to save. Images holds new or replaced pictures, keyed by the link or name the text uses for them; pictures
/// that are already stored do not have to be repeated.
/// </summary>
public sealed record NoteContent(string Markdown, IReadOnlyDictionary<string, byte[]> Images);

/// <summary>An autocomplete value. Kind is one of <see cref="VocabKinds"/>.</summary>
public sealed record VocabEntry(string Kind, string Value);

public static class VocabKinds
{
    public const string Actor = "actor";
    public const string Studio = "studio";
    public const string Tag = "tag";
    public const string Artist = "artist";
    public const string Category = "category";
}
