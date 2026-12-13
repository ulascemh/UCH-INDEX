namespace UchArchiver.Core.Media;

/// <summary>Finds manga cover images: an image next to a .cbz with the same base name.</summary>
public static class MangaScanner
{
    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".webp", ".gif", ".bmp",
    };

    /// <summary>Maps each .cbz relative path ('/' separators) to its cover's relative path.</summary>
    public static IReadOnlyDictionary<string, string> FindCovers(string folder)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0 };
        var all = Directory.EnumerateFiles(folder, "*", options)
            .Select(f => Path.GetRelativePath(folder, f).Replace('\\', '/'))
            .Order(StringComparer.Ordinal)
            .ToList();

        var images = all.Where(p => ImageExtensions.Contains(Path.GetExtension(p)))
            .GroupBy(Key, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        var covers = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var cbz in all.Where(MediaDetector.IsManga))
            if (images.TryGetValue(Key(cbz), out var cover)) covers[cbz] = cover;
        return covers;
    }

    private static string Key(string relativePath)
    {
        var dir = Path.GetDirectoryName(relativePath)?.Replace('\\', '/') ?? "";
        return dir + "/" + Path.GetFileNameWithoutExtension(relativePath);
    }
}
