using UchArchiver.Core.Model;

namespace UchArchiver.Core.Archive;

public enum ArchiveState { Ok, Missing, Unknown }

/// <summary>An archive as found on disk and/or in the vault.</summary>
public sealed record LocatedArchive(int Number, string Root, string? FirstVolumePath, StoredArchive? Stored, ArchiveState State);

public sealed record RootNode(string Root, bool Available, IReadOnlyList<LocatedArchive> Archives);

/// <summary>Matches NNNNN.001 files found on the archive roots with the archives recorded in the vault.</summary>
public static class ArchiveLocator
{
    public static IReadOnlyList<RootNode> Locate(IReadOnlyList<string> roots, IReadOnlyList<StoredArchive> stored)
    {
        var byRoot = stored.GroupBy(s => Normalize(s.Record.Root)).ToDictionary(g => g.Key, g => g.ToList());
        var nodes = new List<RootNode>();
        var seen = new HashSet<string>();

        foreach (var root in roots)
        {
            var key = Normalize(root);
            if (!seen.Add(key)) continue;
            nodes.Add(BuildNode(root, byRoot.GetValueOrDefault(key) ?? []));
        }

        foreach (var (key, records) in byRoot)
        {
            if (seen.Contains(key)) continue;
            nodes.Add(BuildNode(records[0].Record.Root, records));
        }
        return nodes;
    }

    private static RootNode BuildNode(string root, List<StoredArchive> records)
    {
        var available = Directory.Exists(root);
        var onDisk = new Dictionary<int, string>();
        if (available)
        {
            try
            {
                foreach (var path in Directory.EnumerateFiles(root, "?????.001"))
                    if (ArchiveName.TryParseFirstVolume(Path.GetFileName(path), out var n))
                        onDisk[n] = path;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Drive present but unreadable (e.g. cloud drive still mounting): treat as not connected.
                available = false;
                onDisk.Clear();
            }
        }

        var recordByNumber = records.GroupBy(r => r.Record.Number).ToDictionary(g => g.Key, g => g.First());
        var archives = onDisk.Keys.Union(recordByNumber.Keys).Order().Select(n =>
        {
            var path = onDisk.GetValueOrDefault(n);
            var rec = recordByNumber.GetValueOrDefault(n);
            var state = path is null ? ArchiveState.Missing : rec is null ? ArchiveState.Unknown : ArchiveState.Ok;
            return new LocatedArchive(n, root, path, rec, state);
        }).ToList();

        return new RootNode(root, available, archives);
    }

    private static string Normalize(string root)
    {
        var full = Path.GetFullPath(root);
        return Path.TrimEndingDirectorySeparator(full).ToUpperInvariant();
    }
}
