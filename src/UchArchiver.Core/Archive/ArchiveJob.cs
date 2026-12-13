using UchArchiver.Core.Crypto;
using UchArchiver.Core.Hashing;
using UchArchiver.Core.Logging;
using UchArchiver.Core.Model;
using UchArchiver.Core.Storage;

namespace UchArchiver.Core.Archive;

public sealed record ArchiveRequest(string SourceFolder, string TargetRoot, ArchiveType Type, ArchiveFields Fields,
    IReadOnlySet<string>? ExcludedRelativePaths = null, long VolumeBytes = VolumePlanner.ChunkBytes, int CompressionLevel = 9,
    IReadOnlyList<string>? KnownRoots = null);

public sealed record ArchiveResult(long ArchiveId, int Number, string Password, IReadOnlyList<string> VolumePaths);

/// <summary>Stage is one of "Hashing", "Compressing", "Verifying", "Saving".</summary>
public sealed record JobProgress(string Stage, int Percent);

public sealed class InsufficientSpaceException(long required, long available)
    : IOException($"Not enough free space on the target: {required:N0} bytes required, {available:N0} bytes available.")
{
    public long Required { get; } = required;
    public long Available { get; } = available;
}

/// <summary>
/// Archives one folder end to end: hash, derive password, check space, reserve number, compress,
/// verify, then record in the vault. Partial volumes are removed on any failure or cancel.
/// </summary>
public sealed class ArchiveJob(Vault vault, VaultRepository repo, SevenZip sevenZip, ConsoleLog log,
    Func<string, long>? freeSpaceProbe = null)
{
    private readonly Func<string, long> _freeSpace = freeSpaceProbe
        ?? (root => new DriveInfo(Path.GetPathRoot(Path.GetFullPath(root))!).AvailableFreeSpace);

    public async Task<ArchiveResult> RunAsync(ArchiveRequest req, IProgress<JobProgress>? progress, CancellationToken ct)
    {
        if (!Directory.Exists(req.SourceFolder))
            throw new DirectoryNotFoundException($"Source folder not found: {req.SourceFolder}");
        if (!Directory.Exists(req.TargetRoot))
            throw new DirectoryNotFoundException($"Target folder not found: {req.TargetRoot}");

        log.Info($"Hashing files in {req.SourceFolder}");
        progress?.Report(new JobProgress("Hashing", 0));
        var hashProgress = progress is null ? null : new InlineProgress<HashProgress>(p =>
            progress.Report(new JobProgress("Hashing", p.BytesTotal == 0 ? 100 : (int)(p.BytesDone * 100 / p.BytesTotal))));
        var files = await FolderHash.HashFolderAsync(req.SourceFolder, req.ExcludedRelativePaths, hashProgress, ct);
        var password = Keyed.ArchivePassword(vault.Key, FolderHash.ContentHash(files));
        var totalBytes = files.Sum(f => f.Size);
        var emptyDirs = FolderHash.EmptyDirectories(req.SourceFolder);
        log.Info($"Hashed {files.Count:N0} files, {totalBytes:N0} bytes");

        var required = VolumePlanner.RequiredFreeBytes(totalBytes);
        var available = _freeSpace(req.TargetRoot);
        if (available < required) throw new InsufficientSpaceException(required, available);

        // Archive numbers are global: never reuse a number that exists on any known archive location.
        var highestOnDisk = HighestNumberOnDisk([req.TargetRoot, .. req.KnownRoots ?? []], log);
        if (highestOnDisk > 0) vault.EnsureNextArchiveNumberAtLeast(highestOnDisk + 1);
        var number = vault.ReserveArchiveNumber();
        var baseName = ArchiveName.Base(number);
        if (ArchiveName.ExistingVolumes(req.TargetRoot, number).Any())
            throw new IOException($"Archive {baseName} already exists in {req.TargetRoot}.");

        var committed = false;
        try
        {
            log.Info($"Compressing into {Path.Combine(req.TargetRoot, ArchiveName.FirstVolume(number))}");
            progress?.Report(new JobProgress("Compressing", 0));
            var zipProgress = progress is null ? null : new InlineProgress<int>(p => progress.Report(new JobProgress("Compressing", p)));
            await sevenZip.CreateAsync(req.TargetRoot, baseName, req.SourceFolder, [.. files.Select(f => f.RelativePath), .. emptyDirs],
                password, req.VolumeBytes, req.CompressionLevel, zipProgress, ct);

            log.Info($"Verifying archive {baseName}");
            progress?.Report(new JobProgress("Verifying", 0));
            var first = Path.Combine(req.TargetRoot, ArchiveName.FirstVolume(number));
            if (!await sevenZip.VerifyAsync(first, password, ct))
                throw new InvalidOperationException("Archive verification failed.");

            ct.ThrowIfCancellationRequested();
            progress?.Report(new JobProgress("Saving", 0));
            var volumes = ArchiveName.ExistingVolumes(req.TargetRoot, number).Order(StringComparer.Ordinal).ToList();
            var record = new ArchiveRecord(number, req.Type, req.TargetRoot, totalBytes, volumes.Count, DateTimeOffset.Now, req.Fields)
            {
                EmptyDirectories = emptyDirs,
            };
            var id = repo.AddArchive(record, files, password);
            committed = true;
            var result = new ArchiveResult(id, number, password, volumes);
            // The archive is recorded: a failing progress handler must not undo it.
            try { progress?.Report(new JobProgress("Saving", 100)); } catch (Exception) { }
            log.Info($"Archive {baseName} saved: {volumes.Count} volume(s), {files.Count:N0} files");
            return result;
        }
        catch (Exception ex) when (!committed)
        {
            await DeleteVolumesAsync(req.TargetRoot, number);
            if (ex is OperationCanceledException) log.Warn($"Archive {baseName} cancelled; partial files removed");
            else log.Error($"Archive {baseName} failed: {ex.Message.Replace(password, "***", StringComparison.Ordinal)}");
            throw;
        }
    }

    private static int HighestNumberOnDisk(IEnumerable<string> roots, ConsoleLog log)
    {
        var max = 0;
        foreach (var root in roots)
        {
            if (!Directory.Exists(root))
            {
                log.Warn($"Archive location {root} is not available; its archive numbers could not be checked");
                continue;
            }
            try
            {
                foreach (var path in Directory.EnumerateFiles(root, "?????.???"))
                {
                    var name = Path.GetFileName(path);
                    if (name.Length == 9 && name[5] == '.' && int.TryParse(name.AsSpan(0, 5), out var n) && name[6..].All(char.IsAsciiDigit))
                        max = Math.Max(max, n);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                log.Warn($"Archive location {root} is not available; its archive numbers could not be checked ({ex.Message})");
            }
        }
        return max;
    }

    private static async Task DeleteVolumesAsync(string root, int number)
    {
        // 7-Zip may still hold a handle for a moment after being killed.
        for (var attempt = 0; attempt < 20; attempt++)
        {
            var remaining = false;
            foreach (var path in ArchiveName.PartialFiles(root, number))
            {
                try { File.Delete(path); }
                catch (IOException) { remaining = true; }
                catch (UnauthorizedAccessException) { remaining = true; }
            }
            if (!remaining) return;
            await Task.Delay(100);
        }
    }

    private sealed class InlineProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }
}
