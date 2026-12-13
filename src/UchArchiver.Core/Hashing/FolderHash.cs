using System.Text;
using UchArchiver.Core.Model;

namespace UchArchiver.Core.Hashing;

/// <summary>Hashes every file in a folder tree and derives the folder's content hash.</summary>
public static class FolderHash
{
    public static async Task<IReadOnlyList<HashedFile>> HashFolderAsync(
        string root, IReadOnlySet<string>? excludeRelativePaths, IProgress<HashProgress>? progress,
        CancellationToken ct, int maxParallel = 4)
    {
        ct.ThrowIfCancellationRequested();
        var full = Path.GetFullPath(root);
        var entries = Directory.EnumerateFiles(full, "*", SearchOption.AllDirectories)
            .Select(p => (Full: p, Rel: Path.GetRelativePath(full, p).Replace('\\', '/')))
            .Where(e => excludeRelativePaths is null || !excludeRelativePaths.Contains(e.Rel))
            .Select(e => (e.Full, e.Rel, Size: new FileInfo(e.Full).Length))
            .ToList();

        var totalBytes = entries.Sum(e => e.Size);
        var results = new HashedFile[entries.Count];
        int filesDone = 0;
        long bytesDone = 0;
        var gate = new object();

        await Parallel.ForEachAsync(Enumerable.Range(0, entries.Count),
            new ParallelOptions { MaxDegreeOfParallelism = maxParallel, CancellationToken = ct },
            async (i, token) =>
            {
                var e = entries[i];
                var hash = await Sha3.HashFileAsync(e.Full, null, token);
                results[i] = new HashedFile(e.Rel, e.Size, hash);
                lock (gate)
                {
                    filesDone++;
                    bytesDone += e.Size;
                    progress?.Report(new HashProgress(filesDone, entries.Count, bytesDone, totalBytes));
                }
            });

        return results.OrderBy(f => f.RelativePath, StringComparer.Ordinal).ToList();
    }

    /// <summary>Relative paths ('/' separators, ordinal order) of folders under root that contain nothing.</summary>
    public static IReadOnlyList<string> EmptyDirectories(string root)
    {
        var full = Path.GetFullPath(root);
        return Directory.EnumerateDirectories(full, "*", SearchOption.AllDirectories)
            .Where(d => !Directory.EnumerateFileSystemEntries(d).Any())
            .Select(d => Path.GetRelativePath(full, d).Replace('\\', '/'))
            .Order(StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// One file: that file's SHA3-256. Several files: SHA3-256 over the ordinal-sorted lines
    /// "{relativePath}\0{size}\0{hex sha3}\n".
    /// </summary>
    public static byte[] ContentHash(IReadOnlyList<HashedFile> files)
    {
        if (files.Count == 0)
            throw new ArgumentException("The folder contains no files to archive.", nameof(files));
        if (files.Count == 1)
            return files[0].Sha3;

        var sb = new StringBuilder();
        foreach (var f in files.OrderBy(f => f.RelativePath, StringComparer.Ordinal))
            sb.Append(f.RelativePath).Append('\0').Append(f.Size).Append('\0')
              .Append(Convert.ToHexStringLower(f.Sha3)).Append('\n');
        return Sha3.HashBytes(Encoding.UTF8.GetBytes(sb.ToString()));
    }
}
