using UchArchiver.Core.Crypto;
using UchArchiver.Core.Hashing;
using UchArchiver.Core.Logging;
using UchArchiver.Core.Media;
using UchArchiver.Core.Model;
using UchArchiver.Core.Storage;

namespace UchArchiver.Core.Archive;

public sealed record ArchiveRequest(string SourceFolder, string TargetRoot, ArchiveType Type, ArchiveFields Fields,
    IReadOnlySet<string>? ExcludedRelativePaths = null, long VolumeBytes = VolumePlanner.ChunkBytes, int CompressionLevel = 9,
    IReadOnlyList<string>? KnownRoots = null, bool CheckDuplicates = false,
    NoteContent? Note = null)
{
    /// <summary>Tags of single files, by relative path ('/' separators).</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>>? FileTags { get; init; }
}

/// <summary>
/// The hashed files of a folder (manga covers and exclusions left out), the manga covers (cbz → image),
/// and the files already stored in other archives.
/// </summary>
public sealed record ScanResult(IReadOnlyList<HashedFile> Files, IReadOnlyDictionary<string, string> Covers,
    IReadOnlyList<DuplicateFile> Duplicates);

public sealed record ArchiveResult(long ArchiveId, int Number, string Password, IReadOnlyList<string> VolumePaths);

/// <summary>Stage is one of "Hashing", "Reading media", "Compressing", "Verifying", "Saving".</summary>
public sealed record JobProgress(string Stage, int Percent);

public sealed class InsufficientSpaceException(long required, long available)
    : IOException($"Not enough free space on the target: {required:N0} bytes required, {available:N0} bytes available.")
{
    public long Required { get; } = required;
    public long Available { get; } = available;
}

