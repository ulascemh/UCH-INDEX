namespace UchArchiver.Core.Media;

public enum MediaKind { None, Video, Manga, Both }

/// <summary>Decides whether a media folder is a video or a manga archive from its file extensions.</summary>
public static class MediaDetector
{
    private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mkv", ".avi", ".mov", ".wmv", ".m4v", ".webm", ".flv", ".mpg", ".mpeg", ".ts", ".m2ts", ".3gp",
    };

    public static bool IsVideo(string path) => VideoExtensions.Contains(Path.GetExtension(path));

    public static bool IsManga(string path) => Path.GetExtension(path).Equals(".cbz", StringComparison.OrdinalIgnoreCase);

    public static bool IsMedia(string path) => IsVideo(path) || IsManga(path);

    public static MediaKind Detect(IEnumerable<string> relativePaths)
    {
        bool video = false, manga = false;
        foreach (var p in relativePaths)
        {
            video |= IsVideo(p);
            manga |= IsManga(p);
        }
        return (video, manga) switch
        {
            (true, true) => MediaKind.Both,
            (true, false) => MediaKind.Video,
            (false, true) => MediaKind.Manga,
            _ => MediaKind.None,
        };
    }
}
