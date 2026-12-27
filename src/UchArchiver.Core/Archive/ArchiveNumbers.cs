using UchArchiver.Core.Logging;
using UchArchiver.Core.Storage;

namespace UchArchiver.Core.Archive;

/// <summary>Removes deleted archives from the vault and gives archives another number.</summary>
/// <param name="opens">Whether an archive (path of its first part) opens with a password.</param>
public sealed class ArchiveNumbers(VaultRepository repo, ConsoleLog log, Func<string, string, bool> opens)
{
    public NumberUsage Usage(IReadOnlyList<string> roots) => NumberUsage.Scan(roots, repo.LoadRecords().Select(r => r.Record));

    /// <summary>
    /// Forgets an archive whose files were deleted. Refused while its location is not connected or any of its parts is
    /// still on a known location. Never touches archive files.
    /// </summary>
    public void Remove(long archiveId, IReadOnlyList<string> roots)
    {
        var record = repo.LoadRecord(archiveId);
        var name = ArchiveName.Base(record.Number);
        var usage = Usage([.. roots, record.Root]);
        if (usage.IsUnavailable(record.Root))
            throw new InvalidOperationException($"{record.Root} is not connected, so archive {name} may still be there.");
        if (usage.FilesOf(record.Number) is [var part, ..])
            throw new InvalidOperationException($"Archive {name} still has files: {part}. Delete them first.");
        repo.RemoveArchive(archiveId);
        log.Info($"Archive {name} removed from the vault; its number is free again");
    }

    /// <summary>
    /// Renames all parts of an archive to a free number and records it. When anything fails, the parts get their old
    /// names back and the vault stays as it was.
    /// </summary>
    public void Change(long archiveId, int number, IReadOnlyList<string> roots)
    {
        var record = repo.LoadRecord(archiveId);
        if (number == record.Number) return;
        var usage = Usage(roots);
        if (usage.Unavailable.Count > 0)
            throw new InvalidOperationException(
                $"Connect {string.Join(", ", usage.Unavailable)} first: the number may already be used there.");
        if (usage.Problem(number) is { } problem) throw new InvalidOperationException(problem);

        // The recorded location first, else where the archive was moved to.
        var first = ArchiveName.FirstVolume(record.Number);
        var root = new[] { record.Root }.Concat(roots).FirstOrDefault(r => File.Exists(Path.Combine(r, first)))
            ?? throw new InvalidOperationException($"The files of archive {ArchiveName.Base(record.Number)} were not found.");

        // Another archive can have the same number (one that is not in the vault): only rename the one this entry is for.
        if (!opens(Path.Combine(root, first), repo.GetPassword(archiveId)))
            throw new InvalidOperationException($"{Path.Combine(root, first)} does not open with this archive's password. "
                + "It is a different archive, or a part of it is missing or damaged. Nothing was renamed.");

        // The first part last: until then the archive is still found under its old number.
        var renames = ArchiveName.ExistingVolumes(root, record.Number).OrderDescending(StringComparer.Ordinal)
            .Select(p => (From: p, To: Path.Combine(root, ArchiveName.Base(number) + Path.GetExtension(p)))).ToList();
        log.Info($"Changing archive {ArchiveName.Base(record.Number)} to {ArchiveName.Base(number)} in {root}");
        var done = new Stack<(string From, string To)>();
        try
        {
            foreach (var r in renames)
            {
                File.Move(r.From, r.To, overwrite: false);
                done.Push(r);
            }
            repo.SetArchiveNumber(archiveId, number);
        }
        catch (Exception ex)
        {
            var stuck = PutBack(done);
            if (stuck.Count == 0) throw;
            throw new IOException($"{ex.Message} These parts could not get their old names back; rename them by hand: "
                + string.Join(", ", stuck.Select(s => $"{s.To} → {Path.GetFileName(s.From)}")), ex);
        }
        log.Info($"Archive {ArchiveName.Base(record.Number)} is now {ArchiveName.Base(number)} ({renames.Count} part(s) renamed)");
    }

    private static List<(string From, string To)> PutBack(Stack<(string From, string To)> done)
    {
        var stuck = new List<(string, string)>();
        while (done.TryPop(out var r))
        {
            // A virus scanner or cloud drive may hold a just renamed file for a moment.
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    File.Move(r.To, r.From, overwrite: false);
                    break;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    if (attempt == 10) { stuck.Add(r); break; }
                    Thread.Sleep(100);
                }
            }
        }
        return stuck;
    }
}