/// <summary>
/// Archives one folder end to end: hash, derive password, check space, pick a number, compress,
/// verify, then record in the vault. Partial volumes are removed on any failure or cancel.
/// </summary>
public sealed class ArchiveJob(Vault vault, VaultRepository repo, SevenZip sevenZip, ConsoleLog log,
    Func<string, long>? freeSpaceProbe = null, string? toolsDir = null)
{
    private readonly string _toolsDir = toolsDir ?? ToolPaths.ToolsDir();

    private readonly Func<string, long> _freeSpace = freeSpaceProbe
        ?? (root => new DriveInfo(Path.GetPathRoot(Path.GetFullPath(root))!).AvailableFreeSpace);

    /// <summary>
    /// Hashes the folder. Manga covers are left out (they become thumbnails). Duplicates are looked up for media
    /// archives, and for other types when <see cref="ArchiveRequest.CheckDuplicates"/> is set.
    /// </summary>
    public Task<ScanResult> ScanAsync(ArchiveRequest req, IProgress<JobProgress>? progress, CancellationToken ct) =>
        ScanCoreAsync(req, progress, ct, findDuplicates: req.CheckDuplicates || req.Type is ArchiveType.Video or ArchiveType.Manga);

    private async Task<ScanResult> ScanCoreAsync(ArchiveRequest req, IProgress<JobProgress>? progress, CancellationToken ct, bool findDuplicates)
    {
        if (!Directory.Exists(req.SourceFolder))
            throw new DirectoryNotFoundException($"Source folder not found: {req.SourceFolder}");
        var covers = req.Type == ArchiveType.Manga ? MangaScanner.FindCovers(req.SourceFolder) : new Dictionary<string, string>();
        var excluded = new HashSet<string>(req.ExcludedRelativePaths ?? new HashSet<string>(), StringComparer.Ordinal);
        excluded.UnionWith(covers.Values);

        log.Info($"Hashing files in {req.SourceFolder}");
        progress?.Report(new JobProgress("Hashing", 0));
        var hashProgress = progress is null ? null : new InlineProgress<HashProgress>(p =>
            progress.Report(new JobProgress("Hashing", p.BytesTotal == 0 ? 100 : (int)(p.BytesDone * 100 / p.BytesTotal))));
        var files = await FolderHash.HashFolderAsync(req.SourceFolder, excluded, hashProgress, ct);
        var duplicates = findDuplicates ? repo.FindDuplicates(files) : [];
        if (duplicates.Count > 0) log.Warn($"{duplicates.Count:N0} file(s) are already in other archives");
        return new ScanResult(files, covers, duplicates);
    }

    /// <summary>
    /// Archives the folder. With a <paramref name="scan"/> from <see cref="ScanAsync"/>, its hashes are reused
    /// (minus <see cref="ArchiveRequest.ExcludedRelativePaths"/>) after checking the files are unchanged in size.
    /// </summary>
    public async Task<ArchiveResult> RunAsync(ArchiveRequest req, IProgress<JobProgress>? progress, CancellationToken ct,
        ScanResult? scan = null)
    {
        if (!Directory.Exists(req.SourceFolder))
            throw new DirectoryNotFoundException($"Source folder not found: {req.SourceFolder}");
        if (!Directory.Exists(req.TargetRoot))
            throw new DirectoryNotFoundException($"Target folder not found: {req.TargetRoot}");

        IReadOnlyList<HashedFile> files;
        if (scan is null)
        {
            scan = await ScanCoreAsync(req, progress, ct, findDuplicates: false);
            files = scan.Files;
        }
        else
        {
            var excluded = req.ExcludedRelativePaths ?? new HashSet<string>();
            files = scan.Files.Where(f => !excluded.Contains(f.RelativePath)).ToList();
            if (files.Count == 0 && scan.Files.Count > 0)
                throw new InvalidOperationException("Every file in this folder is already archived.");
            foreach (var f in files)
            {
                var info = new FileInfo(Path.Combine(req.SourceFolder, f.RelativePath));
                if (!info.Exists || info.Length != f.Size)
                    throw new InvalidOperationException("The folder changed since it was scanned. Please try again.");
            }
        }

        var images = new Dictionary<string, MediaImage>(StringComparer.Ordinal);
        if (req.Type is ArchiveType.Video or ArchiveType.Manga)
            files = await ReadMediaAsync(req, files, scan.Covers, images, progress, ct);

        if (req.FileTags is { Count: > 0 } fileTags)
            files = files.Select(f => fileTags.TryGetValue(f.RelativePath, out var t) ? f with { Tags = t } : f).ToList();

        var password = Keyed.ArchivePassword(vault.Key, FolderHash.ContentHash(files));
        var totalBytes = files.Sum(f => f.Size);
        var emptyDirs = FolderHash.EmptyDirectories(req.SourceFolder);
        log.Info($"Hashed {files.Count:N0} files, {totalBytes:N0} bytes");

        var required = VolumePlanner.RequiredFreeBytes(totalBytes);
        var available = _freeSpace(req.TargetRoot);
        if (available < required) throw new InsufficientSpaceException(required, available);

        // Archive numbers are global. The number is only taken once the archive is recorded.
        var number = NextNumber(req);
        var baseName = ArchiveName.Base(number);
        if (ArchiveName.PartialFiles(req.TargetRoot, number).Any())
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
            var id = repo.AddArchive(record, files, password,
                images.ToDictionary(p => p.Key, p => p.Value.Preview), images.ToDictionary(p => p.Key, p => p.Value.Full), req.Note);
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

    private async Task<IReadOnlyList<HashedFile>> ReadMediaAsync(ArchiveRequest req, IReadOnlyList<HashedFile> files,
        IReadOnlyDictionary<string, string> covers, Dictionary<string, MediaImage> images, IProgress<JobProgress>? progress,
        CancellationToken ct)
    {
        var ffmpeg = Path.Combine(_toolsDir, "ffmpeg.exe");
        var ffprobe = Path.Combine(_toolsDir, "ffprobe.exe");
        var result = new List<HashedFile>(files.Count);
        progress?.Report(new JobProgress("Reading media", 0));
        log.Info("Reading media information");
        for (var i = 0; i < files.Count; i++)
        {
            var f = files[i];
            var full = Path.Combine(req.SourceFolder, f.RelativePath);
            try
            {
                if (req.Type == ArchiveType.Video && MediaDetector.IsVideo(f.RelativePath))
                {
                    var info = await VideoProbe.ProbeAsync(ffprobe, full, ct)
                        ?? throw new InvalidDataException("no readable video stream");
                    f = f with { Video = info };
                    images[f.RelativePath] = await Thumbnails.VideoSheetAsync(ffmpeg, full, info.DurationSeconds, ct);
                }
                else if (req.Type == ArchiveType.Manga && covers.TryGetValue(f.RelativePath, out var cover))
                {
                    try
                    {
                        images[f.RelativePath] = await Thumbnails.CoverAsync(ffmpeg, Path.Combine(req.SourceFolder, cover), ct);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                    {
                        // Never lose a cover: without a thumbnail it goes into the archive like any other file.
                        var coverPath = Path.Combine(req.SourceFolder, cover);
                        var info = new FileInfo(coverPath);
                        result.Add(new HashedFile(cover, info.Length, await Sha3.HashFileAsync(coverPath, null, ct)));
                        log.Warn($"Could not make a thumbnail from {cover}; the image is kept in the archive ({ex.Message})");
                    }
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                log.Warn($"Could not read media info for {f.RelativePath}: {ex.Message}");
            }
            result.Add(f);
            progress?.Report(new JobProgress("Reading media", (i + 1) * 100 / files.Count));
        }
        return result;
    }

    /// <summary>
    /// The lowest free number. While a location is not connected the numbers used there are unknown, so gaps wait and
    /// the archive gets a number after the highest one ever seen.
    /// </summary>
    private int NextNumber(ArchiveRequest req)
    {
        var usage = NumberUsage.Scan([req.TargetRoot, .. req.KnownRoots ?? []], repo.LoadRecords().Select(r => r.Record));
        if (usage.HighestOnDisk > 0) vault.EnsureNextArchiveNumberAtLeast(usage.HighestOnDisk + 1);
        if (usage.Unavailable.Count == 0) return usage.LowestFree();

        foreach (var root in usage.Unavailable)
            log.Warn($"Archive location {root} is not available; its archive numbers could not be checked, so free numbers are not filled this time");
        var next = Math.Max(vault.NextArchiveNumber(), usage.Highest + 1);
        return next <= ArchiveName.Max ? next
            : throw new InvalidOperationException("Connect all archive locations: free numbers can only be found with all of them.");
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
