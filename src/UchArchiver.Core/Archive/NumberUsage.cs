using UchArchiver.Core.Model;

namespace UchArchiver.Core.Archive;

/// <summary>
/// The archive numbers in use right now: those of the vault's entries, and those of any archive part (also a leftover
/// or unfinished one) on a location that could be read.
/// </summary>
public sealed class NumberUsage
{
    private readonly Dictionary<int, List<string>> _files = [];
    private readonly Dictionary<int, ArchiveRecord> _records = [];

    private NumberUsage(IReadOnlyList<string> unavailable) => Unavailable = unavailable;

    /// <summary>Locations that are not connected or could not be read: the numbers used there are not known.</summary>
    public IReadOnlyList<string> Unavailable { get; }

    public int HighestOnDisk => _files.Keys.DefaultIfEmpty(0).Max();

    public int Highest => Math.Max(HighestOnDisk, _records.Keys.DefaultIfEmpty(0).Max());

    /// <summary>
    /// Looks at <paramref name="roots"/> and at the locations recorded in the vault. A recorded location that is no longer
    /// among the roots does not count as unavailable: its archives are known from the vault.
    /// </summary>
    public static NumberUsage Scan(IEnumerable<string> roots, IEnumerable<ArchiveRecord> records)
    {
        var recorded = records.ToList();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var unavailable = new List<string>();
        var found = new List<(int Number, string Path)>();
        foreach (var (root, required) in roots.Select(r => (r, true)).Concat(recorded.Select(r => (r.Root, false))))
        {
            if (!seen.Add(Normalize(root))) continue;
            try
            {
                foreach (var path in Directory.EnumerateFiles(root))
                    if (ArchiveName.TryParsePart(Path.GetFileName(path), out var n)) found.Add((n, path));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (required) unavailable.Add(root);
            }
        }

        var usage = new NumberUsage(unavailable);
        foreach (var (n, path) in found)
        {
            if (!usage._files.TryGetValue(n, out var list)) usage._files[n] = list = [];
            list.Add(path);
        }
        foreach (var r in recorded) usage._records.TryAdd(r.Number, r);
        return usage;
    }

    public bool IsUnavailable(string root) =>
        Unavailable.Any(u => string.Equals(Normalize(u), Normalize(root), StringComparison.OrdinalIgnoreCase));

    private static string Normalize(string root) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));

    public bool IsUsed(int number) => _files.ContainsKey(number) || _records.ContainsKey(number);

    /// <summary>The parts found with this number, on every location.</summary>
    public IReadOnlyList<string> FilesOf(int number) => _files.TryGetValue(number, out var list) ? list : [];

    public int LowestFree()
    {
        for (var n = 1; n <= ArchiveName.Max; n++)
            if (!IsUsed(n)) return n;
        throw new InvalidOperationException("All archive numbers up to 99999 are used.");
    }

    /// <summary>Why an archive cannot get this number, or null when it can.</summary>
    public string? Problem(int number)
    {
        if (number is < 1 or > ArchiveName.Max) return $"Enter a number from 1 to {ArchiveName.Max}.";
        var name = ArchiveName.Base(number);
        var files = FilesOf(number);
        if (_records.TryGetValue(number, out var r))
            return $"{name} is used by \"{r.Fields.Name ?? "(untitled)"}\"."
                + (files.Count == 0 ? " Its files were not found; if you deleted them, remove it from the vault first." : "");
        return files.Count > 0 ? $"{name} is used by {files[0]}." : null;
    }
}
