using UchArchiver.Core.Model;

namespace UchArchiver.Core.Archive;

public enum ArchiveState { Ok, Missing, Unknown }

/// <summary>An archive as found on disk and/or in the vault.</summary>
public sealed record LocatedArchive(int Number, string Root, string? FirstVolumePath, StoredArchive? Stored, ArchiveState State);

public sealed record RootNode(string Root, bool Available, IReadOnlyList<LocatedArchive> Archives);

/// <summary>
/// Matches NNNNN.001 files found on the archive roots with the archives recorded in the vault.
/// Numbers are global, so a recorded archive found on a different root than recorded (moved) still matches.
/// </summary>
public static class ArchiveLocator
{
    public static IReadOnlyList<RootNode> Locate(IReadOnlyList<string> roots, IReadOnlyList<StoredArchive> stored)
    {
        // Root list: configured roots first, then recorded roots that are not configured.
        var rootList = new List<string>();
        var seen = new HashSet<string>();
        foreach (var r in roots.Concat(stored.Select(s => s.Record.Root)))
            if (seen.Add(Normalize(r))) rootList.Add(r);

        var scans = rootList.Select(r => (Root: r, Key: Normalize(r), Scan: Scan(r))).ToList();
        var placed = new Dictionary<string, List<LocatedArchive>>();
        foreach (var s in scans) placed[s.Key] = [];
        var claimed = new HashSet<(string, int)>();

        foreach (var rec in stored)
        {
            var n = rec.Record.Number;
            var home = Normalize(rec.Record.Root);
            var homeScan = scans.First(s => s.Key == home);
            if (homeScan.Scan.Files.TryGetValue(n, out var path))
            {
                placed[home].Add(new LocatedArchive(n, homeScan.Root, path, rec, ArchiveState.Ok));
                claimed.Add((home, n));
                continue;
            }
            var moved = scans.FirstOrDefault(s => !claimed.Contains((s.Key, n)) && s.Scan.Files.ContainsKey(n));
            if (moved.Root is not null)
            {
                placed[moved.Key].Add(new LocatedArchive(n, moved.Root, moved.Scan.Files[n], rec, ArchiveState.Ok));
                claimed.Add((moved.Key, n));
            }
            else
            {
                placed[home].Add(new LocatedArchive(n, homeScan.Root, null, rec, ArchiveState.Missing));
            }
        }

        foreach (var s in scans)
            foreach (var (n, path) in s.Scan.Files)
                if (!claimed.Contains((s.Key, n)))
                    placed[s.Key].Add(new LocatedArchive(n, s.Root, path, null, ArchiveState.Unknown));

        return scans
            .Where(s => s.Key is var k && (roots.Any(r => Normalize(r) == k) || placed[k].Count > 0))
            .Select(s => new RootNode(s.Root, s.Scan.Available, placed[s.Key].OrderBy(a => a.Number).ToList()))
            .ToList();
    }

    /// <summary>Highest archive number present as a file on any located root (0 if none).</summary>
    public static int HighestNumberOnDisk(IReadOnlyList<RootNode> nodes) =>
        nodes.SelectMany(n => n.Archives).Where(a => a.FirstVolumePath is not null).Select(a => a.Number).DefaultIfEmpty(0).Max();

    private static (bool Available, Dictionary<int, string> Files) Scan(string root)
    {
        var files = new Dictionary<int, string>();
        if (!Directory.Exists(root)) return (false, files);
        try
        {
            foreach (var path in Directory.EnumerateFiles(root, "?????.001"))
                if (ArchiveName.TryParseFirstVolume(Path.GetFileName(path), out var n))
                    files[n] = path;
            return (true, files);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Drive present but unreadable (e.g. cloud drive still mounting): treat as not connected.
            return (false, []);
        }
    }

    private static string Normalize(string root) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)).ToUpperInvariant();
}
